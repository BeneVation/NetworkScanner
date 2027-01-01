using NetworkScanner.Core;

namespace NetworkScanner.ViewModels;

public static class DeviceText
{
    public static string Icon(string type) => type switch
    {
        "Router" or "Network device" => "router",
        "Computer" => "laptop",
        "Phone" or "Tablet" => "phone",
        "TV" => "tv",
        "Printer" => "printer",
        "Network storage" => "nas",
        "Camera" => "camera",
        "Mini computer" => "board",
        "Smart home" => "bulb",
        "Speaker" => "speaker",
        "Game console" => "game",
        _ => "unknown",
    };

    public static string Status(Device d) => !d.Online ? "No answer" : d.IsNew ? "New" : "Online";

    public static string When(DateTimeOffset time) => time.Date == DateTimeOffset.Now.Date
        ? $"Today, {time:HH:mm}"
        : time.Date == DateTimeOffset.Now.Date.AddDays(-1) ? $"Yesterday, {time:HH:mm}" : $"{time:d MMM yyyy, HH:mm}";

    /// <summary>A camera is never certain.</summary>
    public static string Kind(Device d) => d.Type == "Camera" && d.CustomType is null ? "Possible camera" : d.Type == "Unknown" ? "Type not known" : d.Type;

    public static uint Order(Device d) => System.Net.IPAddress.TryParse(d.Ip, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
        ? Subnet.ToNumber(a) : uint.MaxValue;
}

public sealed class DevicesPage : Page
{
    private readonly SearchBlock _search;
    private readonly HashSet<string> _selected = [];
    private string _filter = "all";
    private bool _selecting;

    public DevicesPage(MainViewModel app)
        : base(app, "Devices")
    {
        IsRoot = true;
        _search = new SearchBlock("Search devices", Refresh);
    }

    protected override void Prepare()
    {
        var online = App.Devices.Count(d => d.Online);
        Title = App.Devices.Count == 0 ? "Devices" : $"{online} online";
        Subtitle = App.Network is null ? "No network" : null;
        HeaderButton = App.Network is { } network ? Plain(network.Interface, () => App.Show(new NetworkPage(App)), "wifi") : null;
        Map = BuildMap();
        _search.Button = _search.Button?.Text == (_selecting ? "Cancel" : "Select") ? _search.Button : Plain(_selecting ? "Cancel" : "Select", () =>
        {
            _selecting = !_selecting;
            _selected.Clear();
            Refresh();
        });
    }

