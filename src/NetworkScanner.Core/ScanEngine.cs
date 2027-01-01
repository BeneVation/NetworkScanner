using System.Net;

namespace NetworkScanner.Core;

/// <summary>Scans, stores devices and reports changes. Used by the app and by the agent.</summary>
public sealed class ScanEngine(IPlatform platform, IStore store) : IScanBackend
{
    /// <summary>Sleeping phones often stop answering, so one missed scan does not mean offline.</summary>
    public const int MissesUntilOffline = 4;

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _discovery = new(1, 1);
    private readonly SemaphoreSlim _portScan = new(1, 1);
    private List<Device> _devices = [];
    private bool _firstScan;

    public event Action<BackendMessage>? Changed;

    public LocalNetwork? Network { get; private set; }

    /// <summary>
    /// Starts the ID of a device that has answered but is not identified yet. It is shown, never stored, and is
    /// replaced during the same search.
    /// </summary>
    public const string PendingPrefix = "pending-";

    public string NetworkId { get; private set; } = string.Empty;

    public DiscoveryOptions Options { get; set; } = new();

    /// <summary>
    /// A manual scan marks missing devices at once. The agent scans all the time and waits for
    /// <see cref="MissesUntilOffline"/> misses.
    /// </summary>
    public bool Continuous { get; set; }

    /// <summary>Whether coming and going of devices that belong to a person is recorded. Off by default.</summary>
    public bool LogPresence { get; set; }

    public bool CanReadMac => platform.CanReadMac;

    public IPlatform Platform => platform;

    public IStore Store => store;

    /// <summary>Selects a network and loads what is known about it.</summary>
    public void Open(LocalNetwork network)
    {
        lock (_lock)
        {
            Network = network;
            NetworkId = network.Remote ? $"{network.Subnet} remote" : $"{network.Subnet} via {network.Gateway}";
            _devices = [.. store.LoadDevices(NetworkId)];
            _firstScan = _devices.Count == 0;
        }
    }

