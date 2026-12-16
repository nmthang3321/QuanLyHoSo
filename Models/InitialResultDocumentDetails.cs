using System;

namespace QuanLyHoSo.Models
{
    public sealed class GuidanceItem
    {
        public string Content { get; set; }
        public string Basis { get; set; }
        public string Agency { get; set; }
    }

    public sealed class InitialResultDocumentDetails
    {
        public const string ProposalFile = "176_M01_PHIẾU ĐỀ XUẤT XỬ LÝ ĐƠN.docx";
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

        public string GetValidationMessage()
        {
            if (!ComplaintDate.HasValue) return "Vui lòng chọn ngày đề đơn.";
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
