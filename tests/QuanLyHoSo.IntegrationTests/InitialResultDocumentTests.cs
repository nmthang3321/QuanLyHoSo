using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using QuanLyHoSo.Infrastructure.Documents;
using QuanLyHoSo.Infrastructure.Network;
using QuanLyHoSo.Models;
using Xunit;

namespace QuanLyHoSo.IntegrationTests
{
    public sealed class InitialResultDocumentTests
    {
        private static InitialResultDocumentDetails Details() => new InitialResultDocumentDetails
        {
            TransferNumber = "  456/PC-VKS-TTra  ",
            TransferDate = new DateTime(2026, 8, 15),
            ComplaintDate = new DateTime(2026, 8, 10),
            Review = "Nhận xét dòng thứ nhất\nNhận xét dòng thứ hai",
            Proposal = "Đề xuất dòng thứ nhất\nĐề xuất dòng thứ hai",
            CommanderApproverName = "Nguyễn Văn Đội Trưởng",
            ProposingOfficerName = "Lê Văn Cán Bộ",
            LeaderApproverName = "Trần Văn Lãnh Đạo"
        };

        [Fact]
        [Trait("Category", "Regression")]
        public void Generate_ShouldFillFiveOriginalFormsAndPreserveFormatting()
        {
            using var db = new TestDatabase();
            var record = db.NewRecord("document-fields");
            record.SenderPhone = "0900000000";
            var details = Details();
            details.Destination = "Cơ quan thử nghiệm";
            details.GuidanceNumber = "567";
            details.LegalBasis = "Căn cứ chung";
            details.OutgoingNumber = "789";
            details.NoticeNumber = "888";
            details.Items = Enumerable.Range(1, 3).Select(i => new GuidanceItem
                { Content = "Vấn đề " + i, Basis = "Điều " + i, Agency = "Đơn vị " + i }).ToArray();
            var generated = InitialResultDocumentGenerator.Generate(record, "HS-DOC-456", "20/08/2026", db.RootPath, documentDetails: details);
            Assert.Equal(5, generated.Count);
            Assert.Equal(InitialResultDocumentGenerator.Templates, generated.Select(x => x.FileName));
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            foreach (var attachment in generated)
            {
                using var archive = ZipFile.OpenRead(attachment.FilePath);
                using var stream = archive.GetEntry("word/document.xml").Open();
                var xml = XDocument.Load(stream);
                var text = string.Concat(xml.Descendants(w + "t").Select(t => t.Value));
                Assert.Contains("10/08/2026", text);
                Assert.Contains(record.SenderName, text);
                Assert.Contains(record.ContactAddress, text);
                Assert.NotEmpty(xml.Descendants(w + "footnoteReference"));
                Assert.NotNull(archive.GetEntry("word/header1.xml"));
                Assert.NotEmpty(xml.Descendants(w + "rPr"));
                Assert.Empty(xml.Descendants(w + "highlight"));
                if (!attachment.FileName.Contains("M03") && !attachment.FileName.Contains("M05"))
                    Assert.Contains(record.Content, text);
                if (attachment.FileName.Contains("M01"))
                {
                    Assert.Contains(details.CommanderApproverName, text);
                    Assert.Contains(details.ProposingOfficerName, text);
                    Assert.Contains(details.LeaderApproverName, text);
                    foreach (var line in (details.Review + "\n" + details.Proposal).Split('\n')) Assert.Contains(line, text);
                    Assert.Contains(xml.Descendants(w + "r"), r => r.Value.Contains("Nhận xét dòng thứ hai") && r.Element(w + "br") != null);
                }
                if (attachment.FileName.Contains("M02")) Assert.Contains("789/PC-PC01-Đ4", text);
                if (attachment.FileName.Contains("M03"))
                {
                    Assert.Contains("888/TB-PC01-Đ4", text);
                    Assert.Contains(record.SenderPhone, text);
                }
                if (attachment.FileName.Contains("M02") || attachment.FileName.Contains("M03")) Assert.Contains(details.Destination, text);
                if (attachment.FileName.Contains("M04") || attachment.FileName.Contains("M05"))
                    Assert.Contains("567/PHD-PC01-Đ4", text);
                if (attachment.FileName.Contains("M04"))
                {
                    Assert.Contains(details.Destination, text);
                    Assert.Contains(details.LegalBasis, text);
                }
                if (attachment.FileName.Contains("M05"))
                {
                    Assert.DoesNotContain(details.Items[2].Content, text);
                    Assert.Equal(2, xml.Descendants(w + "p").Count(p => p.Value.StartsWith("- Nội dung")));
                    foreach (var item in details.Items.Take(2))
                    {
                        Assert.Contains(item.Content, text);
                        Assert.Contains(item.Basis, text);
                        Assert.Contains(item.Agency, text);
                    }
                }
            }
            Assert.Empty(InitialResultDocumentGenerator.Generate(record, "HS-DOC-456", "20/08/2026", db.RootPath, generated, details));
        }

