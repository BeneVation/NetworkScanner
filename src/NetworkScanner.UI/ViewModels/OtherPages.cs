using System.Text;
using Avalonia.Threading;
using NetworkScanner.Client;
using NetworkScanner.Core;
using NetworkScanner.Data;

namespace NetworkScanner.ViewModels;

public sealed class ActivityPage : Page
{
    private readonly SearchBlock _search;
    private string _filter = "all";

    public ActivityPage(MainViewModel app)
        : base(app, "Activity")
    {
        IsRoot = true;
        _search = new SearchBlock("Search activity", Refresh);
    }

    public static string Icon(NetEvent e) => e.Kind switch
    {
        EventKinds.Joined => "plus",
        EventKinds.Left => "power",
        EventKinds.Warning => "warn",
        EventKinds.Action => "check",
        _ => "edit",
    };

    protected override void Prepare() => Subtitle = App.Agent is { } agent ? $"Watched by {agent.Agent.Name}" : "Recorded while you search";

    protected override IEnumerable<Block> Build()
    {
        yield return new RowBlock("people", "People", "Who is home", Do(() => App.Show(new PeoplePage(App)))) { Current = App.IsWide && App.Detail is PeoplePage };
        yield return new RowBlock("bell", "Alerts", "What to tell you, and where", Do(() => App.Show(new AlertsPage(App)))) { Current = App.IsWide && App.Detail is AlertsPage };
        yield return _search;
        yield return new SegmentsBlock(true,
        [
            Chip("all", "All"), Chip(EventKinds.Joined, "Joined"), Chip(EventKinds.Left, "Left"), Chip(EventKinds.Changed, "Changed"),
            Chip(EventKinds.Warning, "Warnings"), Chip(EventKinds.Action, "Actions"),
        ]);
        var events = App.Events.Where(e => _filter == "all" || e.Kind == _filter).Where(e => _search.Matches(e.Title, e.Detail)).Take(200).ToList();
        if (events.Count == 0)
        {
            yield return new ParagraphBlock(App.Events.Count == 0 ? "Nothing has happened yet. Changes between two searches appear here." : "No activity of this kind.");
        }

        var day = DateTime.MinValue;
        foreach (var e in events)
        {
            if (e.Time.Date != day)
            {
                day = e.Time.Date;
                yield return new HeadingBlock(day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : $"{day:dddd, d MMMM}");
            }

            yield return new RowBlock(Icon(e), e.Title, e.Detail,
                App.Find(e.DeviceId) is null ? null : Do(() => App.Show(new DevicePage(App, e.DeviceId!))), e.Id.ToString())
            {
                End = $"{e.Time:HH:mm}",
                Hot = e.Important,
            };
        }
    }

    private Segment Chip(string id, string text) => new(text, _filter == id, Do(() =>
    {
        _filter = id;
        Refresh();
    }));
}

/// <summary>Base for pages that edit the agent's settings.</summary>
public abstract class AgentSettingsPage(MainViewModel app, string title) : Page(app, title)
{
    protected AgentSettings? Settings { get; private set; }

    public override void Opened()
    {
        if (App.Agent is not null)
        {
            DoAsync(async () =>
            {
                Settings = await App.Agent!.GetSettingsAsync();
                await LoadAsync();
                Refresh();
            }).Execute(null);
        }
    }

    protected virtual Task LoadAsync() => Task.CompletedTask;

    protected ToggleBlock Setting(string title, string detail, bool value, Action<AgentSettings> change) => new(title, detail, value, DoAsync(async () =>
    {
        change(Settings!);
        await SaveAsync();
        Refresh();
    }));

    protected Task SaveAsync() => App.Agent!.SaveSettingsAsync(Settings!);
}

public sealed class PeoplePage(MainViewModel app) : AgentSettingsPage(app, "People")
{
    private IReadOnlyList<Person> _people = [];

    protected override async Task LoadAsync() => _people = await App.Agent!.GetPeopleAsync();

