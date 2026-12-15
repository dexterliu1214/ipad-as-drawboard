using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace iPadDrawboard.Host.Server;

public sealed record NetworkAddressOption(string IpAddress, string InterfaceName, int Priority)
{
    public override string ToString() => $"{IpAddress}  ({InterfaceName})";
}

public static class NetworkHelper
{
    private static readonly string[] VirtualKeywords =
    [
        "vethernet", "wsl", "hyper-v", "virtual", "vmware", "virtualbox",
        "docker", "loopback", "bluetooth", "teredo", "isatap", "npcap",
        "wintun", "wireguard", "tailscale", "zerotier", "clash", "mihomo",
        "sing-box", "tun", "tap", "radmin", "hamachi", "openvpn", "nordlynx", "proton"
    ];

    public static List<NetworkAddressOption> GetCandidateAddresses()
    {
        var results = new List<NetworkAddressOption>();

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties props;
                try
                {
                    props = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.Any.Equals(g.Address));

                string lowerName = $"{nic.Name} {nic.Description}".ToLowerInvariant();
                bool looksVirtual = VirtualKeywords.Any(k => lowerName.Contains(k, StringComparison.Ordinal));

                foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal)) // APIPA link-local
                        continue;

                    int priority = 0;
                    if (!looksVirtual) priority += 100;
                    if (hasGateway) priority += 50;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) priority += 20;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet) priority += 15;
                    if (ip.StartsWith("192.168.", StringComparison.Ordinal)) priority += 10;
                    else if (ip.StartsWith("10.", StringComparison.Ordinal)) priority += 8;

                    results.Add(new NetworkAddressOption(ip, nic.Name, priority));
                }
            }
        }
        catch
        {
            // Fallback handled below
        }

        if (results.Count == 0)
        {
            results.Add(new NetworkAddressOption("127.0.0.1", "Localhost (未偵測到區網)", 0));
        }

        return results
            .OrderByDescending(r => r.Priority)
            .ThenBy(r => r.IpAddress, StringComparer.Ordinal)
            .ToList();
    }
}
