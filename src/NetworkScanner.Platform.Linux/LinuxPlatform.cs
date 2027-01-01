using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using NetworkScanner.Core;

namespace NetworkScanner.Platform.Linux;

/// <summary>Reads the kernel's ARP table. IPv6 neighbours and Wi-Fi scans are not supported yet.</summary>
public sealed class LinuxPlatform : IPlatform
{
    private const string ArpTable = "/proc/net/arp";

    public string Name => "Linux";

    public bool CanReadMac => true;

    public int MaxConnections => 200;

    public IReadOnlyList<LocalNetwork> GetNetworks() => Interfaces.GetIPv4Networks();

    public Task<bool> PrepareAsync() => Task.FromResult(true);

    public async Task<IReadOnlyList<Neighbour>> GetNeighboursAsync(LocalNetwork network, CancellationToken cancellationToken) =>
        Parse(await File.ReadAllLinesAsync(ArpTable, cancellationToken).ConfigureAwait(false), network.Interface);

    public async Task<string?> ResolveMacAsync(IPAddress address, CancellationToken cancellationToken)
    {
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(address)));
        if (own is not null)
        {
            return own.GetPhysicalAddress().GetAddressBytes() is { Length: 6 } mac ? MacAddress.Format(mac) : null;
        }

        // Any packet makes the kernel ask for the MAC address. An unanswered entry loses its "complete" flag.
        await Discovery.PingAsync(address, 1000, cancellationToken).ConfigureAwait(false);
        var table = Parse(await File.ReadAllLinesAsync(ArpTable, cancellationToken).ConfigureAwait(false), null);
        return table.FirstOrDefault(n => n.Address.Equals(address))?.Mac;
    }

    public Task<IReadOnlyList<AccessPoint>> GetAccessPointsAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException("The Linux agent cannot scan Wi-Fi networks yet.");

    // The database file is readable only by the service account, see the agent's start code.
    public byte[] Protect(byte[] secret) => secret;

    public byte[] Unprotect(byte[] data) => data;

    /// <summary>Columns: IP address, HW type, flags, HW address, mask, device. Flag 2 means complete.</summary>
    internal static IReadOnlyList<Neighbour> Parse(IEnumerable<string> lines, string? device)
    {
        var result = new List<Neighbour>();
        foreach (var line in lines.Skip(1))
        {
            var cells = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cells.Length >= 6
                && (device is null || cells[5] == device)
                && IPAddress.TryParse(cells[0], out var address)
                && int.TryParse(cells[2].Replace("0x", string.Empty), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var flags)
                && (flags & 2) != 0
                && MacAddress.Normalize(cells[3]) is { } mac && mac != "00:00:00:00:00:00")
            {
                result.Add(new Neighbour(address, mac));
            }
        }

        return result;
    }
}
