using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Globalization;
using System.Runtime.InteropServices;

namespace STGPhantomVPN.Core
{
    /// <summary>Resolves OpenVPN's assigned tunnel address to its Windows interface LUID for WFP filtering.</summary>
    public static class TunnelInterfaceLocator
    {
        public static ulong FindLuid(string localAddress)
            => FindLuid(localAddress, 0);

        public static ulong FindLuid(string localAddress, uint interfaceIndex)
        {
            if (IPAddress.TryParse(localAddress ?? "", out var target) && target.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    try
                    {
                        if (!nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(target))) continue;
                        var index = nic.GetIPProperties().GetIPv4Properties()?.Index ?? 0;
                        if (index > 0 && ConvertInterfaceIndexToLuid((uint)index, out var luid) == 0 && luid != 0) return luid;
                    }
                    catch (NetworkInformationException) { }
                    catch (InvalidOperationException) { }
                }
            }

            // TAP/bridged OpenVPN sessions report an empty local_ip in their CONNECTED event.
            // OpenVPN logs the actual adapter's Windows interface index when it opens the device.
            if (interfaceIndex > 0 && ConvertInterfaceIndexToLuid(interfaceIndex, out var tunnelLuid) == 0 && tunnelLuid != 0)
                return tunnelLuid;
            return 0;
        }

        public static bool TryParseOpenVpnInterfaceIndex(string logLine, out uint interfaceIndex)
        {
            interfaceIndex = 0;
            const string marker = "Successful ARP Flush on interface [";
            if (string.IsNullOrEmpty(logLine)) return false;
            var start = logLine.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (start < 0) return false;
            start += marker.Length;
            var end = logLine.IndexOf(']', start);
            return end > start && uint.TryParse(logLine.Substring(start, end - start), NumberStyles.None,
                CultureInfo.InvariantCulture, out interfaceIndex) && interfaceIndex > 0;
        }

        [DllImport("iphlpapi.dll", ExactSpelling = true)]
        static extern uint ConvertInterfaceIndexToLuid(uint interfaceIndex, out ulong interfaceLuid);
    }
}
