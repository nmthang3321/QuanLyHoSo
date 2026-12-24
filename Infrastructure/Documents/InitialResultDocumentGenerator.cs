using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using QuanLyHoSo.Models;

namespace QuanLyHoSo.Infrastructure.Documents
{
    public static class InitialResultDocumentGenerator
    {
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        public static IReadOnlyList<string> Templates => InitialResultDocumentDetails.Templates;

        public static bool HasDocument(IEnumerable<AttachmentDraft> attachments, string documentFileName)
        {
            var stem = Path.GetFileNameWithoutExtension(documentFileName);
            return (attachments ?? Array.Empty<AttachmentDraft>()).Any(attachment =>
            {
                var name = attachment.FileName;
                if (string.Equals(name, documentFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                var prefix = stem + "_";
                return name != null
                    && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
                    && DateTime.TryParseExact(name.Substring(prefix.Length, name.Length - prefix.Length - 5),
                        "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            });
        }

        public static IReadOnlyList<AttachmentDraft> Generate(RecordFormDraft record, string recordCode, string processingDate, string outputRoot, IReadOnlyList<AttachmentDraft> existingAttachments = null, InitialResultDocumentDetails documentDetails = null)
        {
            if (record == null || string.IsNullOrWhiteSpace(recordCode))
            {
                return Array.Empty<AttachmentDraft>();
            }
            if (documentDetails != null && !string.IsNullOrEmpty(documentDetails.GetValidationMessage()))
                throw new InvalidOperationException(documentDetails.GetValidationMessage());

            var templateRoot = GetTemplateRoot();

            var outputFolder = Path.Combine(outputRoot, SanitizeFileName(recordCode));
            var generated = new List<AttachmentDraft>();
            foreach (var name in Templates)
            {
                if (documentDetails != null && !documentDetails.Includes(name)) continue;
                if (HasDocument(existingAttachments ?? record.Attachments, name)) continue;
                var source = Path.Combine(templateRoot, name);
                if (!File.Exists(source)) throw new FileNotFoundException("Thiếu mẫu " + name, source);

                // Edit only the body in memory. Keep header, styles, footnotes and other parts intact.
                using var buffer = new MemoryStream();
                using (var input = File.OpenRead(source)) input.CopyTo(buffer);
                using (var zip = new ZipArchive(buffer, ZipArchiveMode.Update, true))
                {
                    var entry = zip.GetEntry("word/document.xml") ?? throw new InvalidDataException(name);
                    XDocument doc;
                    using (var input = entry.Open()) doc = XDocument.Load(input, LoadOptions.PreserveWhitespace);
                    Fill(doc, name, record, NormalizeDate(processingDate), documentDetails?.FieldsFor(name) ?? new DocumentFormFields());
                    using var output = entry.Open();
                    output.SetLength(0);
                    doc.Save(output, SaveOptions.DisableFormatting);
                }
                Directory.CreateDirectory(outputFolder);
                var path = GetWritableOutputPath(outputFolder, name);
                File.WriteAllBytes(path, buffer.ToArray());
                generated.Add(new AttachmentDraft
                {
                    FileName = Path.GetFileName(path),
                    FileSize = FormatFileSize(buffer.Length),
                    FilePath = path
                });
            }
            return generated;
        }

        private static string GetTemplateRoot()
        {
            var templateRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "doc", "templates");
            if (Directory.Exists(templateRoot))
            {
                return templateRoot;
            }

            templateRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "doc", "templates");
            if (Directory.Exists(templateRoot))
            {
                return templateRoot;
            }

            return Path.Combine(Environment.CurrentDirectory, "doc", "templates");
        }

        private static string Text(XElement p) => string.Concat(p.Descendants(W + "t").Select(t => t.Value));

        // Word splits dotted blanks across runs. Work backwards so inserted data never
        // becomes a match and the offsets of all preceding blanks remain valid.
        private static void FillDots(XElement p, params string[] values)
        {
            var nodes = p.Descendants(W + "t").ToArray();
            var matches = Regex.Matches(Text(p), @"[….]+/[….]+/[….]+|[…][….]*|\.\.+");
            if (matches.Count != values.Length)
                throw new InvalidDataException("Vị trí điền không khớp mẫu: " + Text(p));
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                if (string.IsNullOrWhiteSpace(values[i])) continue;
                var match = matches[i];
                var offset = 0;
                foreach (var node in nodes)
                {
                    int start = Math.Max(0, match.Index - offset);
                    int end = Math.Min(node.Value.Length, match.Index + match.Length - offset);
                    bool first = offset <= match.Index;
                    offset += node.Value.Length;
                    if (end <= start) continue;
                    node.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                    node.Value = node.Value.Substring(0, start) + (first ? values[i] : "") + node.Value.Substring(end);
                    if (offset >= match.Index + match.Length) break;
                }
            }
        }

        private static void FillLine(XElement p, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var tab = p.Elements(W + "r").Elements(W + "tab").Single();
            tab.ReplaceWith(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), " " + value.Trim()));
        }