    protected override IEnumerable<Block> Build()
    {
        if (!App.Permitted)
        {
            yield return new NoteBlock("lock",
                "Android has not allowed local network access. Without it, the app cannot find any device. If no prompt appears, open Android settings, Apps, NetworkScanner, Permissions.",
                true, new ButtonBlock("Allow access", DoAsync(App.DiscoverAsync), ButtonKind.Primary));
            yield break;
        }

        if (App.Network is null)
        {
            yield return new NoteBlock("wifi", "This device is not connected to a network. Connect to Wi-Fi or plug in a cable.", true,
                Plain("Check again", () => App.Show(new NetworkPage(App))));
            yield break;
        }

        if (App.Devices.Count == 0)
        {
            yield return new ParagraphBlock(App.Discovery is null
                ? "No device is known yet. Tap Find devices to search your network."
                : "Waiting for the first answer.");
            yield break;
        }

        yield return _search;
        yield return new SegmentsBlock(true,
        [
            Chip("all", "All", _ => true), Chip("on", "Online", d => d.Online),
            Chip("new", "New", d => d.IsNew), Chip("off", "No answer", d => !d.Online),
        ]);

        var shown = App.Devices.Where(Filter(_filter))
            .Where(d => _search.Matches(d.Name, d.Ip, d.Vendor, d.Type, d.Location, d.Owner, d.Mac))
            .OrderBy(DeviceText.Order).ToList();
        if (shown.Count == 0)
        {
            yield return new ParagraphBlock("No device matches. Change the search or the filter.");
            yield break;
        }

        var fresh = shown.Where(d => d.IsNew).ToList();
        if (fresh.Count > 0)
        {
            yield return new HeadingBlock("Not approved yet");
            foreach (var d in fresh)
            {
                yield return Row(d);
            }

            if (fresh.Count < shown.Count)
            {
                yield return new HeadingBlock("Known devices");
            }
        }

        foreach (var d in shown.Where(d => !d.IsNew))
        {
            yield return Row(d);
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock()
    {
        if (App.Network is null || !App.Permitted)
        {
            yield break;
        }

        if (_selecting)
        {
            yield return Plain("All", () =>
            {
                var all = App.Devices.Where(d => d.Online && !d.NoScan && !d.Id.StartsWith(ScanEngine.PendingPrefix, StringComparison.Ordinal)).Select(d => d.Id).ToHashSet();
                var had = _selected.SetEquals(all);
                _selected.Clear();
                _selected.UnionWith(had ? [] : all);
                Refresh();
            });
            yield return Primary($"Scan ports ({_selected.Count})", () =>
            {
                ScanSheet.Open(App, [.. App.Devices.Where(d => _selected.Contains(d.Id))]);
                _selecting = false;
                Refresh();
            }, "plug");
        }
        else if (App.Discovery is not null)
        {
            yield return Plain("Stop search", App.StopDiscovery, "x");
        }
        else
        {
            yield return new ButtonBlock("Find devices", DoAsync(App.DiscoverAsync), ButtonKind.Primary, "scan");
        }
    }

    private static Func<Device, bool> Filter(string id) => id switch
    {
        "on" => d => d.Online,
        "new" => d => d.IsNew,
        "off" => d => !d.Online,
        _ => _ => true,
    };

    private Segment Chip(string id, string text, Func<Device, bool> count) => new($"{text} {App.Devices.Count(count)}", _filter == id, Do(() =>
    {
        _filter = id;
        Refresh();
    }));

    private RowBlock Row(Device d)
    {
        if (d.Id.StartsWith(ScanEngine.PendingPrefix, StringComparison.Ordinal))
        {
            return new RowBlock("unknown", d.Name, $"{d.Ip}, looking it up", null, d.Id) { End = "Online" };
        }

        var select = Do(() =>
        {
            if (!_selected.Remove(d.Id))
            {
                _selected.Add(d.Id);
            }

            Refresh();
        });
        return new RowBlock(DeviceText.Icon(d.Type), d.Name, $"{d.Ip}, {(d.IsNew ? DeviceText.Kind(d) : d.Vendor ?? DeviceText.Kind(d))}",
            _selecting ? select : Do(() => App.Show(new DevicePage(App, d.Id))), d.Id)
        {
            End = d.Online && !d.IsNew ? (d.PortsScannedAt is null ? null : $"{d.Ports.Count} open") : DeviceText.Status(d),
            Hot = d.IsNew,
            Checked = _selecting ? _selected.Contains(d.Id) : null,
            Current = !_selecting && App.IsWide && App.Detail is DevicePage page && page.DeviceId == d.Id,
        };
    }

    private AddressMapModel? BuildMap()
    {
        if (App.Network is not { } network)
        {
            return null;
        }

        // Larger networks are shown in 256 equal parts.
        const int cells = 256;
        var size = 1L << (32 - network.PrefixLength);
        var states = new byte[Math.Min(cells, size)];
        var done = App.Discovery is { Total: > 0 } job ? (long)states.Length * job.Done / job.Total : 0;
        Array.Fill(states, (byte)1, 0, (int)Math.Min(done, states.Length));
        foreach (var d in App.Devices)
        {
            if (System.Net.IPAddress.TryParse(d.Ip, out var ip) && network.Subnet.Contains(ip))
            {
                var index = network.Subnet.IndexOf(ip) * states.Length / size;
                var state = (byte)(d.IsNew ? 3 : d.Online ? 2 : 4);
                states[index] = states[index] == 3 ? (byte)3 : state;
            }
        }

        return new AddressMapModel(states, App.Discovery is { } progress
            ? $"Checking {progress.Done} of {progress.Total} addresses"
            : network.Subnet.ToString(), App.Discovery is null);
    }
}

public sealed class DevicePage(MainViewModel app, string deviceId, string section = "Overview") : Page(app, string.Empty)
{
    private string _section = section;

    public string DeviceId => deviceId;

    protected override void Prepare()
    {
        if (App.Find(deviceId) is not { } d)
        {
            Title = "Device not found";
            Subtitle = null;
            HeaderButton = null;
            return;
        }

        Title = d.Name;
        Subtitle = $"{d.Ip}, {DeviceText.Status(d).ToLowerInvariant()}";
        HeaderButton ??= Plain("Edit", () => App.ShowSheet(new EditSheet(App, App.Find(deviceId)!)), "edit");
    }

    protected override IEnumerable<Block> Build()
    {
        if (App.Find(deviceId) is not { } d)
        {
            yield return new ParagraphBlock("This device was forgotten or merged.");
            yield break;
        }

        yield return new ButtonsBlock(
            Primary("Scan", () => ScanSheet.Open(App, [d]), "plug"),
            Plain("Ping", () => App.Show(new PingPage(App, d.Ip, d.Name)), "pulse"),
            new ButtonBlock("Wake", DoAsync(() => WakePage.WakeAsync(App, d.Mac, d.Name)), ButtonKind.Normal, "power"));
        yield return new SegmentsBlock(false,
            [.. new[] { "Overview", "Ports", "History", "Control" }.Select(s => new Segment(s, _section == s, Do(() =>
            {
                _section = s;
                Refresh();
            })))]);
        foreach (var block in _section switch
        {
            "Ports" => Ports(d),
            "History" => History(d),
            "Control" => Control(d),
            _ => Overview(d),
        })
        {
            yield return block;
        }
    }

    private IEnumerable<Block> Overview(Device d)
    {
        if (d.IsNew)
        {
            yield return new NoteBlock("warn", $"First seen {DeviceText.When(d.FirstSeen).ToLowerInvariant()}. Do you know this device?", true,
                new ButtonBlock("Approve", DoAsync(() => ApprovalPage.ApproveAsync(App, d)), ButtonKind.Primary));
        }

        if (App.Find(d.MaybeSameAs) is { } other)
        {
            yield return new NoteBlock("info", $"This may be {other.Name}. Phones can change their MAC address. Merge only if you are sure.", false,
                new ButtonBlock("Same device", DoAsync(async () =>
                {
                    await App.Backend.MergeAsync(d.Id, other.Id);
                    App.Show(new DevicePage(App, other.Id));
                })),
                new ButtonBlock("Different", DoAsync(() => App.UpdateAsync(d, x => x.MaybeSameAs = null))));
        }

        yield return d.CustomType is not null
            ? new LevelBlock($"{d.Type}, set by you", 100, string.Empty)
            : d.Type == "Unknown"
                ? new ParagraphBlock("Too few clues to tell the type. A port scan can help, or choose the type yourself with Edit.", true)
                : new LevelBlock($"{DeviceText.Kind(d)}, {d.Confidence}% sure", d.Confidence, string.Join(". ", d.Evidence) + ".");

        var hidden = App.Agent is null && App.Network is { Remote: true };
        var lines = new List<LookupLine>
        {
            new("Address", d.Ip),
            new("MAC", d.Mac is null ? (hidden ? "Not visible from this network" : App.Backend.CanReadMac ? "Not known" : "Hidden by Android") : d.Mac + (d.RandomMac ? " (random)" : string.Empty)),
            new("Vendor", d.Vendor ?? (hidden ? "Not visible from this network" : App.Backend.CanReadMac ? (d.RandomMac ? "Not visible, random address" : "Not known") : "Needs a paired agent")),
        };
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                lines.Add(new LookupLine(label, value));
            }
        }

        Add("System", d.Os);
        Add("Model", d.Description);
        Add("Host name", d.HostName);
        Add("IPv6", string.Join('\n', d.Ipv6));
        Add("Services", string.Join(", ", d.Services));
        Add("Place", d.Location);
        Add("Belongs to", d.Owner);
        Add("First seen", DeviceText.When(d.FirstSeen));
        Add("Last seen", d.Online ? "In the last search" : DeviceText.When(d.LastSeen));
        Add("Notes", d.Notes);
        yield return new FactsBlock(lines);
        if (!App.Backend.CanReadMac && !hidden)
        {
            yield return NeedsAgent("Android hides MAC addresses and vendors. An agent can read them.");
        }
    }

