using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Cindra.Network
{
    public static class LocalAddresses
    {
        public sealed record Entry(string Address, string Adapter);

        private static readonly string[] VpnNames = { "radmin", "hamachi", "zerotier", "tailscale", "wireguard" };
        private static readonly string[] VirtualNames = { "hyper-v", "virtualbox", "vmware", "vethernet", "wsl" };

        public static List<Entry> Get()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .SelectMany(n =>
                    {
                        var properties = n.GetIPProperties();
                        int rank = Rank($"{n.Name} {n.Description}",
                            properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork));

                        return properties.UnicastAddresses
                            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                            .Select(a => a.Address.ToString())
                            .Where(a => !a.StartsWith("169.254."))
                            .Select(a => (Rank: rank, Entry: new Entry(a, n.Name)));
                    })
                    .OrderBy(x => x.Rank)
                    .Select(x => x.Entry)
                    .ToList();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[LocalAddresses] {ex.Message}");
                return new List<Entry>();
            }
        }

        private static int Rank(string adapter, bool hasGateway)
        {
            if (VpnNames.Any(v => adapter.Contains(v, StringComparison.OrdinalIgnoreCase))) return 0;
            if (VirtualNames.Any(v => adapter.Contains(v, StringComparison.OrdinalIgnoreCase))) return 3;
            return hasGateway ? 1 : 2;
        }
    }
}