    public Task<IReadOnlyList<Device>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<Device>>([.. _devices]);
        }
    }

    public Task<IReadOnlyList<NetEvent>> GetEventsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(store.LoadEvents(NetworkId));

    public async Task DiscoverAsync(CancellationToken cancellationToken = default)
    {
        var network = Network ?? throw new InvalidOperationException("No network is selected.");
        if (!await _discovery.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A search is already running.");
        }

        var seen = new HashSet<string>();
        var pending = new HashSet<string>();
        var assigned = new Dictionary<IPAddress, Device>();

        void Update(HostObservation host)
        {
            var device = Apply(host, network, assigned.GetValueOrDefault(host.Address));
            seen.Add(device.Id);
            if (_firstScan)
            {
                assigned[host.Address] = device;
            }

            if (pending.Remove(PendingPrefix + host.Address))
            {
                Raise(new BackendMessage(Removed: PendingPrefix + host.Address));
            }
        }

        try
        {
            var hosts = await Discovery.RunAsync(platform, network, Options, MayProbePorts, host =>
            {
                lock (_lock)
                {
                    // A host at an unknown address might turn out to be a known device that has moved.
                    if (!_firstScan && host.Mac is null && ((platform.CanReadMac && !network.Remote) || host.BestName is null) && FindByIp(host.Address) is null)
                    {
                        var id = PendingPrefix + host.Address;
                        pending.Add(id);
                        Raise(new BackendMessage(Device: new Device
                        {
                            Id = id,
                            NetworkId = NetworkId,
                            Ip = host.Address.ToString(),
                            FoundName = host.BestName,
                            Online = true,
                            LastSeen = DateTimeOffset.Now,
                        }));
                        return;
                    }

                    Update(host);
                }
            }, (done, total) => Raise(new BackendMessage(Discovery: new JobProgress(done, total, seen.Count))), cancellationToken)
                .ConfigureAwait(false);
            if (network.Remote && hosts.Count == 0)
            {
                // More likely a broken connection than a network where everything is off.
                throw new InvalidOperationException($"Nothing answered in {network.Subnet}. Check the VPN and the firewall rules.");
            }

            lock (_lock)
            {
                seen.Clear();
                foreach (var host in hosts)
                {
                    Update(host);
                }

                foreach (var device in _devices.Where(d => !seen.Contains(d.Id)).ToList())
                {
                    Miss(device);
                }

                SuggestMerges();
                _firstScan = false;
            }
        }
        finally
        {
            foreach (var id in pending)
            {
                Raise(new BackendMessage(Removed: id));
            }

            _discovery.Release();
            Raise(new BackendMessage(Discovery: new JobProgress(0, 0, seen.Count)));
        }
    }

    public async Task ScanPortsAsync(PortScanRequest request, CancellationToken cancellationToken = default)
    {
        var profile = PortProfile.Find(request.Profile) ?? throw new ArgumentException("Unknown ports. Example: 22, 80, 8000-8100.");
        List<Device> targets;
        lock (_lock)
        {
            targets = [.. _devices.Where(d => request.DeviceIds.Contains(d.Id) && !d.NoScan)];
        }

        if (!await _portScan.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A port scan is already running.");
        }

        var total = targets.Count * profile.Ports.Count;
        int finished = 0, found = 0;
        var lastReport = 0L;
        try
        {
            foreach (var device in targets)
            {
                var before = finished;
                lock (_lock)
                {
                    device.Ports = [];
                    device.PortProfile = profile.Name;
                    device.PortsScannedAt = null;
                }

                var result = await PortScanner.ScanAsync(IPAddress.Parse(device.Ip), profile.Ports, platform.MaxConnections, port =>
                {
                    Interlocked.Increment(ref found);
                    lock (_lock)
                    {
                        device.Ports = [.. device.Ports.Append(port).OrderBy(p => p.Port)];
                    }

                    Raise(new BackendMessage(Device: device));
                }, done =>
                {
                    var now = Environment.TickCount64;
                    if (now - Interlocked.Read(ref lastReport) > 100)
                    {
                        Interlocked.Exchange(ref lastReport, now);
                        Raise(new BackendMessage(Ports: new JobProgress(before + done, total, found)));
                    }
                }, cancellationToken).ConfigureAwait(false);

                lock (_lock)
                {
                    device.Ports = [.. result.Open];
                    device.PortsClosed = result.Closed;
                    device.PortsFiltered = result.Filtered;
                    device.PortsScannedAt = DateTimeOffset.Now;
                    device.PortProfile = result.Complete ? profile.Name : profile.Name + ", stopped early";
                    store.Save(device);
                }

                Raise(new BackendMessage(Device: device));
                Log(EventKinds.Action, $"Ports of {device.Name} scanned", $"{result.Open.Count} open, {device.PortProfile}", device, false);
                finished += profile.Ports.Count;
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            _portScan.Release();
            Raise(new BackendMessage(Ports: new JobProgress(0, 0, found)));
        }
    }

    public Task UpdateAsync(Device device, CancellationToken cancellationToken = default)
    {
        Device? own;
        lock (_lock)
        {
            own = _devices.FirstOrDefault(d => d.Id == device.Id);
            if (own is null)
            {
                return Task.CompletedTask;
            }

            own.CustomName = Registry.Clean(device.CustomName);
            own.CustomType = Registry.Clean(device.CustomType);
            own.Location = Registry.Clean(device.Location);
            own.Owner = Registry.Clean(device.Owner);
            own.Notes = device.Notes is { Length: > 2000 } ? device.Notes[..2000] : device.Notes;
            own.Critical = device.Critical;
            own.NoScan = device.NoScan;
            own.IsNew = device.IsNew;
            own.MaybeSameAs = device.MaybeSameAs;
            store.Save(own);
        }

        Raise(new BackendMessage(Device: own));
        return Task.CompletedTask;
    }

    public Task ForgetAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            _devices.RemoveAll(d => d.Id == deviceId);
            store.Delete(deviceId);
        }

        Raise(new BackendMessage(Removed: deviceId));
        return Task.CompletedTask;
    }

    public Task MergeAsync(string from, string into, CancellationToken cancellationToken = default)
    {
        Device? target;
        lock (_lock)
        {
            var source = _devices.FirstOrDefault(d => d.Id == from);
            target = _devices.FirstOrDefault(d => d.Id == into);
            if (source is null || target is null || source == target)
            {
                return Task.CompletedTask;
            }

            // The new entry has the current addresses, the old one has the user's data.
            target.Ip = source.Ip;
            target.Mac = source.Mac;
            target.Ipv6 = source.Ipv6;
            target.HostName = source.HostName ?? target.HostName;
            target.UpnpId = source.UpnpId ?? target.UpnpId;
            target.Online = source.Online;
            target.LastSeen = source.LastSeen;
            target.Missed = 0;
            _devices.Remove(source);
            store.Delete(source.Id);
            store.Save(target);
        }

        Raise(new BackendMessage(Removed: from));
        Raise(new BackendMessage(Device: target));
        return Task.CompletedTask;
    }

    public void Log(string kind, string title, string detail, Device? device, bool important) =>
        Raise(new BackendMessage(Event: store.AddEvent(NetworkId, kind, title, detail, device?.Id, important)));

    private Device? FindByIp(IPAddress address)
    {
        lock (_lock)
        {
            return _devices.FirstOrDefault(d => d.Ip == address.ToString());
        }
    }

    private bool MayProbePorts(IPAddress address) => FindByIp(address)?.NoScan != true;

    private Device Apply(HostObservation host, LocalNetwork network, Device? assigned)
    {
        lock (host)
        {
            var now = DateTimeOffset.Now;
            var ip = host.Address.ToString();
            var device = assigned is not null && _devices.Contains(assigned) ? assigned : DeviceMatcher.Find(_devices, host);
            var isNew = device is null;
            if (device is null)
            {
                device = new Device { NetworkId = NetworkId, Ip = ip, FirstSeen = now, IsNew = !_firstScan };
                _devices.Add(device);
            }

            var changes = new List<(string Title, string Detail, bool Important)>();
            var wasOnline = device.Online;
            device.IsGateway = host.Address.Equals(network.Gateway);
            device.IsSelf = !network.Remote && host.Address.Equals(network.Address);
            if (!isNew && device.Ip != ip)
            {
                changes.Add(("has a new address", $"{device.Ip} became {ip}", false));
            }

            if (host.Mac is not null && device.Mac is not null && host.Mac != device.Mac && !(device.RandomMac && MacAddress.IsRandom(host.Mac)))
            {
                changes.Add(("has a new MAC address", $"{device.Mac} became {host.Mac}", device.IsGateway));
            }

            device.Ip = ip;
            device.Mac = host.Mac ?? device.Mac;
            device.Vendor = Registry.Clean(Registry.Vendor(device.Mac)) ?? device.Vendor;
            device.Ipv6 = host.Ipv6.Count > 0 ? [.. host.Ipv6.Order(StringComparer.Ordinal)] : device.Ipv6;
            device.HostName = host.HostName ?? device.HostName;
            device.FoundName = host.BestName ?? device.FoundName;
            device.UpnpId = host.UpnpId ?? device.UpnpId;
            device.Description = host.UpnpModel ?? host.SnmpDescription ?? device.Description;
            device.Services = host.Services.Count > 0 ? [.. host.Services] : device.Services;
            device.Online = true;
            device.Missed = 0;
            device.LastSeen = now;

            var found = Fingerprint.Identify(device, host);
            if (found.Type is not null && (found.Confidence >= device.Confidence || device.FoundType == found.Type))
            {
                device.FoundType = found.Type;
                device.Os = found.Os ?? device.Os;
                device.Confidence = found.Confidence;
                device.Evidence = [.. found.Evidence];
            }

            store.Save(device);
            Raise(new BackendMessage(Device: device));
            if (isNew)
            {
                if (!_firstScan)
                {
                    Log(EventKinds.Joined, $"{device.Name} joined", $"New device, {ip}", device, true);
                }
            }
            else if (!wasOnline && MayLogPresence(device))
            {
                Log(EventKinds.Joined, $"{device.Name} is back", ip, device, false);
            }

            foreach (var (title, detail, important) in changes)
            {
                Log(important ? EventKinds.Warning : EventKinds.Changed, $"{device.Name} {title}", detail, device, important);
            }

            return device;
        }
    }

    private void Miss(Device device)
    {
        device.Missed++;
        if (device.Online && (!Continuous || device.Missed >= MissesUntilOffline))
        {
            device.Online = false;
            if (MayLogPresence(device))
            {
                Log(EventKinds.Left, $"{device.Name} left", $"No answer since {device.LastSeen:HH:mm}", device, device.Critical);
            }
        }

        store.Save(device);
        Raise(new BackendMessage(Device: device));
    }

    private bool MayLogPresence(Device device) => LogPresence || device.Critical || string.IsNullOrWhiteSpace(device.Owner);

    private void SuggestMerges()
    {
        foreach (var device in _devices.Where(d => d.IsNew && d.Online && d.MaybeSameAs is null && (d.RandomMac || d.Mac is null)))
        {
            var match = _devices.Where(d => d != device && !d.Online && (d.RandomMac || d.Mac is null) && d.Type == device.Type && d.Type != "Unknown")
                .Take(2).ToList();
            if (match.Count == 1)
            {
                device.MaybeSameAs = match[0].Id;
                store.Save(device);
                Raise(new BackendMessage(Device: device));
            }
        }
    }

    private void Raise(BackendMessage message) => Changed?.Invoke(message);
}

