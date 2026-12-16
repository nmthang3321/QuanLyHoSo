using System;

namespace QuanLyHoSo.Infrastructure.Network
{
    public sealed class LanVersionMismatchException : Exception
    {
        public LanVersionMismatchException(string message)
            : base(message)
        {
        }
    }

    public sealed class LanServerUnavailableException : Exception
    {
        public LanServerUnavailableException(string adminServerUrl, Exception innerException)
            : base(
                adminServerUrl?.StartsWith("smb://", StringComparison.OrdinalIgnoreCase) == true
                    ? $"Không kết nối được {adminServerUrl}. Kiểm tra chế độ SMB trên máy chủ, tài khoản Windows và quyền dùng Named Pipes trong mạng nội bộ."
                    : $"Không kết nối được máy server/admin tại {adminServerUrl}. Vui lòng kiểm tra máy server đã bật app QuanLyHoSo, cùng mạng LAN và firewall cho phép cổng 5055.",
                innerException)
        {
            AdminServerUrl = adminServerUrl;
        }

        public string AdminServerUrl { get; }
    }
}
