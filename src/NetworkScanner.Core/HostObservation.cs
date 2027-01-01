using System.Net;

namespace NetworkScanner.Core;

/// <summary>Everything one scan learned about one address.</summary>
public sealed class HostObservation(IPAddress address)
{
    public IPAddress Address { get; } = address;

    /// <summary>True when the host answered this scan. Hosts known only from a table stay false.</summary>
    public bool Alive { get; set; }

    public string? Mac { get; set; }

    public HashSet<string> Ipv6 { get; } = [];

    public string? HostName { get; set; }

    public string? MdnsName { get; set; }

    public string? NetBiosName { get; set; }

    public string? UpnpId { get; set; }

    public string? UpnpType { get; set; }

    public string? UpnpName { get; set; }

    /// <summary>Manufacturer and model from UPnP.</summary>
    public string? UpnpModel { get; set; }

    public string? SnmpDescription { get; set; }

    public bool Onvif { get; set; }

    public SortedSet<string> Services { get; } = new(StringComparer.Ordinal);

    public HashSet<int> OpenPorts { get; } = [];

    public string? BestName => UpnpName ?? MdnsName ?? NetBiosName ?? ShortHostName;

    private string? ShortHostName => HostName is null || IPAddress.TryParse(HostName, out _) ? null : HostName.Split('.')[0];
}