        [Fact]
        public void SharedFields_ShouldRoundTripAndFillBothFixedRows()
        {
            using var db = new TestDatabase();
            var details = Details();
            details.LegalBasis = "Căn cứ chung";
            details.Destination = "Đơn vị chung";
            details.Items[0].Content = "Nội dung đầu";
            details.Items[1].Content = "Nội dung sau";
            var restored = JsonSerializer.Deserialize<InitialResultDocumentDetails>(JsonSerializer.Serialize(details));
            var files = InitialResultDocumentGenerator.Generate(db.NewRecord(), "TEST", "20/08/2026", db.RootPath, documentDetails: restored);
            Assert.Equal(5, files.Count);
            foreach (var file in files.Where(f => !f.FileName.Contains("M01")))
            {
                using var archive = ZipFile.OpenRead(file.FilePath);
                using var stream = archive.GetEntry("word/document.xml").Open();
                var text = XDocument.Load(stream).Root.Value;
                Assert.Contains(details.LegalBasis, text);
                Assert.Contains(details.Destination, text);
                if (file.FileName.Contains("M05"))
                {
                    Assert.Equal(2, text.Split(details.LegalBasis).Length - 1);
                    Assert.Equal(2, text.Split(details.Destination).Length - 1);
                    foreach (var item in details.Items) Assert.Contains(item.Content, text);
                }
            }
        }

        [Theory]
        [InlineData("number")]
        [InlineData("transfer-date")]
        [InlineData("complaint-date")]
        [InlineData("review")]
        [InlineData("proposal")]
        [InlineData("commander")]
        [InlineData("officer")]
        [InlineData("leader")]
        [Trait("Category", "Regression")]
        public void Update_ShouldRejectMissingTransferFieldsWithoutChangingRecord(string missing)
        {
            using var db = new TestDatabase();
            var code = db.Service.SaveRecordForm(db.NewRecord());
            var original = db.Service.GetProcessingRecordDetail(code);
            var details = Details();
            if (missing == "number") details.TransferNumber = "  ";
            if (missing == "transfer-date") details.TransferDate = null;
            if (missing == "complaint-date") details.ComplaintDate = null;
            if (missing == "review") details.Review = "  ";
            if (missing == "proposal") details.Proposal = "  ";
            if (missing == "commander") details.CommanderApproverName = "  ";
            if (missing == "officer") details.ProposingOfficerName = "  ";
            if (missing == "leader") details.LeaderApproverName = "  ";
            Assert.Throws<InvalidOperationException>(() => db.Service.UpdateProcessingRecord(code,
                "Kết quả xử lý ban đầu", DateTime.Now, "Integration Admin", "Nội dung", "", "",
                Array.Empty<AttachmentDraft>(), true, details));
            Assert.Equal(original.Status, db.Service.GetProcessingRecordDetail(code).Status);
        }

        [Fact]
        [Trait("Category", "Regression")]
        public void TransferDetails_ShouldRoundTripThroughLanRequest()
        {
            var request = new UpdateProcessingRequest { GenerateInitialResultDocuments = true, DocumentDetails = Details() };
            var restored = JsonSerializer.Deserialize<UpdateProcessingRequest>(JsonSerializer.Serialize(request));
            Assert.Equal(request.DocumentDetails.TransferNumber, restored.DocumentDetails.TransferNumber);
            Assert.Equal(request.DocumentDetails.TransferDate, restored.DocumentDetails.TransferDate);
            Assert.Equal(request.DocumentDetails.ComplaintDate, restored.DocumentDetails.ComplaintDate);
            Assert.Equal(request.DocumentDetails.Review, restored.DocumentDetails.Review);
            Assert.Equal(request.DocumentDetails.Proposal, restored.DocumentDetails.Proposal);
            Assert.Equal(request.DocumentDetails.CommanderApproverName, restored.DocumentDetails.CommanderApproverName);
            Assert.Equal(request.DocumentDetails.ProposingOfficerName, restored.DocumentDetails.ProposingOfficerName);
            Assert.Equal(request.DocumentDetails.LeaderApproverName, restored.DocumentDetails.LeaderApproverName);
        }

