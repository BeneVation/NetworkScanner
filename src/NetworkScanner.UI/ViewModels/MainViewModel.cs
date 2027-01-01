using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkScanner.Client;
using NetworkScanner.Core;
using NetworkScanner.Data;

namespace NetworkScanner.ViewModels;

/// <summary>What each platform entry point supplies to the shared UI.</summary>
public sealed record AppHost(IPlatform Platform, string DataFolder);

public sealed partial class Tab(string id, string title) : ObservableObject
{
    public string Id => id;

    public string Title => title;

    [ObservableProperty]
    public partial bool Selected { get; set; }

    /// <summary>Number in the badge. 0 hides it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBadge))]
    public partial int Badge { get; set; }

    public bool HasBadge => Badge > 0;
}

/// <summary>Navigation, live data and everything the pages share. All members are used on the UI thread.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const string ConsentKey = "consent";
    private const string InterfaceKey = "interface";
    private const string SubnetsKey = "subnets";
    private const string AgentKey = "agent";
    private const string ProbesKey = "probes";
    private readonly Dictionary<string, Page> _lists;
    private readonly DispatcherTimer _refresh;
    private readonly DispatcherTimer _toastTimer;
    private Action? _toastAction;
    private RemoteBackend? _remote;
    private bool _dirty;
    private CancellationTokenSource? _discoverStop;
    private CancellationTokenSource? _portStop;

    private readonly string _vendorFile;

    public MainViewModel(AppHost host)
    {
        Platform = host.Platform;
        Store = new SqliteStore(Path.Combine(host.DataFolder, "networkscanner.db"));
        Local = new ScanEngine(Platform, Store);
        Backend = Local;
        Tabs = [new("devices", "Devices"), new("tools", "Tools"), new("activity", "Activity"), new("protect", "Protect"), new("more", "More")];
        _lists = new Dictionary<string, Page>
        {
            ["devices"] = new DevicesPage(this),
            ["tools"] = new ToolsPage(this),
            ["activity"] = new ActivityPage(this),
            ["protect"] = new ProtectPage(this),
            ["more"] = new MorePage(this),
        };
        List = _lists["devices"];

        // Live updates arrive many times per second. The lists follow at a calmer pace.
        _refresh = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => RefreshIfNeeded());
        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Background, (_, _) => Toast = null);
        _toastTimer.Stop();
        Local.Changed += OnBackendChanged;
        _vendorFile = Path.Combine(host.DataFolder, "vendors.csv");
        _ = Task.Run(LoadVendors);
        LoadOptions();
        Start();
    }

    public IPlatform Platform { get; }

    public SqliteStore Store { get; }

    /// <summary>The engine on this device. The tools always use its network.</summary>
    public ScanEngine Local { get; }

    /// <summary>Where devices and activity come from.</summary>
    public IScanBackend Backend { get; private set; }

    public RemoteBackend? Agent => _remote;

    public IReadOnlyList<Tab> Tabs { get; }

    public List<Device> Devices { get; } = [];

    public List<NetEvent> Events { get; } = [];

    public LocalNetwork? Network => Local.Network;

    /// <summary>The network this device is part of, also while a remote network is selected.</summary>
    public LocalNetwork? OwnNetwork => Network is { Remote: false } own ? own : Platform.GetNetworks().FirstOrDefault();

    /// <summary>Networks behind a router or VPN that the user has added. One line each: subnet, space, name.</summary>
    public IReadOnlyList<LocalNetwork> RemoteNetworks => [.. (Store.GetSetting(SubnetsKey) ?? string.Empty)
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ', 2))
        .Where(p => p.Length == 2 && Subnet.TryParse(p[0], out _))
        .Select(p => LocalNetwork.Behind(p[1], Subnet.TryParse(p[0], out var s) ? s : default))];

    public string PlatformName => Platform.Name;

    [ObservableProperty]
    public partial Page List { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetail), nameof(ShowList))]
    public partial Page? Detail { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetail), nameof(ShowList))]
    public partial bool IsWide { get; set; }

    [ObservableProperty]
    public partial Page? Sheet { get; set; }

    [ObservableProperty]
    public partial Page? FirstStart { get; set; }

    [ObservableProperty]
    public partial string? Toast { get; set; }

    [ObservableProperty]
    public partial string? ToastButton { get; set; }

    [ObservableProperty]
    public partial JobProgress? Discovery { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PortText), nameof(PortPercent), nameof(ShowPortJob))]
    public partial JobProgress? PortJob { get; set; }

    public bool ShowPortJob => PortJob is not null;

    public string PortText => PortJob is { } job ? $"Ports: {PortPercent:F0}%, {job.Found} open" : string.Empty;

    public double PortPercent => PortJob is { Total: > 0 } job ? 100.0 * job.Done / job.Total : 0;

    public bool ShowDetail => Detail is not null;

    public bool ShowList => IsWide || Detail is null;

    /// <summary>False when the user refused the permission to use the local network.</summary>
    public bool Permitted { get; private set; } = true;

    public Device? Find(string? id) => Devices.FirstOrDefault(d => d.Id == id);

    [RelayCommand]
    public void OpenTab(Tab tab)
    {
        foreach (var t in Tabs)
        {
            t.Selected = t == tab;
        }

        List = _lists[tab.Id];
        List.Refresh();
        Show(IsWide ? DefaultDetail(tab.Id) : null);
    }

    public void OpenTab(string id) => OpenTab(Tabs.First(t => t.Id == id));

    public void Show(Page? page)
    {
        Detail?.Closed();
        Detail = page;
        page?.Refresh();
        page?.Opened();
        List.Refresh();
    }

    public void ShowSheet(Page sheet)
    {
        Sheet?.Closed();
        sheet.Refresh();
        Sheet = sheet;
        sheet.Opened();
    }

    [RelayCommand]
    public void CloseSheet()
    {
        Sheet?.Closed();
        Sheet = null;
    }

    /// <summary>Returns false when there is nothing to go back to.</summary>
    public bool GoBack()
    {
        if (Sheet is not null)
        {
            CloseSheet();
            return true;
        }

        if (Detail is not null && !IsWide && FirstStart is null)
        {
            Show(null);
            return true;
        }

        return false;
    }

    [RelayCommand]
    private void Back() => GoBack();

    partial void OnIsWideChanged(bool value)
    {
        if (value && Detail is null)
        {
            Show(DefaultDetail(Tabs.First(t => t.Selected).Id));
        }
    }

    public void ShowToast(string text, string? button = null, Action? action = null)
    {
        Toast = text;
        ToastButton = button;
        _toastAction = action;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public void ShowError(Exception e) => ShowToast(e switch
    {
        InvalidOperationException or NotSupportedException or ArgumentException or InvalidDataException => e.Message,
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized } => "The agent no longer accepts this app. Pair it again.",
        HttpRequestException { StatusCode: { } status } => $"The server refused the request (status {(int)status}).",
        HttpRequestException => "The server cannot be reached.",
        _ => $"This did not work: {e.Message}",
    });

    [RelayCommand]
    private void PressToast()
    {
        var action = _toastAction;
        Toast = null;
        action?.Invoke();
        MarkDirty();
    }

    /// <summary>Consent and permission are complete. Starts normal work.</summary>
    public async Task FinishFirstStartAsync(bool search)
    {
        Store.SetSetting(ConsentKey, "yes");
        FirstStart = null;
        RefreshNow();
        if (search)
        {
            await DiscoverAsync();
        }
    }

    public void RestartFirstStart()
    {
        FirstStart = new FirstStartPage(this);
        FirstStart.Refresh();
    }

    /// <summary>Remembers a network behind a router or VPN.</summary>
    public LocalNetwork AddRemoteNetwork(string name, string addresses)
    {
        if (!Subnet.TryParse(addresses, out var subnet) || subnet.PrefixLength < 16)
        {
            throw new InvalidOperationException("Enter a network like 10.0.20.0/24. The largest is /16.");
        }

        if (!subnet.IsPrivate)
        {
            throw new InvalidOperationException("Only private networks can be added, such as 10.x, 172.16.x or 192.168.x.");
        }

        var all = Platform.GetNetworks().Concat(RemoteNetworks).ToList();
        if (all.FirstOrDefault(n => n.Subnet == subnet) is { } same)
        {
            throw new InvalidOperationException($"{subnet} is already in the list as {same.Interface}.");
        }

        name = Registry.Clean(name) is { Length: > 0 } clean ? clean : subnet.ToString();
        if (all.Any(n => n.Interface == name))
        {
            throw new InvalidOperationException($"The name {name} is already used.");
        }

        var added = LocalNetwork.Behind(name, subnet);
        SaveRemoteNetworks([.. RemoteNetworks, added]);
        return added;
    }

    /// <summary>Removes the selected remote network with its devices.</summary>
    public async Task RemoveRemoteNetworkAsync(LocalNetwork network)
    {
        foreach (var device in await Local.GetDevicesAsync())
        {
            await Local.ForgetAsync(device.Id);
        }

        SaveRemoteNetworks([.. RemoteNetworks.Where(n => n != network)]);
        if (OwnNetwork is { } own)
        {
            SelectNetwork(own);
        }
    }

    private void SaveRemoteNetworks(IReadOnlyList<LocalNetwork> networks) =>
        Store.SetSetting(SubnetsKey, networks.Count == 0 ? null : string.Join('\n', networks.Select(n => $"{n.Subnet} {n.Interface}")));

    public void SelectNetwork(LocalNetwork network)
    {
        Store.SetSetting(InterfaceKey, network.Interface);
        Local.Open(network);
        _ = ReloadAsync();
    }

    public async Task DiscoverAsync()
    {
        if (_discoverStop is not null)
        {
            return;
        }

        Permitted = await Platform.PrepareAsync();
        if (!Permitted)
        {
            RefreshNow();
            return;
        }

        using var stop = _discoverStop = new CancellationTokenSource();
        Discovery = new JobProgress(0, 1, 0);
        RefreshNow();
        try
        {
            await Task.Run(() => Backend.DiscoverAsync(stop.Token));
            await ReloadAsync();
            ShowToast($"{Devices.Count(d => d.Online)} devices found.");
        }
        catch (OperationCanceledException)
        {
            ShowToast("Search stopped.");
        }
        catch (Exception e)
        {
            ShowError(e);
        }
        finally
        {
            _discoverStop = null;
            Discovery = null;
            RefreshNow();
        }
    }

    public void StopDiscovery() => _discoverStop?.Cancel();

    public async Task ScanPortsAsync(IReadOnlyList<Device> devices, string profile)
    {
        if (_portStop is not null)
        {
            throw new InvalidOperationException("A port scan is already running.");
        }

        using var stop = _portStop = new CancellationTokenSource();
        PortJob = new JobProgress(0, 1, 0);
        try
        {
            await Task.Run(() => Backend.ScanPortsAsync(new PortScanRequest([.. devices.Select(d => d.Id)], profile), stop.Token));
            await ReloadAsync();
        }
        catch (OperationCanceledException)
        {
            await ReloadAsync();
        }
        finally
        {
            _portStop = null;
            PortJob = null;
        }

        var ids = devices.Select(d => d.Id).ToList();
        var open = ids.Sum(i => Find(i)?.Ports.Count ?? 0);
        ShowToast($"{(stop.IsCancellationRequested ? "Stopped" : "Done")}. {open} open ports.", "View", () =>
        {
            OpenTab("devices");
            Show(ids.Count == 1 ? new DevicePage(this, ids[0], "Ports") : new ResultsPage(this, ids));
        });
    }

    /// <summary>Set by the view. Returns false if no app can open the address.</summary>
    public static Func<Uri, Task<bool>>? OpenUri { get; set; }

    /// <summary>Set by the view.</summary>
    public static Func<string, Task>? CopyText { get; set; }

    /// <summary>Opens a port in the default app for it. Without such an app, the address is copied.</summary>
    public async Task OpenPortAsync(string ip, PortResult port)
    {
        var link = PortLink.For(ip, port);
        if (link is not null && OpenUri is not null && await OpenUri(link))
        {
            return;
        }

        var address = $"{ip}:{port.Port}";
        if (CopyText is not null)
        {
            await CopyText(address);
        }

        ShowToast(link is null
            ? $"No kind of app is known for this port. {address} is copied."
            : $"No app for {link.Scheme} is installed. {address} is copied.");
    }

    [RelayCommand]
    private void StopPortScan() => _portStop?.Cancel();

    /// <summary>Changes a device and saves it, on the agent if one is paired.</summary>
    public async Task UpdateAsync(Device device, Action<Device> change)
    {
        change(device);
        await Backend.UpdateAsync(device);
        MarkDirty();
    }

    public async Task PairAsync(AgentConnection connection)
    {
        var secret = Platform.Protect(JsonSerializer.SerializeToUtf8Bytes(connection, ClientJson.Default.AgentConnection));
        Store.SetSetting(AgentKey, Convert.ToBase64String(secret));
        await ConnectAsync(connection);
    }

    public async Task UnpairAsync()
    {
        if (_remote is not { } remote)
        {
            return;
        }

        try
        {
            await remote.UnpairAsync();
        }
        catch (HttpRequestException)
        {
            // The agent may be gone. Forget it here anyway.
        }

        Store.SetSetting(AgentKey, null);
        remote.Changed -= OnBackendChanged;
        _remote = null;
        Backend = Local;
        await remote.DisposeAsync();
        await ReloadAsync();
    }

    /// <summary>Downloads the IEEE vendor list and keeps it for the next start. Returns the number of vendors.</summary>
    public async Task<int> UpdateVendorsAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 32 * 1024 * 1024 };

        // Android would send its own "Dalvik/..." here, which the IEEE server refuses with status 418.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("VendorListUpdate/1.0");
        var text = await http.GetStringAsync("https://standards-oui.ieee.org/oui/oui.csv").ConfigureAwait(false);
        var count = Registry.LoadVendorCsv(new StringReader(text));

        // Moved into place at the end, so that a half-written file is never read.
        await File.WriteAllTextAsync(_vendorFile + ".new", text).ConfigureAwait(false);
        File.Move(_vendorFile + ".new", _vendorFile, true);
        return count;
    }

    private void LoadVendors()
    {
        try
        {
            if (File.Exists(_vendorFile))
            {
                using var reader = new StreamReader(_vendorFile);
                Registry.LoadVendorCsv(reader);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The built-in list still works.
        }
    }

    public void SetOptions(DiscoveryOptions options)
    {
        Local.Options = options;
        Store.SetSetting(ProbesKey, $"{options.Names} {options.Ipv6}");
    }

    public void Dispose()
    {
        _refresh.Stop();
        _discoverStop?.Cancel();
        _portStop?.Cancel();
        Store.Dispose();
    }

    public void RefreshNow()
    {
        _dirty = false;
        Tabs.First(t => t.Id == "protect").Badge = Devices.Count(d => d.IsNew);
        List.Refresh();
        Detail?.Refresh();
    }

    public void MarkDirty() => _dirty = true;

    public async Task ReloadAsync()
    {
        try
        {
            var devices = await Backend.GetDevicesAsync();
            var events = await Backend.GetEventsAsync();
            Devices.Clear();
            Devices.AddRange(devices);
            Events.Clear();
            Events.AddRange(events);
        }
        catch (HttpRequestException e)
        {
            ShowError(e);
        }

        RefreshNow();
    }

    private void Start()
    {
        Tabs[0].Selected = true;
        try
        {
            var networks = Platform.GetNetworks().Concat(RemoteNetworks).ToList();
            var saved = Store.GetSetting(InterfaceKey);
            if ((networks.FirstOrDefault(n => n.Interface == saved) ?? networks.FirstOrDefault()) is { } network)
            {
                Local.Open(network);
            }
        }
        catch (System.Net.NetworkInformation.NetworkInformationException e)
        {
            ShowError(e);
        }

        if (Store.GetSetting(ConsentKey) is null)
        {
            RestartFirstStart();
        }

        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            if (Store.GetSetting(AgentKey) is { } saved
                && JsonSerializer.Deserialize(Platform.Unprotect(Convert.FromBase64String(saved)), ClientJson.Default.AgentConnection) is { } connection)
            {
                await ConnectAsync(connection);
                return;
            }
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
        {
            Store.SetSetting(AgentKey, null);
            ShowToast("The saved pairing cannot be read. Pair the agent again.");
        }

        await ReloadAsync();
    }

    private async Task ConnectAsync(AgentConnection connection)
    {
        _remote = new RemoteBackend(connection);
        _remote.Changed += OnBackendChanged;
        _remote.ConnectionChanged += connected => Dispatcher.UIThread.Post(() =>
        {
            if (connected)
            {
                _ = ReloadAsync();
            }
        });
        Backend = _remote;
        _remote.Listen();
        await ReloadAsync();
    }

    private void LoadOptions()
    {
        if (Store.GetSetting(ProbesKey)?.Split(' ') is [var names, var ipv6])
        {
            Local.Options = new DiscoveryOptions(names == bool.TrueString, ipv6 == bool.TrueString);
        }
    }

    private Page? DefaultDetail(string tab) => tab switch
    {
        "devices" => (Devices.FirstOrDefault(d => d.IsNew) ?? Devices.FirstOrDefault(d => d.IsGateway) ?? Devices.FirstOrDefault()) is { } d
            ? new DevicePage(this, d.Id) : null,
        "tools" => new PingPage(this),
        "activity" => new AlertsPage(this),
        "protect" => new GatewayPage(this),
        _ => new AgentPage(this),
    };

    private void OnBackendChanged(BackendMessage message) => Dispatcher.UIThread.Post(() =>
    {
        if (message.Device is { } device)
        {
            var index = Devices.FindIndex(d => d.Id == device.Id);
            if (index < 0)
            {
                Devices.Add(device);
            }
            else
            {
                Devices[index] = device;
            }
        }

        if (message.Removed is { } id)
        {
            Devices.RemoveAll(d => d.Id == id);
        }

        if (message.Event is { } e && Events.All(x => x.Id != e.Id))
        {
            Events.Insert(0, e);
        }

        if (message.Discovery is { Total: > 0 } discovery && _discoverStop is not null)
        {
            Discovery = discovery;
        }

        if (message.Ports is { Total: > 0 } ports && _portStop is not null)
        {
            PortJob = ports;
        }

        MarkDirty();
    });

    private void RefreshIfNeeded()
    {
        if (_dirty)
        {
            RefreshNow();
        }
    }
}
