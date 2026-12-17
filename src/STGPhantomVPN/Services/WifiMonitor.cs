using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;

namespace STGPhantomVPN.Services
{
    /// <summary>Watches network changes and detects the current Wi-Fi SSID for Trusted Networks auto-protect.</summary>
    public sealed class WifiMonitor : IDisposable
    {
        Action<string> _onSsidChanged;
        string _lastSsid;
        bool _started;

        public void Start(Action<string> onSsidChanged)
        {
            if (_started) return;
            _started = true;
            _onSsidChanged = onSsidChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            _ = CheckAsync();
        }

        void OnNetworkChanged(object sender, EventArgs e) => _ = CheckAsync();

        async Task CheckAsync()
        {
            await Task.Delay(800).ConfigureAwait(false);
            var ssid = GetCurrentSsid();
            if (string.Equals(ssid, _lastSsid, StringComparison.Ordinal)) return;
            _lastSsid = ssid;
            if (!string.IsNullOrEmpty(ssid)) _onSsidChanged?.Invoke(ssid);
        }

        public static string GetCurrentSsid()
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", "wlan show interfaces")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return null;
                    var output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(2000);
                    foreach (var raw in output.Split('\n'))
                    {
                        var line = raw.Trim();
                        if (!line.StartsWith("SSID", StringComparison.OrdinalIgnoreCase) ||
                            line.StartsWith("BSSID", StringComparison.OrdinalIgnoreCase)) continue;
                        var colon = line.IndexOf(':');
                        if (colon < 0) continue;
                        var ssid = line.Substring(colon + 1).Trim();
                        if (!string.IsNullOrEmpty(ssid)) return ssid;
                    }
                }
            }
            catch { }
            return null;
        }

        public static bool IsTrusted(string ssid, string trustedList)
        {
            if (string.IsNullOrWhiteSpace(ssid) || string.IsNullOrWhiteSpace(trustedList)) return false;
            var entries = trustedList.Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                     .Select(s => s.Trim());
            return entries.Any(e => string.Equals(e, ssid, StringComparison.OrdinalIgnoreCase));
        }

        public void Dispose()
        {
            if (_started) NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            _started = false;
        }
    }
}
