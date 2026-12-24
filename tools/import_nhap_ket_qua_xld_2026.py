# -*- coding: utf-8 -*-
"""Append approved 2026 records from Nhap_ket_qua_xld.xlsx.

The command is a dry-run unless ``--apply`` is supplied. It intentionally:

* reads only worksheet ``2026``;
* starts at Excel row 4461, immediately after the verified STT 4458 boundary;
* keeps the first row when an STT is repeated;
* maps CaseType only to an existing active catalog value, allowing only safe
  whitespace/case normalization;
* leaves unmatched or missing business values blank; and
* stores the raw sender block plus the raw complaint content in ``Content``.

Usage:
    python tools/import_nhap_ket_qua_xld_2026.py DB_PATH XLSX_PATH
    python tools/import_nhap_ket_qua_xld_2026.py DB_PATH XLSX_PATH --apply
"""

from __future__ import annotations

import argparse
import hashlib
import re
import sqlite3
import unicodedata
from collections import Counter
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Iterable

from openpyxl import load_workbook


SHEET_NAME = "2026"
FIRST_NEW_EXCEL_ROW = 4461
EXPECTED_HEADERS = {
    1: "STT",
    2: "Ngày tiếp nhận",
    3: "Loại đơn",
    6: "Người gửi đơn/yêu cầu",
    8: "Nội dung đơn",
}
ISO_DATE = "%Y-%m-%dT%H:%M:%S.0000000+07:00"
VN_TIMEZONE = timezone(timedelta(hours=7))

ORGANIZATION_PREFIX_RE = re.compile(
    r"^(?:công\s+ty|cty\b|ngân\s+hàng|doanh\s+nghiệp|hợp\s+tác\s+xã|"
    r"văn\s+phòng\s+luật|chi\s+nhánh|bệnh\s+viện|trường\b|"
    r"ủy\s+ban|ubnd\b|tand\b|vks\b|công\s+an\b|"
    r"ban\s+quản\s+lý|cơ\s+quan\b|đơn\s+vị\b|"
    r"tổ\s+\d+[^,;]*công\s+an\b)",
    re.IGNORECASE,
)
COLLECTIVE_PREFIX_RE = re.compile(
    r"^(?:tập\s+thể|các\s+(?:hộ|ông|bà|công\s+dân|người)|"
    r"nhiều\s+người|\d+\s+(?:người|công\s+dân|hộ))\b",
    re.IGNORECASE,
)
HONORIFIC_PREFIX_RE = re.compile(
    r"^(?:(?:ông|bà|anh|chị|đồng\s+chí|đ/c|"
    r"trung\s+tá|thượng\s+tá|đại\s+tá|thiếu\s+tá|luật\s+sư)\s+)+",
    re.IGNORECASE,
)
BIOGRAPHY_RE = re.compile(
    r"\b(?:sinh\s*(?:năm|ngày)?|năm\s+sinh|sn)\b",
    re.IGNORECASE,
)
ADDRESS_RE = re.compile(
    r"\b(?:ngụ(?:\s+tại)?|địa\s*chỉ|nơi\s*ở|nơi\s*cư\s*trú|"
    r"thường\s*trú|trú(?:\s+tại)?|cư\s*trú|sống\s*tại)\b",
    re.IGNORECASE,
)
ORG_DETAIL_RE = re.compile(
    r"(?:[,;.]|\s|[\u0300-\u036f])+(?:địa\s*chỉ|trụ\s*sở|"
    r"người\s+đại\s+diện|đại\s+diện(?:\s+(?:theo\s+)?pháp\s+luật)?"
    r"(?:\s+ông|\s+bà|\s*:))",
    re.IGNORECASE,
)
PERSON_ROLE_RE = re.compile(
    r"^(?:giám\s+đốc|phó\s+giám\s+đốc|kế\s+toán|luật\s+sư|"
    r"trưởng\b|phó\s+trưởng\b|chủ\s+tịch|tổng\s+giám\s+đốc|"
    r"đại\s+diện\b)",
    re.IGNORECASE,
)
SUSPICIOUS_PERSON_NAME_RE = re.compile(
    r"\b(?:giám\s+đốc|luật\s+sư|kế\s+toán|đại\s+diện|chủ\s+tịch|"
    r"phó\s+trưởng|trưởng\s+công\s+an|địa\s*chỉ|ngụ|trú|phường|"
    r"xã|khóm|ấp|khu\s+phố|tỉnh|công\s+ty|cty|ngân\s+hàng|"
    r"tand|vks|công\s+an)\b",
    re.IGNORECASE,
)
SUSPICIOUS_ORGANIZATION_NAME_RE = re.compile(
    r"\b(?:người\s+đại\s+diện|đại\s+diện(?:\s+(?:theo\s+)?pháp\s+luật)?"
    r"(?:\s+ông|\s+bà|\s*:))",
    re.IGNORECASE,
)


