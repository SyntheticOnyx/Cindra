using Cindra.Network;
using System;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using static Cindra.Core.Localizer;

namespace Cindra
{
    public partial class MainWindow
    {
        private const string WrongPasswordReply = "Invalid room password.";

        private async Task<string> DescribeConnectFailureAsync(ConnectFailure failure, string address, string detail, bool hosting, bool sentPassword)
        {
            if (failure == ConnectFailure.Rejected)
                return detail == WrongPasswordReply && !sentPassword ? T("connect.needPassword") : TranslateNetworkText(detail);

            if (hosting) return T("connect.hostSelf");

            if (failure is ConnectFailure.NoAnswer or ConnectFailure.NoRoute)
            {
                if (ConnectionDiagnosis.DisconnectedVpn(address) is { } vpn) return T("connect.vpnOff", address, vpn);
                if (failure == ConnectFailure.NoAnswer && await ConnectionDiagnosis.AnswersPingAsync(address))
                    return T("connect.aliveNoAnswer", address);
                if (ConnectionDiagnosis.IsOutsideLocalNetwork(address)) return T("connect.otherNetwork", address);
            }

            return failure switch
            {
                ConnectFailure.NameNotFound => T("connect.nameNotFound", address),
                ConnectFailure.NoRoom => ConnectionDiagnosis.IsThisComputer(address) ? T("connect.noRoomHere") : T("connect.noRoom", address),
                ConnectFailure.NoAnswer => T("connect.noAnswer", address),
                ConnectFailure.NoRoute => T("connect.noRoute", address),
                ConnectFailure.BlockedHere => T("connect.blockedHere"),
                ConnectFailure.ClosedWithoutAnswer => T("connect.closed", address),
                ConnectFailure.Silent => T("connect.silent", address),
                ConnectFailure.NotARoom => T("connect.notCindra", address),
                ConnectFailure.Interrupted => T("connect.interrupted"),
                ConnectFailure.NotVerified => T("connect.notVerified", address),
                _ => T("connect.unknown", address, detail)
            };
        }

        private static string DescribeHostFailure(Exception ex) => (ex as SocketException)?.SocketErrorCode switch
        {
            SocketError.AddressAlreadyInUse => T("error.portInUse"),
            SocketError.AccessDenied => T("error.portDenied"),
            _ => T("error.server", ex.Message)
        };

        private static string DescribeFileError(Exception ex) => ex switch
        {
            UnauthorizedAccessException => T("file.denied"),
            FileNotFoundException or DirectoryNotFoundException => T("file.missing"),
            PathTooLongException => T("file.pathTooLong"),
            NotSupportedException or InvalidDataException => T("file.badFormat"),
            IOException io when (io.HResult & 0xFFFF) is 0x27 or 0x70 => T("file.diskFull"),
            IOException io when (io.HResult & 0xFFFF) is 0x20 or 0x21 => T("file.inUse"),
            _ => ex.Message
        };
    }
}
