using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace NetworkScanner.Core;

public sealed record DnsRecord(string Name, int Type, string Data);

/// <summary>Minimal DNS encoding for lookups and mDNS. Input comes from the network and is untrusted.</summary>
public static class DnsMessage
{
    private const int HeaderLength = 12;
    private const int MaxNameLength = 255;
    private const int MaxRecords = 100;
    public const int TypeA = 1;
    public const int TypeNs = 2;
    public const int TypeCname = 5;
    public const int TypePtr = 12;
    public const int TypeMx = 15;
    public const int TypeTxt = 16;
    public const int TypeAaaa = 28;
    public const int TypeSrv = 33;
    private const byte ClassIn = 1;

    public static byte[] BuildPtrQuery(string name) => BuildQuery(name, TypePtr);

    /// <param name="id">0 for mDNS. A normal DNS query needs a random id and asks for recursion.</param>
    public static byte[] BuildQuery(string name, int type, ushort id = 0)
    {
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, (byte)(id == 0 ? 0 : 1), 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var encoded = Encoding.UTF8.GetBytes(label);
            if (encoded.Length > 63)
            {
                throw new FormatException("A part of the name is too long.");
            }

            bytes.Add((byte)encoded.Length);
            bytes.AddRange(encoded);
        }

        bytes.AddRange([0, (byte)(type >> 8), (byte)type, 0, ClassIn]);
        return [.. bytes];
    }

    /// <summary>Returns the targets of all PTR records in a response, or nothing if it is malformed.</summary>
    public static IReadOnlyList<string> ReadPtrAnswers(ReadOnlySpan<byte> message) =>
        [.. Read(message).Where(r => r.Type == TypePtr).Select(r => r.Data)];

    /// <summary>Reads A, AAAA, PTR, SRV, TXT, NS, MX and CNAME records. Stops at the first malformed record.</summary>
    public static IReadOnlyList<DnsRecord> Read(ReadOnlySpan<byte> message)
    {
        var result = new List<DnsRecord>();
        if (message.Length < HeaderLength || (message[2] & 0x80) == 0)
        {
            return result;
        }

        int questions = BinaryPrimitives.ReadUInt16BigEndian(message[4..]);
        var records = BinaryPrimitives.ReadUInt16BigEndian(message[6..])
            + BinaryPrimitives.ReadUInt16BigEndian(message[8..])
            + BinaryPrimitives.ReadUInt16BigEndian(message[10..]);
        var offset = HeaderLength;

        for (var i = 0; i < Math.Min(questions, MaxRecords); i++)
        {
            if (!TryReadName(message, ref offset, out _))
            {
                return result;
            }

            offset += 4;
        }

        for (var i = 0; i < Math.Min(records, MaxRecords); i++)
        {
            if (!TryReadName(message, ref offset, out var owner) || offset + 10 > message.Length)
            {
                break;
            }

            int type = BinaryPrimitives.ReadUInt16BigEndian(message[offset..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(message[(offset + 8)..]);
            offset += 10;
            if (offset + length > message.Length)
            {
                break;
            }

            if (ReadData(message, type, offset, length) is { } data)
            {
                result.Add(new DnsRecord(owner, type, data));
            }

            offset += length;
        }

        return result;
    }

    private static string? ReadData(ReadOnlySpan<byte> message, int type, int offset, int length)
    {
        switch (type)
        {
            case TypeA when length == 4:
            case TypeAaaa when length == 16:
                return new IPAddress(message.Slice(offset, length)).ToString();
            case TypePtr or TypeCname or TypeNs:
                return TryReadName(message, ref offset, out var name) ? name : null;
            case TypeMx when length > 2:
                offset += 2;
                return TryReadName(message, ref offset, out var mail) ? mail : null;
            case TypeSrv when length > 6:
                offset += 6;
                return TryReadName(message, ref offset, out var host) ? host : null;
            case TypeTxt:
                var parts = new List<string>();
                for (var end = offset + length; offset < end;)
                {
                    int size = message[offset++];
                    if (offset + size > end)
                    {
                        break;
                    }

                    parts.Add(Printable(message.Slice(offset, size)));
                    offset += size;
                }

                return string.Join('\n', parts);
            default:
                return null;
        }
    }

    private static string Printable(ReadOnlySpan<byte> bytes) =>
        string.Concat(Encoding.UTF8.GetString(bytes).Select(c => char.IsControl(c) ? '?' : c));

    private static bool TryReadName(ReadOnlySpan<byte> message, ref int offset, out string name)
    {
        var builder = new StringBuilder();
        var position = offset;
        var jumped = false;
        name = string.Empty;

        // The step limit stops compression pointer loops.
        for (var steps = 0; steps < 64; steps++)
        {
            if (position < 0 || position >= message.Length)
            {
                return false;
            }

            int length = message[position];
            if (length == 0)
            {
                if (!jumped)
                {
                    offset = position + 1;
                }

                name = builder.ToString();
                return true;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= message.Length)
                {
                    return false;
                }

                if (!jumped)
                {
                    offset = position + 2;
                    jumped = true;
                }

                position = ((length & 0x3F) << 8) | message[position + 1];
                continue;
            }

            if ((length & 0xC0) != 0 || position + 1 + length > message.Length || builder.Length + length > MaxNameLength)
            {
                return false;
            }

            if (builder.Length > 0)
            {
                builder.Append('.');
            }

            builder.Append(Printable(message.Slice(position + 1, length)));
            position += 1 + length;
        }

        return false;
    }
}