    private IEnumerable<Block> Ports(Device d)
    {
        if (d.PortsScannedAt is null && d.Ports.Count == 0)
        {
            yield return new ParagraphBlock(App.PortJob is null
                ? "The ports of this device have not been scanned yet."
                : "Open ports appear here as they are found.");
            yield break;
        }

        if (d.PortsScannedAt is { } time)
        {
            yield return new ParagraphBlock(
                $"{d.Ports.Count} open, {d.PortsClosed} closed, {d.PortsFiltered} no answer. {d.PortProfile} scan, {DeviceText.When(time).ToLowerInvariant()}. UDP ports were not checked.", true);
        }

        foreach (var port in d.Ports)
        {
            yield return new PortBlock(port, d.Ip, DoAsync(() => App.OpenPortAsync(d.Ip, port)));
        }
    }

    private IEnumerable<Block> History(Device d)
    {
        var events = App.Events.Where(e => e.DeviceId == d.Id).Take(100).ToList();
        if (events.Count == 0)
        {
            yield return new ParagraphBlock("Nothing has changed since this device was first seen.");
        }

        foreach (var e in events)
        {
            yield return new RowBlock(ActivityPage.Icon(e), e.Title, e.Detail, key: e.Id.ToString()) { End = DeviceText.When(e.Time), Hot = e.Important };
        }
    }

