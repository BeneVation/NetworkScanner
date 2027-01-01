using System.Net;
using Avalonia.Threading;
using NetworkScanner.Core;

namespace NetworkScanner.ViewModels;

public sealed class ToolsPage : Page
{
    public ToolsPage(MainViewModel app)
        : base(app, "Tools")
    {
        IsRoot = true;
        Subtitle = "Check connections from this device";
    }

    protected override IEnumerable<Block> Build()
    {
        var last = App.Store.LoadMeasurements(1).LastOrDefault();
        yield return Item("pulse", "Ping monitor", "Response time and packet loss", () => new PingPage(App));
        yield return Item("route", "Traceroute", "Every hop on the way", () => new TracePage(App));
        yield return Item("globe", "DNS and WHOIS", "Names, addresses and owners", () => new DnsPage(App));
        yield return Item("wifi", "Wi-Fi channels", "Signal and crowded channels", () => new WifiPage(App));
        yield return Item("power", "Wake a device", "Turn on a sleeping computer", () => new WakePage(App));
        yield return Item("speed", "Speed test", last is null ? "Download, upload and ping" : $"Last result {last.Download:F0} Mbit/s", () => new SpeedPage(App));
    }

    private RowBlock Item<T>(string icon, string title, string detail, Func<T> open)
        where T : Page => new(icon, title, detail, Do(() => App.Show(open()))) { Current = App.IsWide && App.Detail is T };
}

public sealed class PingPage(MainViewModel app, string? address = null, string? name = null) : Page(app, "Ping monitor")
{
    private const int Shown = 40;
    private readonly FieldBlock _target = new("Target", address ?? app.OwnNetwork?.Gateway?.ToString() ?? string.Empty, "Name or address");
    private readonly FiguresBlock _figures = new() { Unit = "ms", Caption = "Not started" };
    private readonly BarsBlock _bars = new("ms") { Caption = "One bar for each ping." };
    private readonly List<double?> _samples = [];
    private CancellationTokenSource? _stop;

    public override void Opened()
    {
        if (address is not null)
        {
            Subtitle = name;
            DoAsync(RunAsync).Execute(null);
        }
    }

    public override void Closed() => _stop?.Cancel();

    protected override IEnumerable<Block> Build() => [_target, _figures, _bars];

    protected override IEnumerable<ButtonBlock> BuildDock() =>
        [_stop is null ? new ButtonBlock("Start", DoAsync(RunAsync), ButtonKind.Primary, "play") : Plain("Stop", () => _stop?.Cancel(), "x")];

    private async Task RunAsync()
    {
        using var stop = _stop = new CancellationTokenSource();
        Refresh();
        try
        {
            _samples.Clear();
            var target = await Diagnostics.ResolveAsync(_target.Value, stop.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                _samples.Add(await Discovery.PingAsync(target, 2000, stop.Token));
                var statistics = PingStatistics.From(_samples);
                _figures.Value = _samples[^1] is { } last ? $"{last:F0}" : "–";
                _figures.Caption = _samples[^1] is null ? "No answer" : $"{statistics.Sent} pings to {target}";
                _figures.Figures =
                [
                    new("average ms", $"{statistics.Average:F1}"), new("jitter ms", $"{statistics.Jitter:F1}"), new("packet loss", $"{statistics.LossPercent:F0}%"),
                ];
                _bars.Values = [.. _samples.TakeLast(Shown)];
            }
            while (await timer.WaitForNextTickAsync(stop.Token));
        }
        finally
        {
            _stop = null;
            Refresh();
        }
    }
}

public sealed class TracePage(MainViewModel app) : Page(app, "Traceroute")
{
    private readonly FieldBlock _target = new("Destination", "one.one.one.one", "Name or address");
    private readonly List<Hop> _hops = [];
    private CancellationTokenSource? _stop;

    public override void Closed() => _stop?.Cancel();

