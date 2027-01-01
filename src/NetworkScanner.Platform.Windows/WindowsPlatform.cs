using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using NetworkScanner.Core;

namespace NetworkScanner.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed partial class WindowsPlatform : IPlatform
{
    private readonly DataProtectionScope _scope;

    /// <param name="shared">
    /// True when several accounts use the same data, like the agent's service account and the administrator who
    /// pairs an app. Every account of this computer can then decrypt the secrets, so the folder must be locked.
    /// </param>
    public WindowsPlatform(bool shared = false) => _scope = shared ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;

    private const int RowSize = 88;

    public string Name => "Windows";

    public bool CanReadMac => true;

    public int MaxConnections => 200;

    public IReadOnlyList<LocalNetwork> GetNetworks() => Interfaces.GetIPv4Networks();

    public Task<bool> PrepareAsync() => Task.FromResult(true);

    public Task<IReadOnlyList<Neighbour>> GetNeighboursAsync(LocalNetwork network, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<Neighbour>>(() => ReadTable(InterfaceIndex(network.Address)), cancellationToken);

    public async Task<string?> ResolveMacAsync(IPAddress address, CancellationToken cancellationToken)
    {
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(address)));
        if (own is not null)
        {
            return own.GetPhysicalAddress().GetAddressBytes() is { Length: 6 } mac ? MacAddress.Format(mac) : null;
        }

        // Blocks for a few seconds when nobody answers.
        return await Task.Run(() => Resolve(address), cancellationToken).ConfigureAwait(false);
    }

    /// <remarks>Runs in the background, because Windows may first show a location prompt and wait for the answer.</remarks>
    public Task<IReadOnlyList<AccessPoint>> GetAccessPointsAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Wlan.ScanAsync(cancellationToken), cancellationToken);

    public byte[] Protect(byte[] secret) => ProtectedData.Protect(secret, null, _scope);

    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, null, _scope);

    private static uint InterfaceIndex(IPAddress address) => (uint)(NetworkInterface.GetAllNetworkInterfaces()
        .Select(n => n.GetIPProperties())
        .FirstOrDefault(p => p.UnicastAddresses.Any(u => u.Address.Equals(address)))?.GetIPv4Properties()?.Index ?? 0);

    private static string? Resolve(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork
            || GetBestInterface(BitConverter.ToUInt32(address.GetAddressBytes()), out var index) != 0)
        {
            return null;
        }

        // This call removes an old table entry and asks the host again.
        var row = new byte[RowSize];
        BinaryPrimitives.WriteUInt16LittleEndian(row, (ushort)AddressFamily.InterNetwork);
        address.GetAddressBytes().CopyTo(row, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(row.AsSpan(28), index);
        return ResolveIpNetEntry2(row, 0) == 0 ? ReadMac(row) : null;
    }

    private static List<Neighbour> ReadTable(uint interfaceIndex)
    {
        var result = new List<Neighbour>();
        if (GetIpNetTable2(0, out var table) != 0)
        {
            return result;
        }

        try
        {
            var count = Marshal.ReadInt32(table);
            var row = new byte[RowSize];
            for (var i = 0; i < count; i++)
            {
                Marshal.Copy(table + 8 + (i * RowSize), row, 0, RowSize);
                var state = BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(76));
                var isIpv6 = BinaryPrimitives.ReadUInt16LittleEndian(row) == (ushort)AddressFamily.InterNetworkV6;

                // States 0 and 1 mean "no answer", 6 is a fixed entry such as a multicast address.
                if (BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(28)) == interfaceIndex && state is >= 2 and <= 5 && ReadMac(row) is { } mac)
                {
                    result.Add(new Neighbour(new IPAddress(isIpv6 ? row.AsSpan(8, 16) : row.AsSpan(4, 4)), mac));
                }
            }
        }
        finally
        {
            FreeMibTable(table);
        }

        return result;
    }

    private static string? ReadMac(byte[] row) =>
        BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(72)) == 6 && row.AsSpan(40, 6).ContainsAnyExcept((byte)0)
            ? MacAddress.Format(row.AsSpan(40, 6))
            : null;

    [LibraryImport("iphlpapi.dll")]
    private static partial int GetIpNetTable2(ushort family, out nint table);

    [LibraryImport("iphlpapi.dll")]
    private static partial void FreeMibTable(nint table);

    [LibraryImport("iphlpapi.dll")]
    private static partial int ResolveIpNetEntry2([In, Out] byte[] row, nint sourceAddress);

    [LibraryImport("iphlpapi.dll")]
    private static partial int GetBestInterface(uint address, out uint index);
}