/// <summary>Finds the known device that an observation belongs to.</summary>
public static class DeviceMatcher
{
    public static Device? Find(IReadOnlyList<Device> devices, HostObservation host)
    {
        var ip = host.Address.ToString();

        // Strongest identifier first. Neither an IP nor a random MAC address is a permanent identity.
        return devices.FirstOrDefault(d => host.Mac is not null && d.Mac == host.Mac)
            ?? devices.FirstOrDefault(d => host.UpnpId is not null && d.UpnpId == host.UpnpId)
            ?? devices.FirstOrDefault(d => host.HostName is not null && d.Ip == ip && Same(d.HostName, host.HostName) && MayBeSame(d, host))
            ?? devices.FirstOrDefault(d => host.HostName is not null && Same(d.HostName, host.HostName) && MayBeSame(d, host))
            ?? devices.FirstOrDefault(d => d.Ip == ip && MayBeSame(d, host) && !NamesDiffer(d, host));
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Two different permanent MAC addresses mean two devices, except that the gateway is reported as changed.</summary>
    private static bool MayBeSame(Device device, HostObservation host) =>
        device.Mac is null || host.Mac is null || device.Mac == host.Mac || (device.IsGateway && device.Ip == host.Address.ToString())
        || (device.RandomMac && MacAddress.IsRandom(host.Mac) && Same(device.HostName, host.HostName) && host.HostName is not null);

    private static bool NamesDiffer(Device device, HostObservation host) =>
        host.Mac is null && host.HostName is not null && device.HostName is not null && !Same(device.HostName, host.HostName);
}