    private IEnumerable<Block> Control(Device d)
    {
        yield return new ToggleBlock("Critical device", "Tell me when it stops answering. Alerts need an agent.", d.Critical,
            DoAsync(() => SaveAsync(d, x => x.Critical = !x.Critical)));
        yield return new ToggleBlock("Do not scan ports", "For fragile devices that react badly to scans", d.NoScan,
            DoAsync(() => SaveAsync(d, x => x.NoScan = !x.NoScan)));
        yield return new NoteBlock("info", "Blocking and pausing devices is not available yet. It needs support for your router model.");
        yield return Danger("Forget this device", () => App.ShowSheet(new ConfirmSheet(App, $"Forget {d.Name}?",
            "Its name, notes and port results are deleted. If it is still in the network, the next search shows it as new.", "Forget device", async () =>
            {
                await App.Backend.ForgetAsync(d.Id);
                App.Show(null);
                await App.ReloadAsync();
            })));
    }

    private async Task SaveAsync(Device d, Action<Device> change)
    {
        await App.UpdateAsync(d, change);
        Refresh();
    }
}

public sealed class ResultsPage(MainViewModel app, IReadOnlyList<string> ids) : Page(app, "Port scan")
{
    protected override IEnumerable<Block> Build()
    {
        var devices = ids.Select(App.Find).OfType<Device>().ToList();
        Title = $"{devices.Sum(d => d.Ports.Count)} open ports";
        Subtitle = $"On {devices.Count} devices";
        foreach (var d in devices)
        {
            yield return new RowBlock(DeviceText.Icon(d.Type), d.Name, d.Ip, Do(() => App.Show(new DevicePage(App, d.Id, "Ports"))), d.Id)
            {
                End = $"{d.Ports.Count} open",
            };
            foreach (var port in d.Ports)
            {
                yield return new PortBlock(port, d.Ip, DoAsync(() => App.OpenPortAsync(d.Ip, port)));
            }
        }
    }
}

public sealed class ScanSheet : Page
{
    private readonly IReadOnlyList<Device> _devices;
    private readonly FieldBlock _custom = new("Ports", "1-1024, 8080", "22, 80, 8000-8100");
    private string _profile = "Quick";
    private string? _problem;

