using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using QuanLyHoSo.Infrastructure.Configuration;
using QuanLyHoSo.Infrastructure.Network;
using QuanLyHoSo.Infrastructure.Security;
using QuanLyHoSo.Models;
using Xunit;

namespace QuanLyHoSo.IntegrationTests
{
    public class LanPipeTests
    {
        [Fact]
        public void Endpoint_AcceptsOnlyApplicationPipe()
        {
            Assert.Equal("smb://server/QuanLyHoSo", AppPathSettings.NormalizeAdminServerUrl(@"\\SERVER\pipe\QuanLyHoSo"));
            Assert.Throws<ArgumentException>(() => AppPathSettings.NormalizeAdminServerUrl(@"\\SERVER\Data\quanlyhoso.db"));
            Assert.Throws<ArgumentException>(() => AppPathSettings.NormalizeAdminServerUrl("smb://server/other"));
        }

        [Fact]
        public void DualMode_BothListenersAnswer_ButSessionsAreTransportBound()
        {
            if (!OperatingSystem.IsWindows()) return;
            using var db = new TestDatabase();
            using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var url = "http://127.0.0.1:" + ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            AppPathSettings.UseServerMode(db.DatabasePath, Path.Combine(db.RootPath, "logs"), url);
            AppPathSettings.Current.AlsoListenOnSmb = true;
            var server = new LanDataServer(db.Service, localPipeOnly: true);
            server.Start();
            try
            {
                using var http = new LanDataClient();
                http.Ping();
                AppPathSettings.UseServerMode(db.DatabasePath, Path.Combine(db.RootPath, "logs"), "smb://localhost/QuanLyHoSo");
                using var pipe = new LanDataClient();
                pipe.Ping();
                AuthContext.SignIn(pipe.Call<AppUser>("auth/login", new LoginRequest { UserName = "admin", Password = "admin123" }));
                Assert.Throws<InvalidOperationException>(() => http.Call<int>("records/count", new FilteredRecordsRequest()));
                Assert.Equal(0, pipe.Call<int>("records/count", new FilteredRecordsRequest()));
            }
            finally { server.Stop(); AuthContext.SignOut(); }
        }

        [Fact]
        [Trait("Category", "Regression")]
        public void LocalPipe_RequiresLogin_TransfersFiles_AndClearsSessionsOnRestart()
        {
            if (!OperatingSystem.IsWindows()) return;
            using var db = new TestDatabase();
            AppPathSettings.UseServerMode(db.DatabasePath, Path.Combine(db.RootPath, "logs"), "smb://localhost/QuanLyHoSo");
            var server = new LanDataServer(db.Service, localPipeOnly: true);
            server.Start();
            try
            {
                using var client = new LanDataClient();
                AuthContext.SignOut();
                client.Ping();
                Assert.Equal(1, server.ConnectedClientCount);
                Assert.Throws<InvalidOperationException>(() => client.Call<int>("records/count", new FilteredRecordsRequest()));
                var user = client.Call<AppUser>("auth/login", new LoginRequest { UserName = "admin", Password = "admin123" });
                AuthContext.SignIn(user);
                var record = db.NewRecord();
                var bytes = new byte[170003];
                new Random(123).NextBytes(bytes);
                const string name = "Hồ sơ mẫu.pdf";
                record.Attachments = new[] { new AttachmentDraft { FileName = name, Content = bytes } };
                var code = client.Call<string>("records/save", new SaveRecordFormRequest { Record = record });
                var path = Path.Combine(db.RootPath, name);
                client.DownloadFile("attachments/download", new AttachmentDownloadRequest { RecordCode = code, FileName = name }, path);
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Assert.Throws<InvalidOperationException>(() => client.DownloadFile("attachments/download",
                    new AttachmentDownloadRequest { RecordCode = code, FileName = "missing.pdf" }, path));
                Assert.Equal(bytes, File.ReadAllBytes(path));
                Parallel.ForEach(Enumerable.Range(0, 4), i => client.Ping());
                server.Stop();
                Assert.False(server.IsRunning);
                server.Start();
                Assert.Throws<InvalidOperationException>(() => client.Call<int>("records/count", new FilteredRecordsRequest()));
            }
            finally { server.Stop(); AuthContext.SignOut(); }
        }
    }
}
