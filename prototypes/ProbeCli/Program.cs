using System.Diagnostics;
using System.Net;
using NetworkScanner.Core;
using NetworkScanner.Data;
using NetworkScanner.Platform.Windows;

// Runs the scan engine in the console, for tests on a real network.
//   ProbeCli find [prefix length]    discovery on the first network with a router
//   ProbeCli ports <address> [ports] port scan, for example: ports 127.0.0.1 Standard
//   ProbeCli wifi | gateway | trace <host> | dns <name> | whois <name>
if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("This tool runs on Windows only.");
    return 1;
}

var platform = new WindowsPlatform();
var network = platform.GetNetworks().FirstOrDefault(n => n.Gateway is not null);
if (network is null)
{
    Console.Error.WriteLine("No network with a gateway found.");
    return 1;
}

var watch = Stopwatch.StartNew();
var none = CancellationToken.None;
switch (args.FirstOrDefault())
{
    case "find":
        if (args.Length > 1)
        {
            network = network with { PrefixLength = int.Parse(args[1]) };
        }

        using (var store = new SqliteStore(":memory:"))
        {
            var engine = new ScanEngine(platform, store);
            engine.Open(network);
            await engine.DiscoverAsync();
            foreach (var d in await engine.GetDevicesAsync())
            {
                Console.WriteLine($"{d.Ip,-15} {d.Mac,-17} {d.Name} | {d.Vendor} | {d.Type} {d.Confidence}% {d.Os} | {string.Join("; ", d.Evidence)} | {string.Join(' ', d.Ipv6)}");
            }
        }

        break;
    case "ports" when args.Length > 1:
        var profile = PortProfile.Find(args.ElementAtOrDefault(2) ?? "Quick") ?? PortProfile.Quick;
        var result = await PortScanner.ScanAsync(IPAddress.Parse(args[1]), profile.Ports, platform.MaxConnections);
        foreach (var p in result.Open)
        {
            Console.WriteLine($"{p.Port,-6} {p.Service,-20} {p.Banner}{(p.Unencrypted ? " (login without encryption)" : string.Empty)}");
        }

        Console.WriteLine($"{result.Open.Count} open, {result.Closed} closed, {result.Filtered} no answer");
        break;
    case "wifi":
        foreach (var a in await platform.GetAccessPointsAsync(none))
        {
            Console.WriteLine($"{a.Bssid} {a.Signal,4} dBm channel {a.Channel,3} ({a.Band} GHz) {a.Ssid}{(a.Connected ? " *" : string.Empty)}");
        }

        break;
    case "gateway":
        foreach (var c in await SecurityChecks.CheckGatewayAsync(network, none))
        {
            Console.WriteLine($"[{(c.Ok switch { true => "OK", false => "FIX", _ => "?" })}] {c.Title}: {c.Detail}");
        }

        break;
    case "trace" when args.Length > 1:
        await Diagnostics.TraceAsync(await Diagnostics.ResolveAsync(args[1], none), Console.WriteLine, none);
        break;
    case "dns" when args.Length > 1:
        Print(await Diagnostics.LookupAsync(args[1], Diagnostics.SystemDnsServer(), none));
        break;
    case "whois" when args.Length > 1:
        Print(await Diagnostics.WhoisAsync(args[1], none));
        break;
    default:
        Console.WriteLine("find [prefix length] | ports <address> [profile or list] | wifi | gateway | trace <host> | dns <name> | whois <name>");
        return 1;
}

Console.WriteLine($"{watch.Elapsed.TotalSeconds:F1} s");
return 0;

static void Print(IReadOnlyList<LookupLine> lines)
{
    foreach (var line in lines)
    {
        Console.WriteLine($"{line.Label,-14} {line.Value}");
    }
}
