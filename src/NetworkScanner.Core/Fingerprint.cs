using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetworkScanner.Core;

public sealed record Identification(string? Type, string? Os, int Confidence, IReadOnlyList<string> Evidence);

/// <summary>Combines clues into a device type. The rules are in data/fingerprints.json.</summary>
public static class Fingerprint
{
    /// <summary>A type with less evidence than this is not shown.</summary>
    private const double Threshold = 0.3;

    private static readonly Lazy<List<CompiledRule>> Rules = new(Load);

    public static Identification Identify(Device device, HostObservation host)
    {
        var text = string.Join('\n', new[]
        {
            host.HostName?.Split('.')[0], host.MdnsName, host.UpnpName, host.UpnpModel, host.NetBiosName, host.SnmpDescription,
        }.Where(t => t is not null));
        var services = string.Join('\n', host.Services);
        var ports = host.OpenPorts.Concat(device.Ports.Select(p => p.Port)).ToHashSet();
        var hits = Rules.Value.Where(r => r.Matches(device, host, text, services, ports)).ToList();
        var best = hits.GroupBy(r => r.Rule.Type)
            .Select(g => (Rules: g.OrderByDescending(r => r.Rule.Weight).ToList(), Score: Combine(g)))
            .OrderByDescending(g => g.Score)
            .FirstOrDefault();
        if (best.Rules is null || best.Score < Threshold)
        {
            return new Identification(null, null, 0, []);
        }

        var os = best.Rules.Select(r => r.Rule.Os).FirstOrDefault(o => o is not null);
        return new Identification(
            best.Rules[0].Rule.Type, os, (int)Math.Round(best.Score * 100), [.. best.Rules.Select(r => r.Rule.Why).Distinct()]);
    }

    private static double Combine(IEnumerable<CompiledRule> rules) =>
        Math.Min(0.99, 1 - rules.Aggregate(1.0, (rest, r) => rest * (1 - r.Rule.Weight)));

    private static List<CompiledRule> Load()
    {
        using var stream = typeof(Fingerprint).Assembly.GetManifestResourceStream("fingerprints.json")!;
        return [.. JsonSerializer.Deserialize(stream, CoreJson.Default.ListFingerprintRule)!.Select(r => new CompiledRule(r))];
    }

    private sealed class CompiledRule(FingerprintRule rule)
    {
        private readonly Regex? _vendor = Compile(rule.Vendor);
        private readonly Regex? _text = Compile(rule.Text);
        private readonly Regex? _mdns = Compile(rule.Mdns);

        public FingerprintRule Rule => rule;

        public bool Matches(Device device, HostObservation host, string text, string services, HashSet<int> ports) =>
            (_vendor is null || _vendor.IsMatch(device.Vendor ?? string.Empty))
            && (_text is null || _text.IsMatch(text))
            && (_mdns is null || _mdns.IsMatch(services))
            && (rule.Upnp is null || (host.UpnpType?.Contains(rule.Upnp, StringComparison.OrdinalIgnoreCase) ?? false))
            && (rule.Ports is null || rule.Ports.Any(ports.Contains))
            && (!rule.Gateway || device.IsGateway)
            && (!rule.Onvif || host.Onvif)
            && (!rule.Netbios || host.NetBiosName is not null)
            && (!rule.Random || device.RandomMac);

        private static Regex? Compile(string? pattern) => pattern is null
            ? null
            : new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}

public sealed record FingerprintRule(
    string Type, double Weight, string Why, string? Os = null, string? Vendor = null, string? Text = null, string? Mdns = null,
    string? Upnp = null, int[]? Ports = null, bool Gateway = false, bool Onvif = false, bool Netbios = false, bool Random = false);
