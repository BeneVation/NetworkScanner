using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace NetworkScanner.Core;

/// <param name="Confirmed">The host has answered within the last seconds. Otherwise the entry may be old.</param>
public sealed record NeighbourEntry(IPAddress Address, string Mac, bool Confirmed);

/// <summary>Reads the neighbour table (ARP and IPv6) from the Linux kernel, which Android uses too.</summary>
public static partial class NetlinkNeighbours
{
    private const int HeaderSize = 16;
    private const int NeighbourSize = 12;
    private const ushort TypeError = 2;
    private const ushort TypeDone = 3;
    private const ushort TypeNeighbour = 28;
    private const ushort TypeGetNeighbours = 30;

    /// <summary>Returns null when the system does not allow it.</summary>
    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    public static IReadOnlyList<NeighbourEntry>? Read()
    {
        const int netlink = 16, raw = 3, closeOnExec = 0x80000, socketLevel = 1, receiveTimeout = 20;
        var socket = Socket(netlink, raw | closeOnExec, 0);
        if (socket < 0)
        {
            return null;
        }

        try
        {
            // Never wait for ever. The value is a timeval: seconds, microseconds.
            nint[] timeout = [2, 0];
            _ = SetOption(socket, socketLevel, receiveTimeout, timeout, (uint)(timeout.Length * nint.Size));

            // No bind: the kernel does it by itself, and Android forbids doing it by hand.
            var request = BuildRequest();
            if (Send(socket, request, (nuint)request.Length, 0) != request.Length)
            {
                return null;
            }

            var result = new List<NeighbourEntry>();
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var length = (int)Receive(socket, buffer, (nuint)buffer.Length, 0);
                if (length <= 0 || Parse(buffer.AsSpan(0, length), result) is not { } done)
                {
                    return null;
                }

                if (done)
                {
                    return result;
                }
            }
        }
        finally
        {
            _ = Close(socket);
        }
    }

    internal static byte[] BuildRequest()
    {
        const ushort requestAndDump = 0x301;
        var request = new byte[HeaderSize + NeighbourSize];
        BinaryPrimitives.WriteInt32LittleEndian(request, request.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(4), TypeGetNeighbours);
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(6), requestAndDump);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(8), 1);
        return request;
    }

    /// <summary>Adds the neighbours of one answer. Returns true at the end of the table and null for an error.</summary>
    internal static bool? Parse(ReadOnlySpan<byte> data, List<NeighbourEntry> result)
    {
        while (data.Length >= HeaderSize)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(data);
            if (length < HeaderSize || length > data.Length)
            {
                return null;
            }

            switch (BinaryPrimitives.ReadUInt16LittleEndian(data[4..]))
            {
                case TypeDone:
                    return true;
                case TypeError:
                    return null;
                case TypeNeighbour when length >= HeaderSize + NeighbourSize && ParseEntry(data[HeaderSize..length]) is { } entry:
                    result.Add(entry);
                    break;
            }

            data = data[Math.Min(Align(length), data.Length)..];
        }

        return false;
    }

    private static NeighbourEntry? ParseEntry(ReadOnlySpan<byte> message)
    {
        const ushort incomplete = 0x01, reachable = 0x02, failed = 0x20, noArp = 0x40, attributeAddress = 1, attributeMac = 2;
        var state = BinaryPrimitives.ReadUInt16LittleEndian(message[8..]);
        if ((state & (incomplete | failed | noArp)) != 0)
        {
            return null;
        }

        IPAddress? address = null;
        string? mac = null;
        var attributes = message[NeighbourSize..];
        while (attributes.Length >= 4)
        {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(attributes);
            if (length < 4 || length > attributes.Length)
            {
                break;
            }

            var value = attributes[4..length];
            switch (BinaryPrimitives.ReadUInt16LittleEndian(attributes[2..]))
            {
                case attributeAddress when value.Length is 4 or 16:
                    address = new IPAddress(value);
                    break;
                case attributeMac when value.Length == 6 && value.IndexOfAnyExcept((byte)0) >= 0:
                    mac = MacAddress.Format(value.ToArray());
                    break;
            }

            attributes = attributes[Math.Min(Align(length), attributes.Length)..];
        }

        return address is null || mac is null ? null : new NeighbourEntry(address, mac, (state & reachable) != 0);
    }

    private static int Align(int length) => (length + 3) & ~3;

    [LibraryImport("libc", EntryPoint = "socket")]
    private static partial int Socket(int family, int type, int protocol);

    [LibraryImport("libc", EntryPoint = "setsockopt")]
    private static partial int SetOption(int socket, int level, int name, nint[] value, uint length);

    [LibraryImport("libc", EntryPoint = "send")]
    private static partial nint Send(int socket, byte[] data, nuint length, int flags);

    [LibraryImport("libc", EntryPoint = "recv")]
    private static partial nint Receive(int socket, [Out] byte[] data, nuint length, int flags);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int socket);
}