        [Fact]
        [Trait("Category", "Regression")]
        public void ProcessingSteps_ShouldFollowEightStepWorkflowOrder()
        {
            using var db = new TestDatabase();
            var code = db.Service.SaveRecordForm(db.NewRecord("nine-step-workflow"));

            db.Service.UpdateProcessingRecord(
                code,
                "Chuyển cơ quan khác",
                DateTime.Now,
                "Integration Admin",
                "Đã được lãnh đạo duyệt và chuyển cơ quan xử lý.",
                string.Empty,
                "Cơ quan kiểm thử",
                Array.Empty<AttachmentDraft>());

            var detail = db.Service.GetProcessingRecordDetail(code);
            Assert.Equal(new[]
            {
                "Tiếp nhận",
                "Phân loại",
                "Phân công",
                "Xác minh",
                "Kết quả xử lý ban đầu",
                "Chuyển cơ quan khác",
                "Chờ kết quả",
                "Lưu hồ sơ"
            }, detail.Steps.Select(step => step.Title));
            Assert.Equal("Chờ kết quả", detail.Status);
            Assert.True(detail.Steps.Single(step => step.Title == "Chuyển cơ quan khác").IsDone);
            Assert.True(detail.Steps.Single(step => step.Title == "Chờ kết quả").IsCurrent);
            Assert.Equal("Chuyển đến: Cơ quan kiểm thử.",
                detail.History.Single(item => item.Title == "Chuyển cơ quan khác").Content);
            Assert.Equal("Đã được lãnh đạo duyệt và chuyển cơ quan xử lý.",
                detail.History.Single(item => item.Title == "Chờ kết quả").Content);
        }

        [Fact]
        [Trait("Category", "Regression")]
        public void FilteredRecords_ShouldExposeDocumentAndTransferColumns()
        {
            using var db = new TestDatabase();
            var code = db.Service.SaveRecordForm(db.NewRecord("filtered-record-columns"));

            db.Service.UpdateProcessingRecord(code,
                "Kết quả xử lý ban đầu",
                DateTime.Now,
                "Integration Admin",
                "Hoàn tất xác minh và trình duyệt.",
                string.Empty,
                string.Empty,
                Array.Empty<AttachmentDraft>(),
                true,
                new InitialResultDocumentDetails
                {
                    TransferNumber = "BC-101/2026",
                    TransferDate = new DateTime(2026, 9, 20),
                    ComplaintDate = new DateTime(2026, 9, 18),
                    Review = "Nhận xét kiểm thử",
                    Proposal = "Đề xuất kiểm thử",
                    CommanderApproverName = "Đội trưởng Nguyễn Văn A",
                    ProposingOfficerName = "Integration Admin",
                    LeaderApproverName = "Lãnh đạo Trần Thị B"
                });

            var atStep5 = db.Service.GetFilteredRecords(searchText: code);
            var row = atStep5.Single();
            Assert.Equal("Đội trưởng Nguyễn Văn A", row.CommanderApproverName);
            Assert.Equal("Lãnh đạo Trần Thị B", row.LeaderApproverName);
            Assert.Equal("BC-101/2026", row.TransferDocumentNumber);
            Assert.Equal("20/09/2026", row.TransferDocumentDate);
            Assert.Equal(string.Empty, row.TransferredToAgency);
            Assert.Equal(string.Empty, row.AgencyResult);

            db.Service.UpdateProcessingRecord(code,
                "Chuyển cơ quan khác",
                DateTime.Now.AddMinutes(5),
                "Integration Admin",
                "Chuyển hồ sơ sang cơ quan có thẩm quyền.",
                string.Empty,
                "Cơ quan kiểm thử",
                Array.Empty<AttachmentDraft>());

            row = db.Service.GetFilteredRecords(searchText: code).Single();
            Assert.Equal("Cơ quan kiểm thử", row.TransferredToAgency);
            Assert.Equal("Đội trưởng Nguyễn Văn A", row.CommanderApproverName);

            db.Service.UpdateProcessingRecord(code,
                "Đã giải quyết",
                DateTime.Now.AddMinutes(10),
                "Integration Admin",
                "Cơ quan kiểm thử đã xử lý xong và trả kết quả.",
                string.Empty,
                string.Empty,
                Array.Empty<AttachmentDraft>());

            row = db.Service.GetFilteredRecords(searchText: code).Single();
            Assert.Equal("Cơ quan kiểm thử", row.TransferredToAgency);
            Assert.Equal("Cơ quan kiểm thử đã xử lý xong và trả kết quả.", row.AgencyResult);
        }
    }
}
