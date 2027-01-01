using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using NetworkScanner.Core;

namespace NetworkScanner.Platform.Windows;

/// <summary>Reads access points through the native Wi-Fi API.</summary>
[SupportedOSPlatform("windows")]
internal static partial class Wlan
{
    private const int AccessDenied = 5;
    private const int InterfaceSize = 532;
    private const int EntrySize = 360;

    public static async Task<IReadOnlyList<AccessPoint>> ScanAsync(CancellationToken cancellationToken)
    {
        Check(WlanOpenHandle(2, 0, out _, out var handle));
        try
        {
            Check(WlanEnumInterfaces(handle, 0, out var list));
            var adapters = new List<Guid>();
            for (var i = 0; i < Marshal.ReadInt32(list); i++)
            {
                adapters.Add(Marshal.PtrToStructure<Guid>(list + 8 + (i * InterfaceSize)));
            }

            WlanFreeMemory(list);
            if (adapters.Count == 0)
            {
                throw new NotSupportedException("This computer has no Wi-Fi adapter.");
            }

            foreach (var adapter in adapters)
            {
                Check(WlanScan(handle, adapter, 0, 0, 0));
            }

            await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken).ConfigureAwait(false);
            return [.. adapters.SelectMany(a => Read(handle, a)).DistinctBy(a => a.Bssid).OrderByDescending(a => a.Signal)];
        }
        finally
        {
            _ = WlanCloseHandle(handle, 0);
        }
    }

    private static List<AccessPoint> Read(nint handle, Guid adapter)
    {
        var connected = string.Empty;
        if (WlanQueryInterface(handle, adapter, 7, 0, out _, out var connection, 0) == 0)
        {
            connected = ReadMac(connection + 560);
            WlanFreeMemory(connection);
        }

        Check(WlanGetNetworkBssList(handle, adapter, 0, 3, 0, 0, out var list));
        var result = new List<AccessPoint>();
        for (var i = 0; i < Marshal.ReadInt32(list + 4); i++)
        {
            var entry = list + 8 + (i * EntrySize);
            var name = new byte[Math.Clamp(Marshal.ReadInt32(entry), 0, 32)];
            Marshal.Copy(entry + 4, name, 0, name.Length);
            var bssid = ReadMac(entry + 40);
            result.Add(new AccessPoint(
                Registry.Clean(Encoding.UTF8.GetString(name)) ?? string.Empty, bssid, Marshal.ReadInt32(entry + 56),
                Marshal.ReadInt32(entry + 92) / 1000, bssid == connected));
        }

        WlanFreeMemory(list);
        return result;
    }

    private static string ReadMac(nint pointer)
    {
        var mac = new byte[6];
        Marshal.Copy(pointer, mac, 0, 6);
        return MacAddress.Format(mac);
    }

    private static void Check(int error)
    {
        if (error == AccessDenied)
        {
            throw new NotSupportedException(
                "Windows does not allow this yet. Open Settings, Privacy and security, Location, and allow location for desktop apps.");
        }

        if (error != 0)
        {
            throw new NotSupportedException($"Windows could not read the Wi-Fi networks (error {error}).");
        }
    }

    [LibraryImport("wlanapi.dll")]
    private static partial int WlanOpenHandle(uint version, nint reserved, out uint negotiated, out nint handle);

    [LibraryImport("wlanapi.dll")]
    private static partial int WlanCloseHandle(nint handle, nint reserved);

    [LibraryImport("wlanapi.dll")]
    private static partial int WlanEnumInterfaces(nint handle, nint reserved, out nint list);

    [LibraryImport("wlanapi.dll")]
    private static partial int WlanScan(nint handle, in Guid adapter, nint ssid, nint data, nint reserved);

    [LibraryImport("wlanapi.dll")]
    private static partial int WlanQueryInterface(
        nint handle, in Guid adapter, int code, nint reserved, out int size, out nint data, nint type);

    [LibraryImport("wlanapi.dll")]
    private static partial int WlanGetNetworkBssList(
        nint handle, in Guid adapter, nint ssid, int type, int secured, nint reserved, out nint list);

    [LibraryImport("wlanapi.dll")]
    private static partial void WlanFreeMemory(nint memory);
}