    protected override IEnumerable<Block> Build()
    {
        yield return _target;
        if (_hops.Count == 0)
        {
            yield return new ParagraphBlock(_stop is null ? "Shows every router between this device and the destination." : "Waiting for the first hop.");
        }

        foreach (var hop in _hops)
        {
            yield return new RowBlock("route", hop.Address is null ? "No answer" : hop.Name ?? hop.Address,
                hop.Address is null ? $"Hop {hop.Number}. Some routers do not reply. That is common." : $"Hop {hop.Number}, {hop.Address}", key: hop.Number.ToString())
            {
                End = hop.Milliseconds is { } ms ? $"{ms:F0} ms" : null,
            };
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock() =>
        [_stop is null ? new ButtonBlock("Trace", DoAsync(RunAsync), ButtonKind.Primary, "play") : Plain("Stop", () => _stop?.Cancel(), "x")];

    private async Task RunAsync()
    {
        using var stop = _stop = new CancellationTokenSource();
        _hops.Clear();
        Refresh();
        try
        {
            var target = await Diagnostics.ResolveAsync(_target.Value, stop.Token);
            await Task.Run(() => Diagnostics.TraceAsync(target, hop => Dispatcher.UIThread.Post(() =>
            {
                _hops.Add(hop);
                Refresh();
            }), stop.Token));
        }
        finally
        {
            _stop = null;
            Refresh();
        }
    }
}

public sealed class DnsPage(MainViewModel app) : Page(app, "DNS and WHOIS")
{
    private readonly FieldBlock _name = new("Domain", "example.com", "example.com");
    private readonly FieldBlock _address = new("IP address", app.OwnNetwork?.Gateway?.ToString() ?? string.Empty, "192.168.1.1");
    private string _mode = "Lookup";
    private IReadOnlyList<LookupLine>? _result;

    protected override IEnumerable<Block> Build()
    {
        yield return new SegmentsBlock(false, [.. new[] { "Lookup", "Reverse", "WHOIS" }.Select(m => new Segment(m, _mode == m, Do(() =>
        {
            _mode = m;
            _result = null;
            Refresh();
        })))]);
        yield return _mode == "Reverse" ? _address : _name;
        if (_mode == "WHOIS")
        {
            yield return new ParagraphBlock("Asks the public service rdap.org. Domains and IP addresses work.", true);
        }

        if (_result is not null)
        {
            yield return _result.Count > 0 ? new FactsBlock(_result) : new ParagraphBlock("No records found.");
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock() => [new("Look up", DoAsync(async () =>
    {
        _result = await Task.Run(() => _mode switch
        {
            "Reverse" => Diagnostics.ReverseAsync(_address.Value, CancellationToken.None),
            "WHOIS" => Diagnostics.WhoisAsync(_name.Value, CancellationToken.None),
            _ => Diagnostics.LookupAsync(_name.Value, Diagnostics.SystemDnsServer(), CancellationToken.None),
        });
        Refresh();
    }), ButtonKind.Primary, "search")];
}

public sealed class WifiPage(MainViewModel app) : Page(app, "Wi-Fi channels")
{
    private string _band = "2.4";
    private string? _problem;
    private IReadOnlyList<AccessPoint>? _points;
    private WifiBlock? _chart;

    public override void Opened() => DoAsync(ScanAsync).Execute(null);

    protected override IEnumerable<Block> Build()
    {
        if (_problem is not null)
        {
            yield return new NoteBlock("lock", _problem, true);
            yield break;
        }

        if (_points is null)
        {
            yield return new ParagraphBlock("Looking for Wi-Fi networks. This takes a few seconds.");
            yield break;
        }

        yield return new SegmentsBlock(false, [.. new[] { "2.4", "5", "6" }.Select(b => new Segment($"{b} GHz", _band == b, Do(() =>
        {
            _band = b;
            _chart = null;
            Refresh();
        })))]);
        var shown = _points.Where(p => p.Band == _band).OrderByDescending(p => p.Signal).ToList();
        if (shown.Count == 0)
        {
            yield return new ParagraphBlock($"No network found in the {_band} GHz band.");
            yield break;
        }

        if (WifiAdvice.For(shown, _band) is { } advice)
        {
            yield return new NoteBlock("info", advice);
        }

        yield return _chart ??= new WifiBlock(shown);
        foreach (var p in shown)
        {
            yield return new RowBlock("wifi", (p.Ssid.Length == 0 ? "Hidden network" : p.Ssid) + (p.Connected ? ", connected" : string.Empty),
                $"Channel {p.Channel}, {p.Bssid}", key: p.Bssid)
            { End = $"{p.Signal} dBm" };
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock() => [new("Scan again", DoAsync(ScanAsync), ButtonKind.Primary, "wifi")];

    private async Task ScanAsync()
    {
        try
        {
            _problem = null;
            _points = await App.Platform.GetAccessPointsAsync(CancellationToken.None);
            if (_chart is null && _points.FirstOrDefault(p => p.Connected) is { } own)
            {
                _band = own.Band;
            }

            _chart = null;
        }
        catch (NotSupportedException e)
        {
            _problem = e.Message;
        }

        Refresh();
    }
}

public sealed class WakePage(MainViewModel app) : Page(app, "Wake a device")
{
    private readonly FieldBlock _mac = new("MAC address", string.Empty, "00:11:32:A8:19:C4");

    public static async Task WakeAsync(MainViewModel app, string? mac, string name)
    {
        if (mac is null)
        {
            throw new InvalidOperationException("The MAC address of this device is not known. Enter it in Tools, Wake a device.");
        }

        await Diagnostics.WakeAsync(mac, app.OwnNetwork ?? throw new InvalidOperationException("No network."), CancellationToken.None);
        app.ShowToast($"Wake signal sent to {name}.");
    }

    protected override IEnumerable<Block> Build()
    {
        yield return new ParagraphBlock("Works for computers with Wake-on-LAN turned on. Phones and most consoles do not react.");
        foreach (var d in App.Devices.Where(d => !d.Online && d.Mac is not null && !d.RandomMac).OrderBy(DeviceText.Order))
        {
            yield return new RowBlock(DeviceText.Icon(d.Type), d.Name, d.Mac, DoAsync(() => WakeAsync(App, d.Mac, d.Name)), d.Id) { End = "Wake" };
        }

        if (!App.Backend.CanReadMac)
        {
            yield return NeedsAgent("Android hides MAC addresses. Enter one by hand, or get the list from an agent.");
        }

        yield return _mac;
        yield return new ButtonBlock("Send wake signal", DoAsync(() => WakeAsync(App, _mac.Value, "this address")), ButtonKind.Primary, "power");
    }
}

public sealed class SpeedPage(MainViewModel app) : Page(app, "Speed test")
{
    private const string ServerKey = "speed-server";
    private readonly FieldBlock _server = new("Test server (LibreSpeed)", app.Store.GetSetting(ServerKey) ?? string.Empty, "Empty: nearest public server");
    private readonly FiguresBlock _figures = new() { Unit = "Mbit/s" };
    private readonly BarsBlock _bars = new("Mbit/s");
    private CancellationTokenSource? _stop;

    public override void Closed() => _stop?.Cancel();

    protected override void Prepare()
    {
        if (_stop is not null)
        {
            return;
        }

        var history = App.Store.LoadMeasurements();
        _bars.Values = [.. history.Select(m => (double?)m.Download)];
        _bars.Caption = history.Count == 0 ? "Earlier results appear here." : "Earlier downloads, newest on the right.";
        if (history.LastOrDefault() is { } last)
        {
            _figures.Value = $"{last.Download:F0}";
            _figures.Caption = $"Download, {DeviceText.When(last.Time).ToLowerInvariant()}";
            _figures.Figures = [new("upload Mbit/s", $"{last.Upload:F0}"), new("ping ms", $"{last.Ping:F0}"), new("jitter ms", $"{last.Jitter:F1}")];
        }
        else
        {
            _figures.Caption = "Not tested yet";
        }
    }

    protected override IEnumerable<Block> Build() =>
    [
        _figures, _bars, _server,
        new ParagraphBlock("The test runs for about 20 seconds and can use several hundred megabytes. The server sees your public IP address.", true),
    ];

    protected override IEnumerable<ButtonBlock> BuildDock() =>
        [_stop is null ? new ButtonBlock("Start test", DoAsync(RunAsync), ButtonKind.Primary, "play") : Plain("Stop", () => _stop?.Cancel(), "x")];

    private async Task RunAsync()
    {
        using var stop = _stop = new CancellationTokenSource();
        Refresh();
        try
        {
            var text = _server.Value.Trim();
            App.Store.SetSetting(ServerKey, text.Length == 0 ? null : text);
            _figures.Caption = "Looking for the nearest server";
            _figures.Progress = 0;
            Uri? server;
            if (text.Length == 0)
            {
                (_, server) = await Task.Run(() => SpeedServers.FindNearestAsync(stop.Token));
            }
            else if (!Uri.TryCreate(text.TrimEnd('/') + "/", UriKind.Absolute, out server) || server.Scheme is not ("http" or "https"))
            {
                throw new InvalidOperationException("Enter a web address, for example https://speed.example.net/backend.");
            }

            var result = await Task.Run(() => new SpeedTest(server).RunAsync((phase, percent, speed) => Dispatcher.UIThread.Post(() =>
            {
                if (_stop is not null)
                {
                    _figures.Caption = phase;
                    _figures.Progress = percent;
                    _figures.Value = speed > 0 ? $"{speed:F0}" : "–";
                }
            }), stop.Token));
            App.Store.AddMeasurement(result);
        }
        finally
        {
            _stop = null;
            _figures.Progress = null;
            Refresh();
        }
    }
}

public static class WifiAdvice
{
    /// <summary>Suggests a channel for 2.4 GHz, where only 1, 6 and 11 do not overlap.</summary>
    public static string? For(IReadOnlyList<AccessPoint> points, string band)
    {
        if (points.FirstOrDefault(p => p.Connected) is not { } own)
        {
            return null;
        }

        var others = points.Where(p => p.Ssid != own.Ssid).ToList();
        if (band != "2.4")
        {
            var same = others.Count(p => p.Channel == own.Channel);
            return same == 0
                ? $"No other network uses your channel {own.Channel}. No change needed."
                : $"{same} other networks start on your channel {own.Channel}.";
        }

        // Signals add up as power, not as dBm.
        double Load(int channel) => others.Where(p => Math.Abs(p.Channel - channel) < 5).Sum(p => Math.Pow(10, p.Signal / 10.0));
        var best = new[] { 1, 6, 11 }.MinBy(Load);
        return best == own.Channel || Load(best) * 2 > Load(own.Channel)
            ? $"Your channel {own.Channel} is as good as the others. No change needed."
            : $"Channel {best} is less crowded than your channel {own.Channel}. You can change it in the router settings.";
    }
}