    protected override IEnumerable<Block> Build()
    {
        if (App.Agent is null)
        {
            yield return NeedsAgent("It notices when the phones of your household come and go.");
            yield break;
        }

        if (Settings is null)
        {
            yield return new ParagraphBlock("Asking the agent.");
            yield break;
        }

        foreach (var p in _people)
        {
            yield return new RowBlock("people", p.Name, $"{(p.Home ? "Home" : "Away")} since {DeviceText.When(p.Since).ToLowerInvariant()}", key: p.Name) { End = p.DeviceName };
        }

        if (_people.Count == 0)
        {
            yield return new ParagraphBlock(Settings.Presence
                ? "Nobody yet. Open a phone in Devices, choose Edit and fill in \"Belongs to\"."
                : "Presence history is off. Nothing about people is recorded.");
        }

        yield return new ToggleBlock("Keep presence history", $"Deleted after {Settings.PresenceDays} days. This is personal data, so tell the people you add.",
            Settings.Presence, DoAsync(async () =>
            {
                Settings.Presence = !Settings.Presence;
                await SaveAsync();
                await LoadAsync();
                Refresh();
            }));
        yield return Danger("Delete presence history", () => App.ShowSheet(new ConfirmSheet(App, "Delete presence history?",
            "All records of devices that joined or left are deleted on the agent. This cannot be undone.", "Delete", async () =>
            {
                await App.Agent.DeletePresenceAsync();
                await App.ReloadAsync();
            })));
    }
}

public sealed class AlertsPage(MainViewModel app) : AgentSettingsPage(app, "Alerts")
{
    private readonly FieldBlock _ntfy = new("Phone, through ntfy", placeholder: "https://ntfy.example.net/my-topic");
    private readonly FieldBlock _webhook = new("Webhook", placeholder: "https://example.net/hook");
    private readonly FieldBlock _mqtt = new("MQTT server", placeholder: "192.168.1.20:1883");
    private readonly FieldBlock _topic = new("MQTT topic");
    private readonly FieldBlock _mailTo = new("Email to", placeholder: "me@example.net");
    private readonly FieldBlock _smtp = new("Mail server", placeholder: "smtp.example.net:587");
    private readonly FieldBlock _user = new("Mail user");
    private readonly FieldBlock _password = new("Mail password", placeholder: "Empty: keep the saved one") { Password = true };

    protected override Task LoadAsync()
    {
        var s = Settings!;
        _ntfy.Value = s.NtfyUrl ?? string.Empty;
        _webhook.Value = s.WebhookUrl ?? string.Empty;
        _mqtt.Value = s.MqttHost ?? string.Empty;
        _topic.Value = s.MqttTopic;
        _mailTo.Value = s.MailTo ?? string.Empty;
        _smtp.Value = s.SmtpHost is null ? string.Empty : $"{s.SmtpHost}:{s.SmtpPort}";
        _user.Value = s.SmtpUser ?? string.Empty;
        return Task.CompletedTask;
    }

    protected override IEnumerable<Block> Build()
    {
        if (App.Agent is null)
        {
            yield return NeedsAgent("Alerts come from the agent, also when this app is closed.");
            yield break;
        }

        if (Settings is null)
        {
            yield return new ParagraphBlock("Asking the agent.");
            yield break;
        }

        yield return new HeadingBlock("Tell me when");
        yield return Setting("A new device joins", "Within one scan interval", Settings.AlertJoined, s => s.AlertJoined = !s.AlertJoined);
        yield return Setting("A critical device stops answering", $"After {ScanEngine.MissesUntilOffline} missed checks", Settings.AlertCritical, s => s.AlertCritical = !s.AlertCritical);
        yield return Setting("Something looks like an attack", "The router's MAC address changes or is used twice", Settings.AlertSecurity, s => s.AlertSecurity = !s.AlertSecurity);
        yield return new HeadingBlock("Send to");
        yield return new ParagraphBlock("Fill in at least one. Messages contain device names and addresses.", true);
        foreach (var field in new[] { _ntfy, _webhook, _mqtt, _topic, _mailTo, _smtp, _user, _password })
        {
            yield return field;
        }

        yield return new ButtonsBlock(
            new ButtonBlock("Save", DoAsync(SaveFieldsAsync), ButtonKind.Primary),
            new ButtonBlock("Save and test", DoAsync(async () =>
            {
                await SaveFieldsAsync();
                await App.Agent!.SendTestAlertAsync();
                App.ShowToast("Test alert sent.");
            }), ButtonKind.Normal, "bell"));
    }

