using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using STGPhantomVPN.Core;

namespace STGPhantomVPN.Services
{
    /// <summary>Downloads, SHA-256 verifies, and applies an installer or portable update.</summary>
    public static class UpdateService
    {
        public static async Task<string> DownloadAndVerifyAsync(UpdateCheckResult release, bool isInstaller, IProgress<double> progress, CancellationToken ct)
        {
            if (release == null) return null;
            var assetUrl = isInstaller ? release.InstallerUrl : release.PortableUrl;
            var shaUrl = isInstaller ? release.InstallerShaUrl : release.PortableShaUrl;
            if (!UpdateChecker.IsTrustedReleaseUrl(assetUrl) || !UpdateChecker.IsTrustedReleaseUrl(shaUrl))
                return null;

            var fileName = Path.GetFileName(new Uri(assetUrl).AbsolutePath);
            var target = Path.Combine(AppPaths.DownloadDir, fileName);

            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "STGPhantomVPN/" + AppVersion.Current);

                var shaText = await http.GetStringAsync(shaUrl).ConfigureAwait(false);
                var expectedSha = UpdateChecker.ParseSha256(shaText, fileName);
                if (string.IsNullOrEmpty(expectedSha))
                {
                    Log.Error("Invalid SHA-256 file for update " + fileName);
                    return null;
                }

                if (File.Exists(target) && string.Equals(PinnedDownloads.Sha256OfFile(target), expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    progress?.Report(1.0);
                    return target;
                }

                using (var resp = await http.GetAsync(assetUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode || resp.RequestMessage.RequestUri.Scheme != Uri.UriSchemeHttps)
                        return null;

                    var total = resp.Content.Headers.ContentLength ?? 0;
                    using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = File.Create(target))
                    {
                        var buf = new byte[81920];
                        long done = 0;
                        int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n, ct).ConfigureAwait(false);
                            done += n;
                            if (total > 0) progress?.Report((double)done / total);
                        }
                    }
                }

                var actualSha = PinnedDownloads.Sha256OfFile(target);
                if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Update SHA-256 mismatch for " + fileName + " (expected " + expectedSha + ", got " + actualSha + ")");
                    SecureDir.DeleteQuietly(target);
                    return null;
                }
                return target;
            }
        }

        public static void LaunchInstaller(string setupExePath)
        {
            Process.Start(new ProcessStartInfo(setupExePath, "/SILENT /SP- /CLOSEAPPLICATIONS")
            {
                UseShellExecute = true,
            });
        }

        public static void LaunchPortableUpdater(string zipPath, string appDir)
        {
            var stage = Path.Combine(AppPaths.DownloadDir, "update-" + Guid.NewGuid().ToString("N"));
            ZipFile.ExtractToDirectory(zipPath, stage);

            var exePath = Directory.GetFiles(stage, "STGPhantomVPN.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exePath == null) throw new InvalidDataException("STGPhantomVPN.exe not found in update archive");
            var sourceDir = Path.GetDirectoryName(exePath);

            var scriptPath = Path.Combine(AppPaths.DownloadDir, "apply-update.ps1");
            var pid = Process.GetCurrentProcess().Id;
            var ps = new StringBuilder();
            ps.AppendLine("param([int]$PidToWait, [string]$Source, [string]$Dest, [string]$Stage)");
            ps.AppendLine("Wait-Process -Id $PidToWait -Timeout 30 -ErrorAction SilentlyContinue");
            ps.AppendLine("Start-Sleep -Milliseconds 300");
            ps.AppendLine("Copy-Item -Path (Join-Path $Source '*') -Destination $Dest -Recurse -Force");
            ps.AppendLine("Start-Process -FilePath (Join-Path $Dest 'STGPhantomVPN.exe')");
            ps.AppendLine("Remove-Item -Path $Stage -Recurse -Force -ErrorAction SilentlyContinue");
            File.WriteAllText(scriptPath, ps.ToString(), new UTF8Encoding(false));

            var args = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File " +
                       CommandLine.Quote(scriptPath) + " " + pid + " " +
                       CommandLine.Quote(sourceDir) + " " + CommandLine.Quote(appDir) + " " + CommandLine.Quote(stage);
            Process.Start(new ProcessStartInfo("powershell.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
    }
}