@dataclass(frozen=True)
class SourceRecord:
    excel_row: int
    record_code: str
    received_date: str
    raw_case_type: str
    case_type: str
    raw_sender: str
    sender_name: str
    raw_content: str
    content: str


def text(value) -> str:
    if value is None:
        return ""
    return unicodedata.normalize("NFC", str(value)).strip()


def record_code_text(value) -> str:
    if value is None or isinstance(value, bool):
        return ""
    if isinstance(value, int):
        return str(value)
    if isinstance(value, float) and value.is_integer():
        return str(int(value))
    return text(value)


def one_line(value: str) -> str:
    return re.sub(r"\s+", " ", unicodedata.normalize("NFC", value or "")).strip()


def strip_unclosed_suffix(value: str) -> str:
    result = value.strip(" \t\r\n,;:.-")
    while result.endswith("("):
        result = result[:-1].rstrip()
    return result


def extract_organization(value: str) -> str:
    candidate = value
    parenthetical = re.search(
        r"\([^)]*\bđại\s+diện(?:\s+(?:theo\s+)?pháp\s+luật)?\b",
        candidate,
        re.IGNORECASE,
    )
    if parenthetical:
        candidate = candidate[: parenthetical.start()]
    marker = ORG_DETAIL_RE.search(candidate)
    if marker:
        candidate = candidate[: marker.start()]
    if re.match(r"^(?:tand|vks)\b", candidate, re.IGNORECASE):
        candidate = re.split(r",\s*tỉnh\b", candidate, maxsplit=1, flags=re.IGNORECASE)[0]
    return strip_unclosed_suffix(candidate)


def extract_sender_name(raw_value: str) -> str:
    """Return the first sender's name, or the sender organization/collective."""
    value = unicodedata.normalize("NFC", raw_value or "")
    value = value.replace("\r\n", "\n").replace("\r", "\n").replace("\n", "; ")
    value = one_line(value)
    if not value:
        return ""

    value = re.sub(r"^\s*\d+\s*[.)/-]\s*", "", value)
    if ORGANIZATION_PREFIX_RE.match(value):
        return extract_organization(value)
    if COLLECTIVE_PREFIX_RE.match(value):
        return strip_unclosed_suffix(value)

    # The field sometimes names an authorized person before the principal.
    value = re.split(
        r"\s+(?:được\s+)?(?:uỷ|ủy)\s+quyền\s+(?:bởi|cho)\s+",
        value,
        maxsplit=1,
        flags=re.IGNORECASE,
    )[0]
    value = HONORIFIC_PREFIX_RE.sub("", value).strip()

    # For a person, the first comma/semicolon/newline ends the name. This also
    # handles roles and unlabelled addresses after the first comma.
    candidate = re.split(r"[,;\n]", value, maxsplit=1)[0].strip()
    candidate = candidate.split("(", 1)[0].strip()
    candidate = re.split(
        r"(?:\.\s*|\s+)(?=(?:đại\s+diện|luật\s+sư|luạt\s+sư|"
        r"giám\s+đốc|phó\s+giám\s+đốc|kế\s+toán)\b)",
        candidate,
        maxsplit=1,
        flags=re.IGNORECASE,
    )[0]
    candidate = re.split(r"\s+và\s+", candidate, maxsplit=1, flags=re.IGNORECASE)[0]
    candidate = BIOGRAPHY_RE.split(candidate, maxsplit=1)[0]
    candidate = ADDRESS_RE.split(candidate, maxsplit=1)[0]
    candidate = re.sub(r"\s+(?:19\d{2}|20[0-2]\d|\d{1,3}\s+tuổi)\s*$", "", candidate)
    candidate = HONORIFIC_PREFIX_RE.sub("", candidate).strip()

    # A role after the first comma must never replace the person's name.
    if PERSON_ROLE_RE.match(candidate):
        return ""
    return strip_unclosed_suffix(candidate)


