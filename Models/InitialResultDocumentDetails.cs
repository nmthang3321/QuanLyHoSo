using System;
using System.Collections.Generic;
using System.Linq;

namespace QuanLyHoSo.Models
{
    public sealed class GuidanceItem
    {
        public string Content { get; set; }
        public string Basis { get; set; }
        public string Agency { get; set; }
    }

    public class DocumentFormFields
    {
        public GuidanceItem[] Items { get; set; } = new[] { new GuidanceItem(), new GuidanceItem() };
        public string Recipient { get; set; }
        public string PreviousResult { get; set; }
        public string OutgoingNumber { get; set; }
        public string NoticeNumber { get; set; }
        public string Destination { get; set; }
        public string LegalBasis { get; set; }
        public string Direction { get; set; }
        public string GuidanceNumber { get; set; }

        public string Signer { get; set; }
        public string Archive { get; set; }
        public string TransferNumber { get; set; }
        public DateTime? TransferDate { get; set; }
        public DateTime? ComplaintDate { get; set; }
        public string Review { get; set; }
        public string Proposal { get; set; }
        public string CommanderApproverName { get; set; }
        public string ProposingOfficerName { get; set; }
        public string LeaderApproverName { get; set; }
    }

    public sealed class InitialResultDocumentDetails : DocumentFormFields
    {
        public const string ProposalFile = "176_M01_PHIẾU ĐỀ XUẤT XỬ LÝ ĐƠN.docx";
        public static IReadOnlyList<string> Templates { get; } = Array.AsReadOnly(new[]
        {
            ProposalFile,
            "176_M02_PHIẾU CHUYỂN ĐƠN.docx",
            "176_M03_THÔNG BÁO.docx",
            "176_M04_PHIẾU HƯỚNG DẪN.docx",
            "176_M05_PHIẾU HƯỚNG DẪN ĐƠN NHIỀU NỘI DUNG.docx"
        });

        // Older clients omit the selection and request all missing forms.
        public string[] SelectedTemplates { get; set; }
        public bool Includes(string name) => SelectedTemplates == null || SelectedTemplates.Contains(name);

        public Dictionary<string, DocumentFormFields> Forms { get; set; }
        public DocumentFormFields FieldsFor(string file) =>
            Forms != null && file != ProposalFile && Forms.TryGetValue(file, out var fields) ? fields : this;

        public string GetValidationMessage()
        {
            if (SelectedTemplates?.Length == 0) return "Vui lòng chọn ít nhất một mẫu cần tạo.";
            if (SelectedTemplates?.Any(name => !Templates.Contains(name)) == true) return "Mẫu tài liệu không hợp lệ.";
            foreach (var file in Templates.Where(Includes))
                if (FieldsFor(file)?.ComplaintDate == null)
                    return file.Substring(4, 3) + " · Vui lòng chọn ngày đề đơn.";
            if (!Includes(ProposalFile)) return string.Empty;
            if (string.IsNullOrWhiteSpace(TransferNumber)) return "Vui lòng nhập phiếu chuyển đơn số.";
            if (!TransferDate.HasValue) return "Vui lòng chọn ngày phiếu chuyển đơn.";
            if (string.IsNullOrWhiteSpace(Review)) return "Vui lòng nhập nhận xét.";
            if (string.IsNullOrWhiteSpace(Proposal)) return "Vui lòng nhập đề xuất.";
            if (string.IsNullOrWhiteSpace(CommanderApproverName)) return "Vui lòng nhập tên đội trưởng.";
            if (string.IsNullOrWhiteSpace(ProposingOfficerName)) return "Vui lòng chọn người xử lý để điền cán bộ đề xuất.";
            if (string.IsNullOrWhiteSpace(LeaderApproverName)) return "Vui lòng nhập tên lãnh đạo duyệt.";
            return string.Empty;
        }
    }
}
