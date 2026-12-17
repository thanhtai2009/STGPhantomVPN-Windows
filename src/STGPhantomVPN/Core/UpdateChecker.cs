using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace STGPhantomVPN.Core
{
    public sealed class UpdateCheckResult
    {
        public string LatestVersion { get; set; }
        public string ReleaseUrl { get; set; }
        public bool IsUpdateAvailable { get; set; }
        public string InstallerUrl { get; set; }
        public string InstallerShaUrl { get; set; }
        public string PortableUrl { get; set; }
        public string PortableShaUrl { get; set; }
    }

    /// <summary>Checks GitHub Releases over HTTPS for a newer version of STG Phantom VPN.</summary>
    public static class UpdateChecker
    {
        public const string ApiUrl = "https://api.github.com/repos/thanhtai2009/STGPhantomVPN-Windows/releases/latest";
        public const string ReleasesUrlPrefix = "https://github.com/thanhtai2009/STGPhantomVPN-Windows/";

        static readonly Regex TagRegex = new Regex("\"tag_name\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);
        static readonly Regex HtmlUrlRegex = new Regex("\"html_url\"\\s*:\\s*\"(https://github\\.com/thanhtai2009/STGPhantomVPN-Windows/releases/[^\"]+)\"", RegexOptions.Compiled);
        static readonly Regex AssetUrlRegex = new Regex("\"browser_download_url\"\\s*:\\s*\"(https://github\\.com/thanhtai2009/STGPhantomVPN-Windows/releases/download/[^\"]+)\"", RegexOptions.Compiled);
        static readonly Regex ShaLineRegex = new Regex(@"^([0-9a-fA-F]{64})\s+\*?(.+)$", RegexOptions.Compiled);

        public static bool IsTrustedReleaseUrl(string url) =>
            !string.IsNullOrEmpty(url) && url.StartsWith(ReleasesUrlPrefix, StringComparison.OrdinalIgnoreCase);

        public static bool IsInstalledCopy(string appDir) =>
            !string.IsNullOrEmpty(appDir) && File.Exists(Path.Combine(appDir, "unins000.exe"));

        public static string ParseSha256(string content, string expectedFileName)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var m = ShaLineRegex.Match(line);
                if (!m.Success) continue;
                var name = m.Groups[2].Value.Trim();
                if (string.IsNullOrEmpty(expectedFileName) ||
                    string.Equals(Path.GetFileName(name), expectedFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return m.Groups[1].Value.ToLowerInvariant();
                }
            }
            return null;
        }

        public static UpdateCheckResult ParseLatestRelease(string json, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var tagMatch = TagRegex.Match(json);
            if (!tagMatch.Success) return null;

            var rawTag = tagMatch.Groups[1].Value.Trim();
            var latestText = rawTag.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? rawTag.Substring(1) : rawTag;
            if (!Version.TryParse(latestText, out var latest)) return null;
            if (!Version.TryParse((currentVersion ?? "").Trim(), out var current)) return null;

            var urlMatch = HtmlUrlRegex.Match(json);
            var url = urlMatch.Success ? urlMatch.Groups[1].Value : ReleasesUrlPrefix + "releases";
            if (!IsTrustedReleaseUrl(url)) url = ReleasesUrlPrefix + "releases";

            var res = new UpdateCheckResult
            {
                LatestVersion = latestText,
                ReleaseUrl = url,
                IsUpdateAvailable = latest > current,
            };

            foreach (Match m in AssetUrlRegex.Matches(json))
            {
                var u = m.Groups[1].Value;
                if (u.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) res.InstallerUrl = u;
                else if (u.EndsWith(".exe.sha256", StringComparison.OrdinalIgnoreCase)) res.InstallerShaUrl = u;
                else if (u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !u.Contains("with-openvpn")) res.PortableUrl = u;
                else if (u.EndsWith(".zip.sha256", StringComparison.OrdinalIgnoreCase) && !u.Contains("with-openvpn")) res.PortableShaUrl = u;
            }
            return res;
        }

        public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken ct)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            using (var req = new HttpRequestMessage(HttpMethod.Get, ApiUrl))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", "STGPhantomVPN/" + AppVersion.Current);
                req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
                using (var resp = await http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) return null;
                    var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ParseLatestRelease(body, AppVersion.Current);
                }
            }
        }
    }
}
