using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace STGPhantomVPN.Core
{
    /// <summary>Parses and resolves IPv4/CIDR/hostname bypass entries for OpenVPN route-based split tunneling.</summary>
    public static class SplitTunnel
    {
        public static List<string> ParseEntries(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
            return raw.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(s => s.Trim())
                      .Where(s => s.Length > 0)
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .ToList();
        }

        public static bool TryParseCidr(string entry, out string ip, out string mask)
        {
            ip = null;
            mask = null;
            if (string.IsNullOrWhiteSpace(entry)) return false;
            var t = entry.Trim();
            var slash = t.IndexOf('/');
            var addrPart = slash >= 0 ? t.Substring(0, slash).Trim() : t;
            var prefix = 32;
            if (slash >= 0)
            {
                if (!int.TryParse(t.Substring(slash + 1).Trim(), out prefix) || prefix < 1 || prefix > 32)
                    return false;
            }
            if (!TunnelPlan.IsIPv4(addrPart)) return false;

            var bytes = IPAddress.Parse(addrPart).GetAddressBytes();
            uint raw = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
            uint m = prefix == 0 ? 0u : 0xFFFFFFFFu << (32 - prefix);
            uint net = raw & m;

            ip = new IPAddress(new[] { (byte)(net >> 24), (byte)(net >> 16), (byte)(net >> 8), (byte)net }).ToString();
            mask = new IPAddress(new[] { (byte)(m >> 24), (byte)(m >> 16), (byte)(m >> 8), (byte)m }).ToString();
            return true;
        }

        public static List<(string Ip, string Mask)> ResolveBypassRoutes(string raw, Func<string, IPAddress[]> dnsLookup = null)
        {
            var routes = new List<(string Ip, string Mask)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            dnsLookup ??= host => Dns.GetHostAddresses(host);

            foreach (var entry in ParseEntries(raw))
            {
                if (TryParseCidr(entry, out var ip, out var mask))
                {
                    if (seen.Add(ip + "/" + mask)) routes.Add((ip, mask));
                    continue;
                }
                try
                {
                    foreach (var addr in dnsLookup(entry) ?? Array.Empty<IPAddress>())
                    {
                        if (addr.AddressFamily != AddressFamily.InterNetwork) continue;
                        var s = addr.ToString();
                        if (seen.Add(s + "/255.255.255.255")) routes.Add((s, "255.255.255.255"));
                    }
                }
                catch { }
            }
            return routes;
        }

        public static IReadOnlyList<string> OpenVpnOptions(IEnumerable<(string Ip, string Mask)> routes)
        {
            if (routes == null) return Array.Empty<string>();
            var o = new List<string>();
            foreach (var (ip, mask) in routes)
            {
                if (TunnelPlan.IsIPv4(ip) && TunnelPlan.IsIPv4(mask))
                    o.Add("--route " + ip + " " + mask + " net_gateway");
            }
            return o;
        }
    }
}