def build_content(raw_sender: str, raw_content: str) -> str:
    parts = [part.strip() for part in (raw_sender, raw_content) if part and part.strip()]
    return "\n".join(parts)


def to_received_date(value, excel_row: int) -> str:
    if isinstance(value, datetime):
        return value.strftime(ISO_DATE)
    raw = text(value)
    if not raw:
        return ""
    for pattern in ("%d/%m/%Y", "%d/%m/%y", "%Y-%m-%d"):
        try:
            return datetime.strptime(raw, pattern).strftime(ISO_DATE)
        except ValueError:
            pass
    raise ValueError(f"Dòng Excel {excel_row}: ngày tiếp nhận không hợp lệ: {raw!r}")


def load_active_case_types(connection: sqlite3.Connection) -> list[str]:
    return [
        row[0]
        for row in connection.execute(
            "SELECT Name FROM CatalogItems "
            "WHERE CatalogType='CaseType' AND IsActive=1 "
            "ORDER BY DisplayOrder, Id"
        )
    ]


def map_case_type(raw_value, active_case_types: Iterable[str]) -> str:
    raw = "" if raw_value is None else unicodedata.normalize("NFC", str(raw_value))
    active = list(active_case_types)
    if raw in active:
        return raw
    normalized = raw.strip().casefold()
    matches = [item for item in active if item.casefold() == normalized]
    return matches[0] if len(matches) == 1 else ""


def validate_headers(worksheet) -> None:
    for column, expected in EXPECTED_HEADERS.items():
        actual = text(worksheet.cell(1, column).value)
        if actual != expected:
            raise ValueError(
                f"Sai tiêu đề sheet {SHEET_NAME} cột {column}: "
                f"cần {expected!r}, nhận {actual!r}"
            )


def load_source_records(
    workbook_path: Path,
    active_case_types: list[str],
) -> tuple[list[SourceRecord], list[tuple[int, str]], int]:
    workbook = load_workbook(workbook_path, read_only=True, data_only=True)
    try:
        if SHEET_NAME not in workbook.sheetnames:
            raise ValueError(f"Không tìm thấy sheet {SHEET_NAME!r}")
        worksheet = workbook[SHEET_NAME]
        validate_headers(worksheet)

        source_values = []
        last_data_row = 0
        for excel_row, values in enumerate(
            worksheet.iter_rows(
                min_row=FIRST_NEW_EXCEL_ROW,
                max_row=worksheet.max_row,
                max_col=8,
                values_only=True,
            ),
            FIRST_NEW_EXCEL_ROW,
        ):
            values = list(values)
            source_values.append((excel_row, values))
            if text(values[5]) or text(values[7]):
                last_data_row = excel_row

        if last_data_row < FIRST_NEW_EXCEL_ROW:
            raise ValueError("Không tìm thấy hồ sơ mới có người gửi hoặc nội dung")

        records: list[SourceRecord] = []
        duplicates: list[tuple[int, str]] = []
        seen_codes: set[str] = set()
        for excel_row, values in source_values:
            if excel_row > last_data_row:
                break
            code = record_code_text(values[0])
            if not code:
                raise ValueError(f"Dòng Excel {excel_row}: STT trống, không thể tạo mã hồ sơ")
            key = code.casefold()
            if key in seen_codes:
                duplicates.append((excel_row, code))
                continue
            seen_codes.add(key)

            raw_sender = text(values[5])
            raw_content = text(values[7])
            raw_case_type = text(values[2])
            records.append(
                SourceRecord(
                    excel_row=excel_row,
                    record_code=code,
                    received_date=to_received_date(values[1], excel_row),
                    raw_case_type=raw_case_type,
                    case_type=map_case_type(values[2], active_case_types),
                    raw_sender=raw_sender,
                    sender_name=extract_sender_name(raw_sender),
                    raw_content=raw_content,
                    content=build_content(raw_sender, raw_content),
                )
            )
        return records, duplicates, last_data_row
    finally:
        workbook.close()