    private ScanSheet(MainViewModel app, IReadOnlyList<Device> devices)
        : base(app, "Scan ports")
    {
        _devices = devices;
        Subtitle = devices.Count == 1 ? devices[0].Name : $"{devices.Count} devices";
    }

    public static void Open(MainViewModel app, IReadOnlyList<Device> devices)
    {
        var usable = devices.Where(d => !d.NoScan).ToList();
        if (usable.Count == 0)
        {
            app.ShowToast(devices.Count == 0 ? "Select at least one device." : "This device is set to \"Do not scan ports\".");
            return;
        }

        app.ShowSheet(new ScanSheet(app, usable));
    }

    protected override IEnumerable<Block> Build()
    {
        yield return Option("Quick", $"{PortProfile.Quick.Ports.Count} common ports");
        yield return Option("Standard", "1 to 1024, plus common high ports");
        yield return Option("Full", "All 65,535 ports, takes much longer");
        yield return Option("Custom", "Choose your own ports");
        if (_profile == "Custom")
        {
            yield return _custom;
        }

        if (_problem is not null)
        {
            yield return new NoteBlock("warn", _problem, true);
        }

        yield return new ParagraphBlock("Uses normal TCP connections, which work without special rights.", true);
        yield return Primary("Start scan", Start, "plug");
    }

    private OptionBlock Option(string name, string detail) => new(name, detail, _profile == name, Do(() =>
    {
        _profile = name;
        _problem = null;
        Refresh();
    }));

    private void Start()
    {
        var profile = _profile == "Custom" ? _custom.Value : _profile;
        if (PortProfile.Find(profile) is null)
        {
            _problem = "Enter ports from 1 to 65535, for example 22, 80 or 1-1024.";
            Refresh();
            return;
        }

        App.CloseSheet();
        if (_devices.Count == 1)
        {
            App.Show(new DevicePage(App, _devices[0].Id, "Ports"));
        }

        DoAsync(() => App.ScanPortsAsync(_devices, profile)).Execute(null);
    }
}

public sealed class EditSheet(MainViewModel app, Device device) : Page(app, "Edit device")
{
    private static readonly string[] Types =
    [
        "Router", "Network device", "Computer", "Phone", "Tablet", "TV", "Camera", "Printer", "Network storage", "Speaker", "Smart home",
        "Mini computer", "Game console",
    ];

    private readonly FieldBlock _name = new("Name", device.CustomName ?? string.Empty, device.Name);
    private readonly FieldBlock _place = new("Place", device.Location ?? string.Empty, "For example Kitchen");
    private readonly FieldBlock _owner = new("Belongs to", device.Owner ?? string.Empty, "Nobody");
    private readonly FieldBlock _notes = new("Notes", device.Notes ?? string.Empty) { Multiline = true };
    private string? _type = device.CustomType;

    protected override IEnumerable<Block> Build()
    {
        yield return _name;
        yield return _place;
        yield return _owner;
        yield return new HeadingBlock("Type");
        yield return new SegmentsBlock(true, [Choice("Detect", null), .. Types.Select(t => Choice(t, t))]);
        yield return _notes;
        yield return new ButtonBlock("Save", DoAsync(async () =>
        {
            await App.UpdateAsync(device, d =>
            {
                d.CustomName = _name.Value;
                d.Location = _place.Value;
                d.Owner = _owner.Value;
                d.Notes = _notes.Value;
                d.CustomType = _type;
            });
            App.CloseSheet();
            App.RefreshNow();
        }), ButtonKind.Primary);
    }

    private Segment Choice(string text, string? type) => new(text, _type == type, Do(() =>
    {
        _type = type;
        Refresh();
    }));
}

public sealed class ConfirmSheet(MainViewModel app, string question, string text, string yes, Func<Task> action) : Page(app, question)
{
    protected override IEnumerable<Block> Build()
    {
        yield return new ParagraphBlock(text);
        yield return new ButtonBlock(yes, DoAsync(async () =>
        {
            App.CloseSheet();
            await action();
        }), ButtonKind.Danger);
        yield return Plain("Cancel", App.CloseSheet);
    }
}
