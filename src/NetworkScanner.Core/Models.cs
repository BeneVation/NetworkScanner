using System.Net;
using System.Text.Json.Serialization;

namespace NetworkScanner.Core;

public enum PortState
{
    Open,
    Closed,
    Filtered,
}

public sealed record PortResult(int Port, string Service, string Banner, bool Unencrypted);

/// <summary>A device as it is stored and shown. Every text that came from the network is already cleaned.</summary>
public sealed class Device
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string NetworkId { get; set; } = string.Empty;

    public string Ip { get; set; } = string.Empty;

    public List<string> Ipv6 { get; set; } = [];

    public string? Mac { get; set; }

    public string? Vendor { get; set; }

    /// <summary>Best name found on the network.</summary>
    public string? FoundName { get; set; }

    public string? CustomName { get; set; }

    public string? Location { get; set; }

    public string? Owner { get; set; }

    public string? Notes { get; set; }

    public string? FoundType { get; set; }

    /// <summary>The user's choice. It always wins over the detected type.</summary>
    public string? CustomType { get; set; }

    public string? Os { get; set; }

    public int Confidence { get; set; }

    public List<string> Evidence { get; set; } = [];

    public List<string> Services { get; set; } = [];

    public string? Description { get; set; }

    public string? UpnpId { get; set; }

    public string? HostName { get; set; }

    public bool IsGateway { get; set; }

    public bool IsSelf { get; set; }

    public bool Online { get; set; }

    /// <summary>Not approved by the user yet.</summary>
    public bool IsNew { get; set; }

    public bool Critical { get; set; }

    public bool NoScan { get; set; }

    public int Missed { get; set; }

    public DateTimeOffset FirstSeen { get; set; }

    public DateTimeOffset LastSeen { get; set; }

    public List<PortResult> Ports { get; set; } = [];

    public string? PortProfile { get; set; }

    public DateTimeOffset? PortsScannedAt { get; set; }

    public int PortsClosed { get; set; }

    public int PortsFiltered { get; set; }

    /// <summary>Another device that this one may be, for example a phone with a new random MAC.</summary>
    public string? MaybeSameAs { get; set; }

    [JsonIgnore]
    public bool RandomMac => MacAddress.IsRandom(Mac);

    [JsonIgnore]
    public string Name => FirstText(CustomName, FoundName, HostName)
        ?? (Type == "Unknown" ? "Unknown device" : $"Unknown {(Type is "TV" ? Type : Type.ToLowerInvariant())}");

    [JsonIgnore]
    public string Type => FirstText(CustomType, FoundType) ?? "Unknown";

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}

public static class EventKinds
{
    public const string Joined = "joined";
    public const string Left = "left";
    public const string Changed = "changed";
    public const string Action = "action";
    public const string Warning = "warning";
}

public sealed record NetEvent(
    long Id, DateTimeOffset Time, string Kind, string Title, string Detail, string? DeviceId, bool Important);

public sealed record Measurement(DateTimeOffset Time, double Download, double Upload, double Ping, double Jitter);

/// <summary>The IPv4 network a scan runs against.</summary>
public sealed record LocalNetwork(string Interface, IPAddress Address, IPAddress? Gateway, int PrefixLength = 24)
{
    public Subnet Subnet => new(Address, PrefixLength);

    /// <summary>
    /// True for a network behind a router or VPN. This device has no address in it, so MAC addresses and multicast do
    /// not reach it. <see cref="Address"/> is then only the start of the subnet.
    /// </summary>
    public bool Remote { get; init; }

    public static LocalNetwork Behind(string name, Subnet subnet) => new(name, subnet.First, null, subnet.PrefixLength) { Remote = true };
}

public sealed record Neighbour(IPAddress Address, string Mac);

/// <summary>One access point seen by the Wi-Fi adapter. Signal is in dBm.</summary>
public sealed record AccessPoint(string Ssid, string Bssid, int Signal, int FrequencyMhz, bool Connected)
{
    public int Channel => FrequencyMhz switch
    {
        2484 => 14,
        >= 2412 and < 2484 => (FrequencyMhz - 2407) / 5,
        >= 5955 => (FrequencyMhz - 5950) / 5,
        >= 5000 => (FrequencyMhz - 5000) / 5,
        _ => 0,
    };

    public string Band => FrequencyMhz switch { < 3000 => "2.4", < 5925 => "5", _ => "6" };
}

/// <summary>What the current platform can do, with a reason when it cannot.</summary>
public interface IPlatform
{
    string Name { get; }

    /// <summary>False where Android hides other devices' MAC addresses.</summary>
    bool CanReadMac { get; }

    int MaxConnections { get; }

    IReadOnlyList<LocalNetwork> GetNetworks();

    /// <summary>Asks for permission and takes locks. Returns false if the user refused.</summary>
    Task<bool> PrepareAsync();

    /// <summary>Entries of the neighbour table that currently answer.</summary>
    Task<IReadOnlyList<Neighbour>> GetNeighboursAsync(LocalNetwork network, CancellationToken cancellationToken);

    /// <summary>Asks one host for its MAC address, or returns null.</summary>
    Task<string?> ResolveMacAsync(IPAddress address, CancellationToken cancellationToken);

    /// <summary>Lists access points. Throws <see cref="NotSupportedException"/> with a readable reason.</summary>
    Task<IReadOnlyList<AccessPoint>> GetAccessPointsAsync(CancellationToken cancellationToken);

    byte[] Protect(byte[] secret);

    byte[] Unprotect(byte[] data);
}

public interface IStore : IDisposable
{
    IReadOnlyList<Device> LoadDevices(string networkId);

    void Save(Device device);

    void Delete(string deviceId);

    NetEvent AddEvent(string networkId, string kind, string title, string detail, string? deviceId, bool important);

    IReadOnlyList<NetEvent> LoadEvents(string networkId, int limit = 500);

    void DeleteEvents(string networkId, DateTimeOffset olderThan, bool presenceOnly);

    void AddMeasurement(Measurement measurement);

    IReadOnlyList<Measurement> LoadMeasurements(int limit = 12);

    string? GetSetting(string key);

    void SetSetting(string key, string? value);
}