    private async Task SaveFieldsAsync()
    {
        static string? Text(FieldBlock field) => string.IsNullOrWhiteSpace(field.Value) ? null : field.Value.Trim();
        var s = Settings!;
        var server = Text(_smtp)?.Split(':');
        s.NtfyUrl = Text(_ntfy);
        s.WebhookUrl = Text(_webhook);
        s.MqttHost = Text(_mqtt);
        s.MqttTopic = Text(_topic) ?? new AgentSettings().MqttTopic;
        s.MailTo = Text(_mailTo);
        s.SmtpHost = server?[0];
        s.SmtpPort = server is [_, var port] && int.TryParse(port, out var number) ? number : 587;
        s.SmtpUser = Text(_user);
        s.SmtpPassword = Text(_password);
        await SaveAsync();
        s.SmtpPassword = null;
        _password.Value = string.Empty;
        App.ShowToast("Saved.");
    }
}

public sealed class ProtectPage : Page
{
    public ProtectPage(MainViewModel app)
        : base(app, "Protect")
    {
        IsRoot = true;
        Subtitle = "Checks, and who may be in your network";
    }

    protected override IEnumerable<Block> Build()
    {
        var waiting = App.Devices.Count(d => d.IsNew);
        var cameras = App.Devices.Count(d => d.Type == "Camera");
        yield return new RowBlock("check", "Approve devices", waiting == 0 ? "Nobody is waiting" : $"{waiting} waiting", Do(() => App.Show(new ApprovalPage(App))))
        {
            Hot = waiting > 0,
            Current = App.IsWide && App.Detail is ApprovalPage,
        };
        yield return new RowBlock("router", "Router check", "Open services and old encryption", Do(() => App.Show(new GatewayPage(App)))) { Current = App.IsWide && App.Detail is GatewayPage };
        yield return new RowBlock("camera", "Cameras and smart devices", cameras == 0 ? "No possible camera found" : $"{cameras} possible", Do(() => App.Show(new CamerasPage(App))))
        {
            Current = App.IsWide && App.Detail is CamerasPage,
        };
        yield return new RowBlock("protect", "Network watch", "Signs of attacks", Do(() => App.Show(new WatchPage(App)))) { Current = App.IsWide && App.Detail is WatchPage };
    }
}

public sealed class ApprovalPage(MainViewModel app) : Page(app, "Approve devices")
{
    public static async Task ApproveAsync(MainViewModel app, Device device)
    {
        await app.UpdateAsync(device, d => d.IsNew = false);
        app.RefreshNow();
        app.ShowToast($"{device.Name} approved.", "Undo", () => _ = app.UpdateAsync(app.Find(device.Id) ?? device, d => d.IsNew = true));
    }

    protected override IEnumerable<Block> Build()
    {
        var waiting = App.Devices.Where(d => d.IsNew).OrderByDescending(d => d.FirstSeen).ToList();
        if (waiting.Count == 0)
        {
            yield return new ParagraphBlock("Nobody is waiting. Devices that appear after the first search are listed here until you approve them.");
        }

        foreach (var d in waiting)
        {
            yield return new RowBlock(DeviceText.Icon(d.Type), d.Name, $"{DeviceText.Kind(d)}, {d.Ip}", Do(() => App.Show(new DevicePage(App, d.Id))), d.Id) { Hot = true };
            yield return new ButtonBlock($"Approve {d.Name}", DoAsync(() => ApproveAsync(App, d)));
        }

        yield return new NoteBlock("info", "Approving only marks a device as known. It does not block the others. Blocking needs support for your router model and is not available yet.");
    }
}

