using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace STGPhantomVPN.Core
{
    /// <summary>
    /// Downloads the VPNGate server list over HTTPS only. There is deliberately no plain-HTTP
    /// fallback and redirects are not followed: on failure the caller keeps the disk cache or the
    /// bundled list instead (security audit 2026-10-30, VPN Connector item 1).
    /// </summary>
    public sealed class VpnGateClient
    {
        public const string ApiUrl = "https://www.vpngate.net/api/iphone/";
        public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(2);
        /// <summary>Cached servers not returned in the latest snapshot are kept for this long before expiring.</summary>
        public static readonly TimeSpan MergeTtl = TimeSpan.FromHours(12);
        public const int MaxMergedServers = 500;

        readonly string _cachePath;
        readonly string _bundledPath;
        string SeenPath => _cachePath + ".seen";

        public VpnGateClient(string cachePath, string bundledPath)
        {
            _cachePath = cachePath;
            _bundledPath = bundledPath;
        }

        public DateTime? CacheTimeUtc =>
            File.Exists(_cachePath) && new FileInfo(_cachePath).Length > 0 ? File.GetLastWriteTimeUtc(_cachePath) : (DateTime?)null;

        public bool IsCacheStale => CacheTimeUtc == null || DateTime.UtcNow - CacheTimeUtc.Value > StaleAfter;

        /// <summary>Disk cache when present, otherwise the list shipped with the app.</summary>
        public List<VpnServer> LoadInitial()
        {
            var cached = TryParseFile(_cachePath);
            return cached.Count > 0 ? cached : TryParseFile(_bundledPath);
        }

        public async Task<List<VpnServer>> FetchAsync(CancellationToken ct)
        {
            var uri = new Uri(ApiUrl);
            if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("VPNGate URL must be HTTPS");

            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) })
            using (var req = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "STGPhantomVPN/" + AppVersion.Current + " (Windows)");
                req.Headers.TryAddWithoutValidation("Accept", "text/plain,*/*");
                using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false))
                {
                    if ((int)resp.StatusCode >= 300)
                        throw new HttpRequestException("HTTP " + (int)resp.StatusCode);
                    var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    var body = Encoding.UTF8.GetString(bytes);
                    var fresh = VpnServer.ParseCsv(body);
                    if (fresh.Count == 0) throw new InvalidDataException("No servers returned from VPNGate");

                    var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    var existingBody = TryReadText(_cachePath);
                    var existingSeen = ReadSeenMap(SeenPath, (long)(CacheTimeUtc.HasValue ? new DateTimeOffset(CacheTimeUtc.Value).ToUnixTimeSeconds() : nowUnix));
                    var (merged, mergedCsv, updatedSeen) = MergeCsv(body, existingBody, existingSeen, nowUnix, (long)MergeTtl.TotalSeconds, MaxMergedServers);
                    WriteCache(mergedCsv, updatedSeen);
                    return merged;
                }
            }
        }

        public static (List<VpnServer> Merged, string MergedCsv, Dictionary<string, long> SeenUtc) MergeCsv(
            string freshBody, string existingBody, IDictionary<string, long> existingSeen,
            long nowUnix, long ttlSeconds, int maxServers)
        {
            var freshRows = ParseRawRows(freshBody);
            var existingRows = ParseRawRows(existingBody);

            var byKey = new Dictionary<string, (VpnServer Server, string Raw, long Seen)>(StringComparer.Ordinal);
            var order = new List<string>();

            // Fresh servers first, keeping highest-scoring row per key.
            foreach (var (s, raw) in freshRows)
            {
                if (byKey.TryGetValue(s.Key, out var prev))
                {
                    if (s.Score > prev.Server.Score) byKey[s.Key] = (s, raw, nowUnix);
                }
                else
                {
                    byKey[s.Key] = (s, raw, nowUnix);
                    order.Add(s.Key);
                }
            }

            // Merge older cached servers that have not expired yet.
            foreach (var (s, raw) in existingRows)
            {
                if (byKey.ContainsKey(s.Key)) continue;
                var seen = existingSeen != null && existingSeen.TryGetValue(s.Key, out var ts) ? ts : nowUnix;
                if (nowUnix - seen > ttlSeconds) continue;
                if (order.Count >= maxServers) break;
                byKey[s.Key] = (s, raw, seen);
                order.Add(s.Key);
            }

            var sb = new StringBuilder();
            sb.Append("*vpn_servers\n");
            sb.Append("#HostName,IP,Score,Ping,Speed,CountryLong,CountryShort,NumVpnSessions,Uptime,TotalUsers,TotalTraffic,LogType,Operator,Message,OpenVPN_ConfigData_Base64\n");
            var merged = new List<VpnServer>(order.Count);
            var updatedSeen = new Dictionary<string, long>(order.Count, StringComparer.Ordinal);
            foreach (var k in order)
            {
                var item = byKey[k];
                merged.Add(item.Server);
                updatedSeen[k] = item.Seen;
                sb.Append(item.Raw).Append('\n');
            }
            sb.Append("*end\n");
            return (merged, sb.ToString(), updatedSeen);
        }

        static List<(VpnServer Server, string Raw)> ParseRawRows(string body)
        {
            var rows = new List<(VpnServer, string)>();
            if (string.IsNullOrEmpty(body)) return rows;
            foreach (var rawLine in body.Split('\n'))
            {
                var clean = rawLine.TrimEnd('\r');
                var s = VpnServer.FromCsvLine(clean);
                if (s != null) rows.Add((s, clean));
            }
            return rows;
        }

        static Dictionary<string, long> ReadSeenMap(string path, long fallbackUnix)
        {
            var map = new Dictionary<string, long>(StringComparer.Ordinal);
            try
            {
                if (!File.Exists(path)) return map;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var sep = line.LastIndexOf('\t');
                    if (sep <= 0) continue;
                    var key = line.Substring(0, sep);
                    if (long.TryParse(line.Substring(sep + 1), out var ts)) map[key] = ts;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return map;
        }

        void WriteCache(string body, Dictionary<string, long> seen)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath));
                var tmp = _cachePath + ".tmp";
                File.WriteAllText(tmp, body, new UTF8Encoding(false));
                if (File.Exists(_cachePath)) File.Delete(_cachePath);
                File.Move(tmp, _cachePath);

                var seenTmp = SeenPath + ".tmp";
                var sb = new StringBuilder();
                foreach (var kv in seen) sb.Append(kv.Key).Append('\t').Append(kv.Value).Append('\n');
                File.WriteAllText(seenTmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(SeenPath)) File.Delete(SeenPath);
                File.Move(seenTmp, SeenPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static string TryReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static List<VpnServer> TryParseFile(string path)
        {
            try
            {
                return File.Exists(path) ? VpnServer.ParseCsv(File.ReadAllText(path, Encoding.UTF8)) : new List<VpnServer>();
            }
            catch (IOException) { return new List<VpnServer>(); }
            catch (UnauthorizedAccessException) { return new List<VpnServer>(); }
        }
    }

    public static class AppVersion
    {
        public const string Current = "1.3.2";
        public const string AppName = "STG Phantom VPN";
    }
}
