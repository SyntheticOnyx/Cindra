using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace Cindra.Network
{
    public enum ConnectFailure
    {
        None,
        NameNotFound,
        NoRoom,
        NoAnswer,
        NoRoute,
        BlockedHere,
        ClosedWithoutAnswer,
        Silent,
        NotARoom,
        Interrupted,
        Rejected,
        Unknown,
        NotVerified
    }

    public static class ConnectionDiagnosis
    {
        private const int PingTimeoutMs = 1500;

        public static bool IsValidAddress(string address)
        {
            if (address.Length == 0) return false;

            if (address.All(c => c == '.' || char.IsAsciiDigit(c)))
            {
                var parts = address.Split('.');
                return parts.Length == 4
                    && parts.All(p => byte.TryParse(p, out _))
                    && byte.Parse(parts[0]) is > 0 and < 224;
            }

            return IPAddress.TryParse(address, out var ip)
                ? ip.AddressFamily == AddressFamily.InterNetworkV6
                : Uri.CheckHostName(address) == UriHostNameType.Dns;
        }

        public static ConnectFailure FromSocket(SocketError error) => error switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain or SocketError.NoRecovery => ConnectFailure.NameNotFound,
            SocketError.ConnectionRefused => ConnectFailure.NoRoom,
            SocketError.TimedOut or SocketError.HostDown => ConnectFailure.NoAnswer,
            SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.NetworkDown or SocketError.AddressNotAvailable => ConnectFailure.NoRoute,
            SocketError.AccessDenied => ConnectFailure.BlockedHere,
            _ => ConnectFailure.Unknown
        };

        public static bool IsThisComputer(string address) =>
            IPAddress.TryParse(address, out var ip)
                ? IPAddress.IsLoopback(ip) || LocalUnicast().Any(a => a.Address.Equals(ip))
                : address.Equals("localhost", StringComparison.OrdinalIgnoreCase);

        public static string? DisconnectedVpn(string address)
        {
            if (!TryIPv4(address, out var target)) return null;

            string? vpn = VpnOf(target);
            return vpn != null && !LocalUnicast().Any(a => VpnOf(a.Address.GetAddressBytes()) == vpn) ? vpn : null;
        }

        public static bool IsOutsideLocalNetwork(string address)
        {
            if (!TryIPv4(address, out var target)) return false;

            bool local = target[0] == 10
                || (target[0] == 172 && target[1] is >= 16 and < 32)
                || (target[0] == 192 && target[1] == 168);
            return local && !LocalUnicast().Any(a => SameSubnet(a, target));
        }

        public static async Task<bool> AnswersPingAsync(string address)
        {
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(address, PingTimeoutMs);
                return reply.Status == IPStatus.Success;
            }
            catch (Exception ex)
            {
                Trace.TraceInformation($"[Diagnosis] Ping failed: {ex.Message}");
                return false;
            }
        }

        private static bool TryIPv4(string address, out byte[] bytes)
        {
            bool parsed = IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork;
            bytes = parsed ? ip!.GetAddressBytes() : Array.Empty<byte>();
            return parsed;
        }

        private static string? VpnOf(byte[] ip) => ip[0] switch
        {
            26 => "Radmin VPN",
            25 => "Hamachi",
            100 when ip[1] is >= 64 and < 128 => "Tailscale",
            _ => null
        };

        private static bool SameSubnet(UnicastIPAddressInformation own, byte[] target)
        {
            byte[] address = own.Address.GetAddressBytes(), mask = own.IPv4Mask.GetAddressBytes();
            return Enumerable.Range(0, 4).All(i => (address[i] & mask[i]) == (target[i] & mask[i]));
        }

        private static List<UnicastIPAddressInformation> LocalUnicast()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .ToList();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[Diagnosis] {ex.Message}");
                return new List<UnicastIPAddressInformation>();
            }
        }
    }
}