        private static void Sign(XElement p, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            p.Add(new XElement(W + "r", new XElement(W + "br"), new XElement(W + "br"),
                new XElement(W + "br"), new XElement(W + "br"), new XElement(W + "t", name.Trim())));
        }

        private static void Fill(XDocument doc, string file, RecordFormDraft r, string date, DocumentFormFields d)
        {
            var paragraphs = doc.Descendants(W + "p").ToList();
            XElement Find(string label) => paragraphs.Single(p => Text(p).TrimStart().StartsWith(label, StringComparison.Ordinal));
            var day = DateTime.ParseExact(date, "dd/MM/yyyy", CultureInfo.InvariantCulture);
            var complaint = d.ComplaintDate?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var type = string.IsNullOrWhiteSpace(r.CaseType) ? null : " " + r.CaseType.Trim() + " ";
            var sender = r.SenderName?.Trim();
            var address = r.ContactAddress?.Trim();
            var greeting = Find("Kính gửi");
            var received = paragraphs.Single(p => Text(p).Contains("nhận được đơn"));
            // The signature dates in M01 belong to the actual approvers.
            FillDots(Find("An Giang, ngày"), day.ToString("dd"), " " + day.ToString("MM"), day.ToString("yyyy"));

            if (file == InitialResultDocumentDetails.ProposalFile)
            {
                FillDots(greeting, " " + d.Recipient);
                FillDots(received, r.ReceivedDate, type, complaint);
                FillLine(Find("Đơn ghi tên"), sender);
                FillLine(Find("Địa chỉ"), address);
                FillLine(Find("Nguồn đơn"), r.ReceiveSource);
                FillLine(Find("Tóm tắt"), r.Content);
                FillLine(Find("Kết quả xử lý"), d.PreviousResult);
                FillLine(Find("Nhận xét"), d.Review);
                FillLine(Find("Đề xuất"), d.Proposal);
                var captions = paragraphs.Where(p => Text(p).StartsWith("(Ký và ghi")).ToArray();
                Sign(captions[0], d.CommanderApproverName);
                Sign(captions[1], d.ProposingOfficerName);
                Sign(Find("PHÊ DUYỆT"), d.LeaderApproverName);
            }
            else
            {
                var recipients = Find("Nơi nhận");
                var number = Find("Số:");
                Sign(Find("CHÁNH VĂN PHÒNG"), d.Signer);
                if (file.StartsWith("176_M02_", StringComparison.Ordinal))
                {
                    FillDots(number, d.OutgoingNumber);
                    FillDots(greeting, " " + (d.Recipient ?? d.Destination));
                    FillDots(received, type, complaint);
                    FillLine(Find("Đơn ghi tên"), sender);
                    FillLine(Find("Địa chỉ"), address);
                    FillLine(Find("Tóm tắt"), r.Content);
                    FillDots(Find("Sau khi"), d.LegalBasis, d.Direction, d.Destination);
                    FillDots(recipients, null, null, d.Archive);
                }
                else
                {
                    FillDots(recipients, d.Archive);
                    FillDots(greeting, string.IsNullOrWhiteSpace(sender) ? null : " " + sender);
                    FillDots(Find("Địa chỉ"), " " + address);
                    if (file.StartsWith("176_M05_", StringComparison.Ordinal))
                    {
                        FillDots(number, d.GuidanceNumber);
                        FillDots(received, sender, complaint);
                        var rows = paragraphs.Where(p => Text(p).StartsWith("- Nội dung")).ToList();
                        if (rows.Count != 2) throw new InvalidDataException("Không nhận diện được dòng nội dung M05.");
                        // Keep the footnoted final row last. Repeat the plain row before it.
                        while (rows.Count < (d.Items?.Length ?? 0))
                        {
                            var extra = new XElement(rows[0]);
                            extra.Attributes().Where(a => a.Name.LocalName == "paraId" || a.Name.LocalName == "textId").Remove();
                            rows[rows.Count - 1].AddBeforeSelf(extra);
                            rows.Insert(rows.Count - 1, extra);
                        }
                        for (int i = 0; i < rows.Count; i++)
                        {
                            var item = d.Items?.ElementAtOrDefault(i);
                            if (item == null) continue;
                            var basis = string.IsNullOrWhiteSpace(item.Basis) ? d.LegalBasis : item.Basis;
                            var agency = string.IsNullOrWhiteSpace(item.Agency) ? d.Destination : item.Agency;
                            FillDots(rows[i], " " + item.Content, basis, " " + agency);
                        }
                    }
                    else
                    {
                        FillDots(received, type, sender, complaint);
                        if (file.StartsWith("176_M03_", StringComparison.Ordinal))
                        {
                            FillDots(number, d.NoticeNumber);
                            FillDots(Find("Số điện thoại"), " " + r.SenderPhone);
                            FillDots(Find("Sau khi"), d.LegalBasis, d.Destination);
                        }
                        else
                        {
                            FillDots(number, d.GuidanceNumber);
                            FillLine(received, r.Content);
                            FillDots(Find("Sau khi"), d.LegalBasis);
                            FillDots(paragraphs.Single(p => Text(p).Contains("hướng dẫn ông/bà gửi")), d.Destination);
                        }
                    }
                    if (file.StartsWith("176_M04_") || file.StartsWith("176_M05_"))
                        FillDots(Find("Xin "), complaint == null ? null : " " + complaint);
                }
            }

            foreach (var node in doc.Descendants(W + "t").Where(t => t.Value.Contains('\n') || t.Value.Contains('\r')).ToList())
            {
                var lines = node.Value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                node.Value = lines[0];
                foreach (var line in lines.Skip(1).Reverse())
                    node.AddAfterSelf(new XElement(W + "br"), new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), line));
            }
        }

        private static string GetWritableOutputPath(string outputFolder, string outputFileName)
        {
            var outputPath = Path.Combine(outputFolder, outputFileName);
            if (!File.Exists(outputPath) || CanWriteFile(outputPath))
            {
                return outputPath;
            }

            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(outputFileName);
            var extension = Path.GetExtension(outputFileName);
            var timestamp = DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            return Path.Combine(outputFolder, $"{fileNameWithoutExtension}_{timestamp}{extension}");
        }

        private static bool CanWriteFile(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }


        private static string NormalizeDate(string value)
        {
            if (DateTime.TryParseExact(value, "dd/MM/yyyy HH:mm", CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var exactDate))
            {
                return exactDate.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN"));
            }

            return DateTime.TryParse(value, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var date)
                ? date.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN"))
                : value ?? string.Empty;
        }

        private static string FormatFileSize(long bytes)
        {
            return bytes < 1024 * 1024
                ? $"{Math.Max(1, bytes / 1024)} KB"
                : $"{bytes / (1024d * 1024d):0.0} MB";
        }

        private static string SanitizeFileName(string value)
        {
            var normalized = RecordCodeRules.Normalize(value);
            if (Regex.IsMatch(normalized, @"^HS-\d{4}-\d{6}$", RegexOptions.CultureInvariant))
            {
                // Preserve the established storage layout for existing records.
                return normalized;
            }

            using var sha256 = SHA256.Create();
            var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            return "record-" + BitConverter.ToString(hash, 0, 12).Replace("-", string.Empty).ToLowerInvariant();
        }

    }
}