def source_sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest().upper()


def backup_database(connection: sqlite3.Connection, database_path: Path) -> Path:
    stamp = datetime.now(VN_TIMEZONE).strftime("%Y%m%d_%H%M%S")
    backup_root = (
        database_path.parent.parent / "Backup"
        if database_path.parent.name.casefold() == "data"
        else database_path.parent / "Backup"
    )
    backup_folder = backup_root / f"pre_import_nhap_ket_qua_{stamp}"
    backup_folder.mkdir(parents=True, exist_ok=False)
    backup_path = backup_folder / database_path.name
    destination = sqlite3.connect(backup_path)
    try:
        connection.backup(destination)
    finally:
        destination.close()
    return backup_path


def print_summary(
    records: list[SourceRecord],
    duplicates: list[tuple[int, str]],
    existing_codes: set[str],
    last_data_row: int,
    workbook_path: Path,
) -> list[SourceRecord]:
    pending = [record for record in records if record.record_code.casefold() not in existing_codes]
    already_present = [record for record in records if record.record_code.casefold() in existing_codes]
    raw_type_counts = Counter(record.raw_case_type or "(trống)" for record in records)
    mapped_type_counts = Counter(record.case_type or "(trống)" for record in records)
    warnings = sender_warnings(records)

    print("Nguồn:", workbook_path)
    print("SHA-256:", source_sha256(workbook_path))
    print(f"Dòng Excel mới: {FIRST_NEW_EXCEL_ROW}-{last_data_row}")
    print(f"Dòng nguồn: {len(records) + len(duplicates):,}")
    print(f"Giữ lại sau trùng STT: {len(records):,}")
    print("Bỏ dòng STT trùng (giữ dòng đầu):", duplicates)
    print(f"Đã tồn tại theo mã trực tiếp: {len(already_present):,}")
    print(f"Sẽ thêm mới: {len(pending):,}")
    print("Loại đơn nguồn:", dict(raw_type_counts))
    print("Loại vụ việc sau map:", dict(mapped_type_counts))
    print("Người gửi trống:", [r.record_code for r in records if not r.raw_sender])
    print("Tên người gửi tách trống:", [r.record_code for r in records if not r.sender_name])
    print("Nội dung Excel trống:", [r.record_code for r in records if not r.raw_content])
    print("Cảnh báo tách người gửi:", warnings[:30], "tổng", len(warnings))
    print("Mẫu đầu:")
    for record in records[:3]:
        print(record)
    print("Mẫu cuối:")
    for record in records[-3:]:
        print(record)
    return pending


def sender_warnings(records: Iterable[SourceRecord]) -> list[tuple[int, str, str]]:
    warnings = []
    for record in records:
        name = record.sender_name
        if record.raw_sender and not name:
            warnings.append((record.excel_row, record.record_code, "không tách được tên"))
            continue
        if not name:
            continue
        is_org_or_group = bool(
            ORGANIZATION_PREFIX_RE.match(name) or COLLECTIVE_PREFIX_RE.match(name)
        )
        suspicious = (
            (not is_org_or_group and len(name) > 70)
            or BIOGRAPHY_RE.search(name)
            or ADDRESS_RE.search(name)
            or (not is_org_or_group and re.search(r"\d", name))
            or (not is_org_or_group and len(name.split()) > 8)
            or (not is_org_or_group and SUSPICIOUS_PERSON_NAME_RE.search(name))
            or (is_org_or_group and SUSPICIOUS_ORGANIZATION_NAME_RE.search(name))
        )
        if suspicious:
            warnings.append((record.excel_row, record.record_code, name))
    return warnings


