using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace CrossBeam.Core.Network;

/// <summary>Resolves active private LAN IPv4 addresses and canonical .local mDNS hostnames.</summary>
public static class LanAddressResolver
{
    public static IPAddress GetPreferredLanIPv4()
    {
        var candidates = new List<(IPAddress Address, int Score)>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
                continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            var props = nic.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.IsLoopback(g.Address) &&
                !g.Address.Equals(IPAddress.Any));

            foreach (var unicast in props.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                    continue;

                var ip = unicast.Address;
                if (!IsPrivateLanOrLoopback(ip) || IPAddress.IsLoopback(ip))
                    continue;

                byte[] b = ip.GetAddressBytes();
                if (b[0] == 169 && b[1] == 254)
                    continue; // Skip APIPA link-local

                int score = hasGateway ? 100 : 10;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
                    score += 50;
                if (nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    nic.Description.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
                    nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                    nic.Description.Contains("VMware", StringComparison.OrdinalIgnoreCase))
                    score -= 40;

                candidates.Add((ip, score));
            }
        }

        return candidates.OrderByDescending(c => c.Score).Select(c => c.Address).FirstOrDefault() ?? IPAddress.Loopback;
    }

    public static bool IsPrivateLanOrLoopback(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }
            else
            {
                if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
                    return true;
                byte first = address.GetAddressBytes()[0];
                return (first & 0xFE) == 0xFC; // fc00::/7 ULA
            }
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;

        byte[] b = address.GetAddressBytes();
        if (b[0] == 10) return true;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;
        if (b[0] == 192 && b[1] == 168) return true;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true; // CGNAT / Tailscale
        return false;
    }

    public static string GetMachineSlug()
    {
        var raw = Environment.MachineName.ToLowerInvariant();
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '-')
                sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? "crossbeam-pc" : slug;
    }

    public static string BuildMdnsUrl(int port, string? pairCode = null)
    {
        var baseUrl = $"http://{GetMachineSlug()}.local:{port}/";
        return string.IsNullOrWhiteSpace(pairCode) ? baseUrl : $"{baseUrl}?pair={Uri.EscapeDataString(pairCode)}&v=1";
    }

    public static string BuildRawIpUrl(int port, string? pairCode = null)
    {
        var ip = GetPreferredLanIPv4();
        var baseUrl = $"http://{ip}:{port}/";
        return string.IsNullOrWhiteSpace(pairCode) ? baseUrl : $"{baseUrl}?pair={Uri.EscapeDataString(pairCode)}&v=1";
    }
}