/// <summary>Runs checks and shows the results.</summary>
public abstract class CheckPage(MainViewModel app, string title) : Page(app, title)
{
    private IReadOnlyList<CheckResult>? _results;

    public override void Opened() => DoAsync(RunAsync).Execute(null);

    protected abstract Task<IReadOnlyList<CheckResult>> CheckAsync();

    protected virtual IEnumerable<Block> BuildMore() => [];

    protected override IEnumerable<Block> Build()
    {
        if (_results is null)
        {
            yield return new ParagraphBlock("Checking. This takes a few seconds.");
        }

        foreach (var r in _results ?? [])
        {
            yield return new RowBlock(r.Ok switch { true => "check", false => "warn", _ => "info" }, r.Title, r.Detail) { Hot = r.Ok == false };
        }

        foreach (var block in BuildMore())
        {
            yield return block;
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock() => [new("Check again", DoAsync(RunAsync), ButtonKind.Primary)];

    protected async Task RunAsync()
    {
        _results = null;
        Refresh();
        try
        {
            _results = await Task.Run(CheckAsync);
        }
        finally
        {
            _results ??= [];
            Refresh();
        }
    }
}

public sealed class GatewayPage(MainViewModel app) : CheckPage(app, "Router check")
{
    protected override Task<IReadOnlyList<CheckResult>> CheckAsync() =>
        SecurityChecks.CheckGatewayAsync(App.OwnNetwork ?? throw new InvalidOperationException("No network."), CancellationToken.None);

    protected override IEnumerable<Block> BuildMore() =>
        [new NoteBlock("info", "Do you still use the password from the router label? Change it. This check never tries passwords.")];
}

public sealed class WatchPage(MainViewModel app) : CheckPage(app, "Network watch")
{
    private IReadOnlyList<AccessPoint> _unknown = [];

    protected override async Task<IReadOnlyList<CheckResult>> CheckAsync()
    {
        var network = App.OwnNetwork ?? throw new InvalidOperationException("No network.");
        var results = new List<CheckResult>
        {
            App.Platform.CanReadMac
                ? SecurityChecks.CheckDuplicateMac(network, await App.Platform.GetNeighboursAsync(network, CancellationToken.None))
                : new("Duplicate answers not checked", "Android hides MAC addresses. A paired agent checks this all the time.", null),
        };
        try
        {
            var seen = await App.Platform.GetAccessPointsAsync(CancellationToken.None);
            _unknown = SecurityChecks.UnknownAccessPoints(seen, Approved());
            var name = seen.FirstOrDefault(a => a.Connected)?.Ssid;
            results.Add(name is null
                ? new("Wi-Fi name not checked", "This device is not connected by Wi-Fi.", null)
                : _unknown.Count == 0
                    ? new("No copied Wi-Fi name", $"Every access point named {name} is known.", true)
                    : new($"{_unknown.Count} access points named {name} are not approved",
                        "They can be your own router and repeaters, or a copy made by an attacker. Compare the addresses with the labels.", false));
        }
        catch (NotSupportedException e)
        {
            _unknown = [];
            results.Add(new("Wi-Fi name not checked", e.Message, null));
        }

        return results;
    }

    protected override IEnumerable<Block> BuildMore()
    {
        foreach (var a in _unknown)
        {
            yield return new RowBlock("wifi", a.Bssid, $"Channel {a.Channel}, {a.Signal} dBm", key: a.Bssid);
        }

        if (_unknown.Count > 0)
        {
            yield return new ButtonBlock("These are mine, approve all", DoAsync(async () =>
            {
                App.Store.SetSetting(Key(), string.Join(' ', Approved().Concat(_unknown.Select(a => a.Bssid)).Distinct()));
                await RunAsync();
            }), ButtonKind.Normal, "check");
        }
    }

    private static string Key() => "approved-access-points";

    private string[] Approved() => App.Store.GetSetting(Key())?.Split(' ') ?? [];
}

public sealed class CamerasPage(MainViewModel app) : Page(app, "Cameras and smart devices")
{
    protected override IEnumerable<Block> Build()
    {
        var cameras = App.Devices.Where(d => d.Type == "Camera").ToList();
        if (cameras.Count == 0)
        {
            yield return new ParagraphBlock("The last search found no possible camera.");
        }

        foreach (var d in cameras)
        {
            yield return new RowBlock("camera", d.Name, $"{DeviceText.Kind(d)}, {d.Ip}. {string.Join(". ", d.Evidence)}", Do(() => App.Show(new DevicePage(App, d.Id))), d.Id)
            {
                End = d.CustomType is null ? $"{d.Confidence}%" : null,
                Hot = d.IsNew,
            };
        }

        var smart = App.Devices.Where(d => d.Type is "Smart home" or "TV" or "Speaker").OrderBy(DeviceText.Order).ToList();
        if (smart.Count > 0)
        {
            yield return new HeadingBlock("Smart devices");
        }

        foreach (var d in smart)
        {
            yield return new RowBlock(DeviceText.Icon(d.Type), d.Name, $"{d.Type}, {d.Ip}", Do(() => App.Show(new DevicePage(App, d.Id))), d.Id);
        }

        yield return new NoteBlock("info", "A camera that is off, or on another network, cannot be found.");
        if (!App.Backend.CanReadMac)
        {
            yield return NeedsAgent("Without it, the vendor clue is missing and some cameras may not be recognised.");
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock() => App.Discovery is null
        ? [new("Search again", DoAsync(App.DiscoverAsync), ButtonKind.Primary, "scan")]
        : [Plain("Stop search", App.StopDiscovery, "x")];
}

public sealed class MorePage : Page
{
    public MorePage(MainViewModel app)
        : base(app, "More")
    {
        IsRoot = true;
        Subtitle = $"NetworkScanner for {app.PlatformName}";
    }

    protected override IEnumerable<Block> Build() =>
    [
        Item("agent", "Agent", App.Agent is null ? "Not paired" : App.Agent.Agent.Name, () => new AgentPage(App)),
        Item("wifi", "Network", App.Network is { } n ? $"{n.Interface}, {n.Subnet}" : "No network", () => new NetworkPage(App)),
        Item("tune", "Scanning", "Probes and vendor list", () => new ScanningPage(App)),
        Item("file", "Export", "CSV, JSON or PDF", () => new ExportPage(App)),
        Item("info", "About", "Permission, privacy and version", () => new AboutPage(App)),
    ];

    private RowBlock Item<T>(string icon, string title, string detail, Func<T> open)
        where T : Page => new(icon, title, detail, Do(() => App.Show(open()))) { Current = App.IsWide && App.Detail is T };
}

public sealed class AgentPage(MainViewModel app) : AgentSettingsPage(app, "Agent")
{
    private readonly FieldBlock _interval = new("Minutes between two checks", "5");
    private AgentInfo? _info;

    protected override async Task LoadAsync()
    {
        _info = await App.Agent!.GetInfoAsync();
        _interval.Value = Settings!.IntervalMinutes.ToString();
    }

    protected override IEnumerable<Block> Build()
    {
        if (App.Agent is not { } agent)
        {
            yield return new ParagraphBlock("An agent is a small service on a computer that stays on. It adds:");
            yield return new RowBlock("activity", "Activity around the clock", "Who joined, who left, what changed");
            yield return new RowBlock("bell", "Alerts", "Phone, webhook, MQTT or email");
            if (!App.Platform.CanReadMac)
            {
                yield return new RowBlock("router", "MAC addresses and vendors", "The agent reads what this phone hides");
            }

            yield return Primary("Pair an agent", () => App.ShowSheet(new PairSheet(App)));
            yield return new ParagraphBlock("Runs as a Windows service, on Linux or in Docker on Linux. See docs/agent.md.", true);
            yield break;
        }

        yield return new FactsBlock(
        [
            new("Runs on", agent.Agent.Name), new("Address", agent.Agent.Address), new("Connection", "Encrypted, only this certificate is accepted"),
            new("Check code", RemoteBackend.CheckCode(agent.Agent.Fingerprint)),
            new("Network", _info?.Network ?? "Asking the agent"), new("Running since", _info is null ? "Asking the agent" : DeviceText.When(_info.StartedAt)),
        ]);
        if (Settings is not null)
        {
            yield return _interval;
            yield return new ButtonBlock("Save", DoAsync(async () =>
            {
                Settings.IntervalMinutes = int.TryParse(_interval.Value, out var minutes)
                    ? minutes : throw new InvalidOperationException("Enter a number of minutes.");
                await SaveAsync();
                App.ShowToast("Saved.");
            }));
        }

        yield return Danger("Remove pairing", () => App.ShowSheet(new ConfirmSheet(App, "Remove pairing?",
            "This app loses access to the agent. The agent keeps running and keeps its data.", "Remove pairing", async () =>
            {
                await App.UnpairAsync();
                App.Show(new AgentPage(App));
            })));
    }
}

public sealed class PairSheet(MainViewModel app) : Page(app, "Pair an agent")
{
    private readonly FieldBlock _address = new("Agent address", placeholder: "192.168.1.10");
    private readonly FieldBlock _code = new("Pairing code", placeholder: "ABCD EFGH");
    private string? _fingerprint;

    protected override IEnumerable<Block> Build()
    {
        if (_fingerprint is null)
        {
            yield return new ParagraphBlock("On the computer with the agent, run \"NetworkScanner.Agent pair\". It shows an address, a pairing code and a check code.");
            yield return _address;
            yield return new ButtonBlock("Continue", DoAsync(async () =>
            {
                try
                {
                    _fingerprint = await RemoteBackend.ReadFingerprintAsync(_address.Value, CancellationToken.None);
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
                {
                    throw new InvalidOperationException("No agent answers at this address.", e);
                }

                Refresh();
            }), ButtonKind.Primary);
            yield break;
        }

        yield return new ParagraphBlock("Compare this check code with the one on the agent. If it differs, someone may be between you and the agent. Then stop here.");
        yield return new FiguresBlock { Value = RemoteBackend.CheckCode(_fingerprint), Caption = "Check code" };
        yield return _code;
        yield return new ButtonBlock("Codes match, pair", DoAsync(async () =>
        {
            var agent = await RemoteBackend.PairAsync(_address.Value, _fingerprint, _code.Value, $"App on {App.PlatformName}", CancellationToken.None);
            await App.PairAsync(agent);
            App.CloseSheet();
            App.ShowToast("Agent paired.");
            App.Show(new AgentPage(App));
        }), ButtonKind.Primary);
        yield return Plain("They differ, cancel", App.CloseSheet);
    }
}

public sealed class NetworkPage(MainViewModel app) : Page(app, "Network")
{
    protected override IEnumerable<Block> Build()
    {
        var networks = App.Platform.GetNetworks();
        if (networks.Count == 0)
        {
            yield return new ParagraphBlock("This device is not connected to a network.");
        }

        foreach (var block in Options(App, [.. networks, .. App.RemoteNetworks], Do, Refresh))
        {
            yield return block;
        }

        yield return new ButtonBlock("Add a network", Do(() => App.ShowSheet(new AddNetworkSheet(App))), ButtonKind.Normal, "plus");
        if (App.Agent is not null)
        {
            yield return new NoteBlock("info", "The device list comes from the agent, which watches its own network. Remove the agent to search other networks from here.");
        }

        if (App.Network is { Remote: true } remote)
        {
            yield return new FactsBlock([new("Addresses", $"{remote.Subnet}, {remote.Subnet.HostCount} hosts"), new("Reached", "Through your router or VPN")]);
            yield return new ParagraphBlock(
                "MAC addresses, vendors and some names stay in their own network and cannot be shown here.", true);
            yield return new ButtonBlock("Remove this network", Do(() => App.ShowSheet(new ConfirmSheet(App, $"Remove {remote.Interface}?",
                "Its devices, with their names and notes, are deleted from this app.", "Remove", async () =>
                {
                    await App.RemoveRemoteNetworkAsync(remote);
                    Refresh();
                }))), ButtonKind.Danger);
        }
        else if (App.Network is { } network)
        {
            yield return new FactsBlock(
            [
                new("Addresses", $"{network.Subnet}, {network.Subnet.HostCount} hosts"), new("Router", network.Gateway?.ToString() ?? "None"),
                new("This device", network.Address.ToString()),
            ]);
        }
    }

    public static IEnumerable<Block> Options(MainViewModel app, IReadOnlyList<LocalNetwork> networks,
        Func<Action, CommunityToolkit.Mvvm.Input.IRelayCommand> command, Action refresh)
    {
        foreach (var n in networks)
        {
            void Select()
            {
                app.SelectNetwork(n);
                refresh();
            }

            yield return new OptionBlock(n.Interface, n.Subnet + (n.Remote ? ", through router or VPN" : n.Gateway is null ? ", no router" : string.Empty), n == app.Network, command(() =>
            {
                if (n.Subnet.IsLarge)
                {
                    app.ShowSheet(new ConfirmSheet(app, "This network is large", $"{n.Subnet} has {n.Subnet.HostCount:N0} addresses. A search takes long and puts load on the network.",
                        "Use it anyway", () =>
                        {
                            Select();
                            return Task.CompletedTask;
                        }));
                }
                else
                {
                    Select();
                }
            }));
        }
    }
}

public sealed class AddNetworkSheet(MainViewModel app) : Page(app, "Add a network")
{
    private readonly FieldBlock _addresses = new("Addresses", string.Empty, "10.0.20.0/24");
    private readonly FieldBlock _name = new("Name", string.Empty, "For example Office");

    protected override IEnumerable<Block> Build()
    {
        yield return new ParagraphBlock("For a VLAN, or a network that is connected by VPN. This device must be able to reach it.");
        yield return _addresses;
        yield return _name;
        yield return new NoteBlock("warn", "Add only networks you own or are permitted to test.");
        yield return new ButtonBlock("Add", Do(() =>
        {
            try
            {
                var added = App.AddRemoteNetwork(_name.Value, _addresses.Value);
                App.CloseSheet();
                App.SelectNetwork(added);
                App.ShowToast($"{added.Interface} added. Tap Find devices to search it.");
            }
            catch (InvalidOperationException e)
            {
                App.ShowError(e);
            }
        }), ButtonKind.Primary);
    }
}

public sealed class ScanningPage(MainViewModel app) : Page(app, "Scanning")
{
    protected override IEnumerable<Block> Build()
    {
        var options = App.Local.Options;
        yield return Toggle("Look up names and services", "mDNS, UPnP, ONVIF, NetBIOS, SNMP and a few ports", options.Names, v => App.SetOptions(App.Local.Options with { Names = v }));
        yield return Toggle("Find IPv6 addresses", "By multicast", options.Ipv6, v => App.SetOptions(App.Local.Options with { Ipv6 = v }));
        yield return new FactsBlock([new("Connections", $"Up to {App.Platform.MaxConnections} at once"), new("Port scan", "TCP connect"), new("SYN scan", "Not available yet")]);
        yield return new ButtonBlock("Update vendor list", DoAsync(async () =>
        {
            var count = await Task.Run(App.UpdateVendorsAsync);
            App.ShowToast($"{count:N0} vendors loaded.");
        }));
        yield return new ParagraphBlock("Downloads about 4 MB from the IEEE. The app also has a built-in list.", true);
    }
}

public sealed class ExportPage(MainViewModel app) : Page(app, "Export")
{
    private string _format = "CSV";

    /// <summary>Set by the view: asks for a place and writes the file. Returns false if the user cancelled.</summary>
    public static Func<string, byte[], Task<bool>>? SaveFile { get; set; }

    protected override IEnumerable<Block> Build()
    {
        yield return Option("CSV", "For spreadsheets");
        yield return Option("JSON", "For other programs, with all details");
        yield return Option("PDF", "A report to print or send");
        yield return new NoteBlock("info", $"Contains names, addresses and open ports of {App.Devices.Count} devices. Share it with care.");
    }

    protected override IEnumerable<ButtonBlock> BuildDock() => [new($"Export {_format}", DoAsync(async () =>
    {
        var devices = App.Devices.OrderBy(DeviceText.Order).ToList();
        var network = App.Network?.Subnet.ToString() ?? string.Empty;
        var content = await Task.Run(() => _format switch
        {
            "PDF" => PdfReport.Create(devices, network),
            "JSON" => Encoding.UTF8.GetBytes(Export.ToJson(devices)),

            // The mark at the start lets Excel recognise UTF-8.
            _ => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Export.ToCsv(devices))],
        });
        if (SaveFile is not null && await SaveFile($"network-{DateTime.Now:yyyy-MM-dd}.{_format.ToLowerInvariant()}", content))
        {
            App.ShowToast("File saved.");
        }
    }), ButtonKind.Primary, "file")];

    private OptionBlock Option(string name, string detail) => new(name, detail, _format == name, Do(() =>
    {
        _format = name;
        Refresh();
    }));
}

public sealed class AboutPage(MainViewModel app) : Page(app, "About")
{
    private const string Author = "https://github.com/BeneVation";

    protected override IEnumerable<Block> Build() =>
    [
        new NoteBlock("warn", "Scan only networks you own or are permitted to test."),
        new ParagraphBlock("Devices, names and scan results stay on this device, and on your agent if you use one. Only these functions contact the internet: WHOIS, speed test, traceroute and the vendor list update."),
        new ParagraphBlock("\"Devices found\" is never a complete list. A device that answers no probe stays invisible."),
        new FactsBlock([new("Version", typeof(AboutPage).Assembly.GetName().Version?.ToString(3) ?? string.Empty), new("Platform", App.PlatformName), new("Made by", "BeneVation"), new("License", "MIT")]),
        new ButtonBlock("BeneVation on GitHub", DoAsync(async () =>
        {
            if (MainViewModel.OpenUri is null || !await MainViewModel.OpenUri(new Uri(Author)))
            {
                App.ShowToast($"No browser was found. The address is {Author}");
            }
        })),
        Plain("Show the first start again", App.RestartFirstStart),
    ];
}

public sealed class FirstStartPage(MainViewModel app) : Page(app, "See who is on your network")
{
    private int _step = 1;
    private bool _agreed;

    protected override IEnumerable<Block> Build()
    {
        switch (_step)
        {
            case 1:
                yield return new ParagraphBlock("NetworkScanner finds devices and shows their open ports.");
                yield return new OptionBlock("I own this network, or I am permitted to test it", "Scanning other networks can be illegal.", _agreed, Do(() =>
                {
                    _agreed = !_agreed;
                    Refresh();
                }));
                break;
            case 2:
                Title = "Which network?";
                yield return new ParagraphBlock("You can change this later in More, Network.");
                foreach (var block in NetworkPage.Options(App, App.Platform.GetNetworks(), Do, Refresh))
                {
                    yield return block;
                }

                break;
            default:
                Title = "Allow local network access";
                yield return new ParagraphBlock("Android may ask for permission before an app talks to devices nearby. The app needs it to find them.");
                yield return new ParagraphBlock("It does not read your messages or files.");
                break;
        }
    }

    protected override IEnumerable<ButtonBlock> BuildDock()
    {
        if (_step < (App.PlatformName == "Android" ? 3 : 2))
        {
            yield return Primary("Continue", () =>
            {
                if (_step == 1 && !_agreed)
                {
                    App.ShowToast("Confirm first that you may scan this network.");
                    return;
                }

                _step++;
                Refresh();
            });
            yield break;
        }

        yield return Plain("Not now", () => _ = App.FinishFirstStartAsync(false));
        yield return Primary("Find devices", () => _ = App.FinishFirstStartAsync(true), "scan");
    }
}
