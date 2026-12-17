using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace STGPhantomVPN.Services
{
    public enum ThemeMode { System, Light, Dark }

    [DataContract]
    public sealed class AppSettings
    {
        [DataMember] public ThemeMode Theme { get; set; } = ThemeMode.System;
        [DataMember] public string Language { get; set; } = "vi";
        [DataMember] public bool AllowLocalLan { get; set; } = true;
        [DataMember] public bool BlockOutsideDns { get; set; }
        [DataMember] public string SelectedHost { get; set; }
        [DataMember] public string SelectedIp { get; set; }
        /// <summary>The user chose "Not now" in the TAP-Windows6 dialog; it is then shown again only on connect.</summary>
        [DataMember] public bool TapPromptDeclined { get; set; }
        /// <summary>
        /// Close quits instead of hiding to the tray. Stored inverted so that settings files written before
        /// 1.0.6, which lack the member and deserialize it as false, get the default "hide to tray".
        /// </summary>
        [DataMember] public bool CloseQuitsApp { get; set; }
        /// <summary>The one-time "still running in the tray" notification was shown.</summary>
        [DataMember] public bool TrayHintShown { get; set; }
        /// <summary>DNS while connected: empty for the server's, a <see cref="Core.PublicDns"/> provider id, or "custom".</summary>
        [DataMember] public string DnsProvider { get; set; }
        [DataMember] public string CustomDns1 { get; set; }
        [DataMember] public string CustomDns2 { get; set; }
        /// <summary>
        /// The IPv6 leak block is off. Stored inverted so that settings files written before 1.0.9, which lack the
        /// member, get the default "block IPv6 while connected".
        /// </summary>
        [DataMember] public bool Ipv6BlockOff { get; set; }
        /// <summary>When enabled, block system outbound traffic outside the VPN while this app is running.</summary>
        [DataMember] public bool KillSwitchEnabled { get; set; }
        /// <summary>Automatically reconnect when an active tunnel drops unexpectedly.</summary>
        [DataMember] public bool AutoReconnect { get; set; }
        /// <summary>Automatically connect when the app starts.</summary>
        [DataMember] public bool AutoConnectOnStart { get; set; }
        /// <summary>Automatically connect when joining an untrusted Wi-Fi network.</summary>
        [DataMember] public bool AutoProtectUntrustedWifi { get; set; }
        /// <summary>Comma or newline separated list of trusted Wi-Fi SSIDs.</summary>
        [DataMember] public string TrustedWifiSsids { get; set; }
        /// <summary>Enable route-based split tunneling bypass for specified IPs/CIDRs/domains.</summary>
        [DataMember] public bool SplitTunnelEnabled { get; set; }
        /// <summary>IPs, CIDRs, or hostnames that bypass the VPN tunnel.</summary>
        [DataMember] public string SplitTunnelBypassList { get; set; }
        /// <summary>Keys (HostName|Ip) of servers pinned as favorites.</summary>
        [DataMember] public List<string> FavoriteServers { get; set; } = new List<string>();
    }

    public static class SettingsStore
    {
        static readonly object SaveGate = new object();

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(AppPaths.SettingsFile))
                {
                    using (var fs = File.OpenRead(AppPaths.SettingsFile))
                    {
                        var s = (AppSettings)new DataContractJsonSerializer(typeof(AppSettings)).ReadObject(fs);
                        if (s != null)
                        {
                            if (string.IsNullOrEmpty(s.Language)) s.Language = "vi";
                            if (s.FavoriteServers == null) s.FavoriteServers = new List<string>();
                            return s;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Reading settings failed; using defaults", ex);
            }
            return new AppSettings();
        }

        public static void Save(AppSettings s)
        {
            lock (SaveGate)
            {
                var tmp = AppPaths.SettingsFile + ".tmp";
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        new DataContractJsonSerializer(typeof(AppSettings)).WriteObject(fs, s);
                        fs.Flush(true);
                    }

                    if (File.Exists(AppPaths.SettingsFile)) File.Replace(tmp, AppPaths.SettingsFile, null);
                    else File.Move(tmp, AppPaths.SettingsFile);
                }
                catch (Exception ex)
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); }
                    catch (Exception cleanupEx) { Log.Warn("Cleaning up the temporary settings file failed: " + cleanupEx.Message); }
                    Log.Error("Saving settings failed; the previous settings file was preserved when possible", ex);
                }
            }
        }
    }
}
