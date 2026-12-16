using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using QuanLyHoSo.Infrastructure.Logging;

namespace QuanLyHoSo.Infrastructure.Network
{
    // One authenticated exchange per connection. No automatic retry of a possibly committed write.
    internal static class LanPipe
    {
        internal const string Name = "QuanLyHoSo";
        private const int MaxJson = 256 * 1024 * 1024;
        private const int Chunk = 32 * 1024;

        private sealed class Header
        {
            public Header() { }
            public string Route { get; set; }
            public string Machine { get; set; }
            public string Kind { get; set; }
            public long Length { get; set; }
        }

        private static async Task ReadExactly(Stream stream, byte[] data, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = await stream.ReadAsync(data, offset, count - offset).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }

        private static async Task<Header> ReadHeader(Stream stream)
        {
            var prefix = new byte[4];
            await ReadExactly(stream, prefix, 4).ConfigureAwait(false);
            int length = BitConverter.ToInt32(prefix, 0);
            if (length <= 0 || length > 4096) throw new InvalidDataException("Invalid pipe header.");
            var bytes = new byte[length];
            await ReadExactly(stream, bytes, length).ConfigureAwait(false);
            return JsonSerializer.Deserialize<Header>(bytes) ?? throw new InvalidDataException();
        }

        private static async Task SendHeader(Stream stream, Header header)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(header);
            await stream.WriteAsync(BitConverter.GetBytes(bytes.Length), 0, 4).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private static async Task<string> ReadText(Stream stream, long length)
        {
            if (length < 0 || length > MaxJson) throw new InvalidDataException("Dữ liệu SMB vượt quá 256 MiB.");
            // Do not allocate the entire declared length before receiving the data.
            using var buffer = new MemoryStream();
            await Copy(stream, buffer, length).ConfigureAwait(false);
            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)length);
        }

        private static async Task Copy(Stream source, Stream target, long length)
        {
            var block = new byte[Chunk];
            while (length > 0)
            {
                int count = (int)Math.Min(length, block.Length);
                await ReadExactly(source, block, count).ConfigureAwait(false);
                await target.WriteAsync(block, 0, count).ConfigureAwait(false);
                length -= count;
            }
        }

        private static async Task SendText(Stream stream, Header header, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > MaxJson) throw new InvalidOperationException("Dữ liệu SMB vượt quá 256 MiB.");
            header.Length = bytes.Length;
            await SendHeader(stream, header).ConfigureAwait(false);
            for (var offset = 0; offset < bytes.Length; offset += Chunk)
                await stream.WriteAsync(bytes, offset, Math.Min(Chunk, bytes.Length - offset)).ConfigureAwait(false);
        }

        internal static async Task<string> Exchange(string host, string route, string json, string destination, CancellationToken token)
        {
            using var pipe = new NamedPipeClientStream(host == "localhost" ? "." : host, Name,
                PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var cancel = token.Register(pipe.Dispose);
            await pipe.ConnectAsync(5000, token).ConfigureAwait(false);
            using var secure = new NegotiateStream(pipe);
            // The interactive Server may run as a domain user, not the machine account.
            var spn = Environment.GetEnvironmentVariable("QUANLYHOSO_PIPE_SPN");
            await secure.AuthenticateAsClientAsync(CredentialCache.DefaultNetworkCredentials, spn ?? "QuanLyHoSo/" + host,
                ProtectionLevel.EncryptAndSign, TokenImpersonationLevel.Identification).ConfigureAwait(false);
            if (!secure.IsEncrypted || !secure.IsSigned || (spn != null && !secure.IsMutuallyAuthenticated))
                throw new System.Security.Authentication.AuthenticationException("Không xác thực được máy chủ SMB.");
            await SendText(secure, new Header { Route = route, Machine = Environment.MachineName, Kind = "request" }, json).ConfigureAwait(false);
            var reply = await ReadHeader(secure).ConfigureAwait(false);
            if (reply.Kind == "error") throw new InvalidOperationException(await ReadText(secure, reply.Length).ConfigureAwait(false));
            if (destination == null && reply.Kind == "json") return await ReadText(secure, reply.Length).ConfigureAwait(false);
            if (destination == null || reply.Kind != "file" || reply.Length < 0) throw new InvalidDataException("Unexpected SMB response.");
            var temp = destination + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, Chunk, true))
                    await Copy(secure, output, reply.Length).ConfigureAwait(false);
                File.Move(temp, destination, true);
                return null;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static async Task Serve(NamedPipeServerStream pipe, Func<string,string,string,string,object> dispatch, CancellationToken stop)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var cancel = timeout.Token.Register(pipe.Dispose);
            using var secure = new NegotiateStream(pipe);
            await secure.AuthenticateAsServerAsync(CredentialCache.DefaultNetworkCredentials,
                ProtectionLevel.EncryptAndSign, TokenImpersonationLevel.Identification);
            using var identity = secure.RemoteIdentity as WindowsIdentity;
            if (!secure.IsEncrypted || !secure.IsSigned || identity == null || !identity.IsAuthenticated || identity.IsAnonymous || identity.IsGuest)
                throw new UnauthorizedAccessException();
            var group = Environment.GetEnvironmentVariable("QUANLYHOSO_PIPE_GROUP");
            if (!string.IsNullOrWhiteSpace(group) && !new WindowsPrincipal(identity).IsInRole(group))
                throw new UnauthorizedAccessException();
            var request = await ReadHeader(secure);
            if (request.Kind != "request" || string.IsNullOrWhiteSpace(request.Route)) throw new InvalidDataException();
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            var body = await ReadText(secure, request.Length);
            timeout.Token.ThrowIfCancellationRequested();
            bool responding = false;
            try
            {
                var result = dispatch(request.Route, body, request.Machine, identity.User.Value);
                if (request.Route == "attachments/download" || request.Route == "settings/backup/download" || request.Route == "settings/update/download")
                {
                    using var file = File.OpenRead((string)result);
                    responding = true;
                    await SendHeader(secure, new Header { Kind = "file", Length = file.Length });
                    await file.CopyToAsync(secure, Chunk);
                }
                else
                {
                    var json = JsonSerializer.Serialize(result);
                    if (Encoding.UTF8.GetByteCount(json) > MaxJson) throw new InvalidOperationException("Dữ liệu SMB vượt quá 256 MiB.");
                    responding = true;
                    await SendText(secure, new Header { Kind = "json" }, json);
                }
            }
            catch (Exception ex) when (!responding)
            {
                AppLogger.Warning("LAN", "PipeRequest", "SMB request failed.", ex);
                var message = ex is InvalidOperationException || ex is UnauthorizedAccessException
                    ? ex.Message : "Không xử lý được yêu cầu. Kiểm tra nhật ký máy chủ.";
                await SendText(secure, new Header { Kind = "error" }, message);
            }
        }

        // Core targets net5.0, where the managed pipe ACL factory is WindowsDesktop-only.
        // Use the Windows API to set the DACL atomically and claim the first instance.
        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Size;
            public IntPtr Descriptor;
            public int Inherit;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafePipeHandle CreateNamedPipe(string name, uint mode, uint flags, uint instances,
            uint outputBuffer, uint inputBuffer, uint timeout, ref SecurityAttributes attributes);

        internal static NamedPipeServerStream Create(bool first, bool localOnly)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var owner = WindowsIdentity.GetCurrent();
            var acl = new RawSecurityDescriptor("D:P(D;;GA;;;AN)(A;;GA;;;" + owner.User.Value + ")" +
                (localOnly ? "" : "(A;;GRGW;;;NU)"));
            var bytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(bytes, 0);
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var sa = new SecurityAttributes { Size = Marshal.SizeOf<SecurityAttributes>(), Descriptor = pin.AddrOfPinnedObject() };
                const uint duplexAsync = 0x40000003, firstInstance = 0x80000, rejectRemote = 8;
                var handle = CreateNamedPipe(@"\\.\pipe\" + Name, duplexAsync | (first ? firstInstance : 0),
                    localOnly ? rejectRemote : 0, 255, Chunk, Chunk, 0, ref sa);
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                try { return new NamedPipeServerStream(PipeDirection.InOut, true, false, handle); }
                catch { handle.Dispose(); throw; }
            }
            finally { pin.Free(); }
        }
    }
}
