using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace STGPhantomVPN.Services
{
    /// <summary>Manages the per-user Windows startup entry (HKCU\...\Run) without requiring elevation.</summary>
    public static class StartupService
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "STGPhantomVPN";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                    return !string.IsNullOrEmpty(key?.GetValue(ValueName) as string);
            }
            catch { return false; }
        }

        public static void SetEnabled(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        var exe = Process.GetCurrentProcess().MainModule.FileName;
                        key.SetValue(ValueName, CommandLine.Quote(exe) + " --minimized");
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch (Exception ex) { Log.Warn("Updating startup registry entry failed: " + ex.Message); }
        }
    }
}
