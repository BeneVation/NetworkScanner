using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace NetworkScanner.Core;

/// <summary>An IPv4 subnet.</summary>
public readonly record struct Subnet
{
    /// <summary>Networks with a shorter prefix need the user's confirmation.</summary>
    public const int LargestWithoutWarning = 22;

    private readonly uint _network;

    public Subnet(IPAddress address, int prefixLength)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            throw new ArgumentException("IPv4 only.", nameof(address));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(prefixLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(prefixLength, 32);
        PrefixLength = prefixLength;
        _network = ToNumber(address) & Mask;
    }

    public int PrefixLength { get; }

    public bool IsLarge => PrefixLength < LargestWithoutWarning;

    /// <summary>Usable host addresses.</summary>
    public long HostCount => PrefixLength >= 31 ? 1L << (32 - PrefixLength) : (1L << (32 - PrefixLength)) - 2;

    private uint Mask => PrefixLength == 0 ? 0 : uint.MaxValue << (32 - PrefixLength);

    public IPAddress First => ToAddress(_network);

    /// <summary>Whether the whole subnet is reserved for private use, including 100.64.0.0/10, which some VPNs use.</summary>
    public bool IsPrivate
    {
        get
        {
            var self = this;
            return new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10" }.Any(text =>
                TryParse(text, out var range) && self.PrefixLength >= range.PrefixLength && range.Contains(self.First));
        }
    }

    /// <summary>Reads "10.0.20.0/24". Without a prefix length, /24 is used.</summary>
    public static bool TryParse(string? text, out Subnet subnet)
    {
        subnet = default;
        var parts = (text ?? string.Empty).Trim().Split('/');
        var prefix = 24;
        if (parts.Length > 2 || parts[0].Split('.').Length != 4 || !IPAddress.TryParse(parts[0], out var address)
            || address.AddressFamily != AddressFamily.InterNetwork
            || (parts.Length == 2 && !int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out prefix)) || prefix > 32)
        {
            return false;
        }

        subnet = new Subnet(address, prefix);
        return true;
    }

    public IEnumerable<IPAddress> Hosts()
    {
        var first = PrefixLength >= 31 ? _network : _network + 1;
        for (long i = 0; i < HostCount; i++)
        {
            yield return ToAddress((uint)(first + i));
        }
    }

    public bool Contains(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && (ToNumber(address) & Mask) == _network;

    /// <summary>Position of an address inside the subnet.</summary>
    public long IndexOf(IPAddress address) => ToNumber(address) - _network;

    public override string ToString() => $"{ToAddress(_network)}/{PrefixLength}";

    public static uint ToNumber(IPAddress address)
    {
        Span<byte> bytes = stackalloc byte[4];
        address.TryWriteBytes(bytes, out _);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static IPAddress ToAddress(uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return new IPAddress(bytes);
    }
}
