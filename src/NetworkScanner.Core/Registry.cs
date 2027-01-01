using System.IO.Compression;
using System.Text;

namespace NetworkScanner.Core;

public static class MacAddress
{
    /// <summary>Returns AA:BB:CC:DD:EE:FF, or null if the text is not a MAC address.</summary>
    public static string? Normalize(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var hex = new string(text.Where(c => c is not (':' or '-' or '.' or ' ')).ToArray());
        return hex.Length == 12 && hex.All(char.IsAsciiHexDigit) ? Format(Convert.FromHexString(hex)) : null;
    }

    public static string Format(ReadOnlySpan<byte> mac)
    {
        var builder = new StringBuilder(17);
        foreach (var b in mac)
        {
            builder.Append(builder.Length > 0 ? ":" : string.Empty).Append(b.ToString("X2"));
        }

        return builder.ToString();
    }

    /// <summary>True when the "locally administered" bit is set, as phones do for random addresses.</summary>
    public static bool IsRandom(string? mac) => mac is { Length: 17 } && (Convert.ToByte(mac[..2], 16) & 2) != 0;
}

/// <summary>Vendor names from the IEEE list and service names from the IANA list.</summary>
public static class Registry
{
    /// <summary>Host names and device texts longer than this are cut.</summary>
    private const int MaxText = 120;

    private static readonly Lazy<Dictionary<int, string>> Ports =
        new(() => ReadEmbedded("ports.txt.gz").ToDictionary(r => int.Parse(r.Key), r => r.Value));

    private static Dictionary<string, string>? _vendors;

    // Names people know better than the registered ones.
    private static readonly Dictionary<int, string> Common = new()
    {
        [22] = "SSH",
        [23] = "Telnet",
        [25] = "SMTP",
        [53] = "DNS",
        [80] = "HTTP",
        [110] = "POP3",
        [135] = "Windows RPC",
        [139] = "NetBIOS",
        [143] = "IMAP",
        [443] = "HTTPS",
        [445] = "SMB file sharing",
        [515] = "Print queue",
        [554] = "RTSP video",
        [631] = "IPP printing",
        [993] = "IMAPS",
        [995] = "POP3S",
        [1400] = "Sonos control",
        [1883] = "MQTT",
        [3306] = "MySQL",
        [3389] = "Remote desktop",
        [5000] = "HTTP or AirPlay",
        [5001] = "HTTPS",
        [5432] = "PostgreSQL",
        [5900] = "VNC",
        [6379] = "Redis",
        [7000] = "AirPlay",
        [8008] = "Google Cast",
        [8009] = "Google Cast",
        [8080] = "HTTP",
        [8443] = "HTTPS",
        [8123] = "Home Assistant",
        [9100] = "Raw printing",
        [27017] = "MongoDB",
        [32400] = "Plex",
        [62078] = "iPhone sync",
    };

    public static string ServiceName(int port) =>
        Common.TryGetValue(port, out var name) || Ports.Value.TryGetValue(port, out name) ? name : "Unknown";

    public static string? Vendor(string? mac)
    {
        if (mac is null || MacAddress.IsRandom(mac))
        {
            return null;
        }

        _vendors ??= ReadEmbedded("oui.txt.gz");
        return _vendors.GetValueOrDefault(mac.Replace(":", string.Empty)[..6]);
    }

    /// <summary>Replaces the vendor list with a downloaded IEEE CSV file. Returns the number of entries.</summary>
    public static int LoadVendorCsv(TextReader csv)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (csv.ReadLine() is { } line)
        {
            var parts = line.Split(',', 3);
            if (parts.Length < 3 || parts[1].Length != 6 || !parts[1].All(char.IsAsciiHexDigit))
            {
                continue;
            }

            var name = parts[2].StartsWith('"')
                ? parts[2][1..].Split('"', 2)[0]
                : parts[2].Split(',', 2)[0];
            result[parts[1].ToUpperInvariant()] = Clean(name) ?? string.Empty;
        }

        if (result.Count < 10_000)
        {
            throw new InvalidDataException("This is not a complete vendor list.");
        }

        _vendors = result;
        return result.Count;
    }

    /// <summary>Makes text from the network safe to show and store: no control characters, limited length.</summary>
    public static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (builder.Length >= MaxText)
            {
                break;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format)
            {
                builder.Append(' ');
            }
            else if (rune.Value != 0xFFFD)
            {
                builder.Append(rune.ToString());
            }
        }

        var result = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return result.Length == 0 ? null : result;
    }

    private static Dictionary<string, string> ReadEmbedded(string name)
    {
        using var stream = typeof(Registry).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(new GZipStream(stream, CompressionMode.Decompress));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            var tab = line.IndexOf('\t');
            result[line[..tab]] = line[(tab + 1)..];
        }

        return result;
    }
}