def insert_records(
    connection: sqlite3.Connection,
    pending: list[SourceRecord],
) -> tuple[int, Path]:
    baseline_count = connection.execute("SELECT COUNT(*) FROM Records").fetchone()[0]
    database_path = Path(connection.execute("PRAGMA database_list").fetchone()[2]).resolve()
    backup_path = backup_database(connection, database_path)
    now = datetime.now(VN_TIMEZONE).strftime("%Y-%m-%dT%H:%M:%S.0000000+07:00")
    insert_sql = """
INSERT INTO Records (
    RecordCode, ReceivedDate, ReceiveSource, ReceiverName, SenderName,
    SenderPhone, ContactAddress, AreaName, IncidentAddress, Content,
    CaseType, ContentGroup, Field, RelatedPerson, ExpectedHandlingMethod,
    SenderExpectedHandlingMethod, SeverityLevel, ExpectedResultDate, Status,
    ProcessorName, Note, AdditionalNote, CreatedAt, UpdatedAt
) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)
"""

    try:
        connection.execute("BEGIN IMMEDIATE")
        live_codes = {
            str(row[0]).strip().casefold()
            for row in connection.execute("SELECT RecordCode FROM Records")
        }
        collisions = [r.record_code for r in pending if r.record_code.casefold() in live_codes]
        if collisions:
            raise RuntimeError("Mã hồ sơ đã xuất hiện sau dry-run: " + ", ".join(collisions))

        connection.executemany(
            insert_sql,
            [
                (
                    record.record_code,
                    record.received_date,
                    "",
                    "",
                    record.sender_name,
                    "",
                    "",
                    "",
                    "",
                    record.content,
                    record.case_type,
                    "",
                    "",
                    "",
                    "",
                    "",
                    "",
                    "",
                    "Mới tiếp nhận",
                    "",
                    "",
                    "",
                    now,
                    now,
                )
                for record in pending
            ],
        )

        final_count = connection.execute("SELECT COUNT(*) FROM Records").fetchone()[0]
        expected_count = baseline_count + len(pending)
        if final_count != expected_count:
            raise RuntimeError(
                f"Sai số lượng sau nhập: cần {expected_count}, nhận {final_count}"
            )
        inserted_count = connection.execute(
            "SELECT COUNT(*) FROM Records WHERE CreatedAt=? AND UpdatedAt=?",
            (now, now),
        ).fetchone()[0]
        if inserted_count != len(pending):
            raise RuntimeError(
                f"Không xác nhận đủ dòng vừa nhập: cần {len(pending)}, nhận {inserted_count}"
            )
        connection.commit()
    except Exception:
        connection.rollback()
        raise
    return len(pending), backup_path


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("database_path", type=Path)
    parser.add_argument("workbook_path", type=Path)
    parser.add_argument("--apply", action="store_true")
    return parser.parse_args()


def main() -> None:
    args = parse_args()
    database_path = args.database_path.resolve()
    workbook_path = args.workbook_path.resolve()
    if not database_path.is_file():
        raise FileNotFoundError(database_path)
    if not workbook_path.is_file():
        raise FileNotFoundError(workbook_path)

    connection = sqlite3.connect(database_path)
    try:
        connection.execute("PRAGMA foreign_keys=ON")
        integrity = connection.execute("PRAGMA integrity_check").fetchone()[0]
        if integrity != "ok":
            raise RuntimeError(f"SQLite integrity_check trước nhập: {integrity}")
        active_case_types = load_active_case_types(connection)
        records, duplicates, last_data_row = load_source_records(
            workbook_path,
            active_case_types,
        )
        existing_codes = {
            str(row[0]).strip().casefold()
            for row in connection.execute("SELECT RecordCode FROM Records")
        }
        pending = print_summary(
            records,
            duplicates,
            existing_codes,
            last_data_row,
            workbook_path,
        )
        if not args.apply:
            print("DRY-RUN: chưa ghi dữ liệu. Dùng --apply để thực hiện.")
            return
        count, backup_path = insert_records(connection, pending)
        print(f"Đã thêm {count:,} hồ sơ.")
        print("Bản sao trước nhập:", backup_path)
    finally:
        connection.close()


if __name__ == "__main__":
    main()
