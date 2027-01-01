using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetworkScanner.Core;

public sealed record DiscoveryOptions(bool Names = true, bool Ipv6 = true);

/// <summary>Finds the hosts of a network. A host that answers none of the probes cannot be found.</summary>
public static class Discovery
{
    // Answered by many devices that ignore ping. A refused connection also proves that the host is alive.
    private static readonly int[] WakePorts = [443, 80, 22, 445, 62078, 8080];

    // Only used to tell the kind of device.
    private static readonly int[] TypePorts = [22, 80, 135, 443, 445, 515, 554, 631, 1400, 3389, 5000, 7000, 8001, 8008, 8554, 9100, 62078];

    /// <param name="onHost">Called as soon as a host is found, and again whenever more is known about it.</param>
    public static async Task<IReadOnlyList<HostObservation>> RunAsync(
        IPlatform platform,
        LocalNetwork network,
        DiscoveryOptions options,
        Func<IPAddress, bool> mayProbePorts,
        Action<HostObservation> onHost,
        Action<int, int> onProgress,
        CancellationToken cancellationToken)
    {
        var hosts = new ConcurrentDictionary<IPAddress, HostObservation>();
        var details = new ConcurrentBag<Task>();
        using var turns = new SemaphoreSlim(8);
        var listening = Task.CompletedTask;
        var canReadMac = platform.CanReadMac && !network.Remote;
        var patience = TimeSpan.FromMilliseconds(network.Remote ? 1500 : 1000);
        HostObservation Found(IPAddress address)
        {
            var host = hosts.GetOrAdd(address, a => new HostObservation(a));
            bool first;
            lock (host)
            {
                first = !host.Alive;
                host.Alive = true;
            }

            if (first)
            {
                onHost(host);
                details.Add(Task.Run(() => LookUpAsync(host), CancellationToken.None));
            }

            return host;
        }

        // Runs next to the sweep, so that names appear while the search goes on.
        async Task LookUpAsync(HostObservation host)
        {
            await turns.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (canReadMac && await platform.ResolveMacAsync(host.Address, cancellationToken).ConfigureAwait(false) is { } mac)
                {
                    host.Mac = mac;
                    onHost(host);
                }

                if (options.Names)
                {
                    await EnrichAsync(host, mayProbePorts(host.Address), cancellationToken).ConfigureAwait(false);
                    onHost(host);
                }
            }
            finally
            {
                turns.Release();
            }
        }

        try
        {
            await SearchAsync().ConfigureAwait(false);
        }
        finally
        {
            // Nothing may report a host after the search has ended.
            await listening.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await ((Task)Task.WhenAll(details)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        return [.. hosts.Values.OrderBy(h => Subnet.ToNumber(h.Address))];

        bool IsOther(IPAddress address) => network.Subnet.Contains(address);

        async Task SearchAsync()
        {
            if (!network.Remote)
            {
                Found(network.Address);
            }


            var descriptions = new ConcurrentDictionary<IPAddress, Uri>();
            listening = Task.WhenAll(options.Names && !network.Remote
                ?
                [
                    Quietly(() => Protocols.ListenMdnsAsync(network, TimeSpan.FromSeconds(6), (from, records) =>
                {
                    if (IsOther(from))
                    {
                        var host = Found(from);
                        lock (host)
                        {
                            Protocols.ApplyMdns(host, records);
                        }
                    }
                }, cancellationToken)),
                Quietly(() => Protocols.SearchUpnpAsync(network, TimeSpan.FromSeconds(5), (from, location) =>
                {
                    if (IsOther(from))
                    {
                        Found(from);
                        descriptions.TryAdd(from, location);
                    }
                }, cancellationToken)),
                Quietly(() => Protocols.SearchOnvifAsync(network, TimeSpan.FromSeconds(4), from =>
                {
                    if (IsOther(from))
                    {
                        Found(from).Onvif = true;
                    }
                }, cancellationToken)),
                ]
                : []);

            // 1. Sweep. Ping also makes the system ask for the MAC address of every host, even of those that ignore ping.
            var total = (int)Math.Min(int.MaxValue, network.Subnet.HostCount);
            var done = 0;
            var sweep = new ParallelOptions { MaxDegreeOfParallelism = platform.MaxConnections / 2, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(network.Subnet.Hosts(), sweep, async (address, token) =>
            {
                if (!hosts.ContainsKey(address) && await AnswersAsync(address, patience, token).ConfigureAwait(false))
                {
                    Found(address);
                }

                onProgress(Interlocked.Increment(ref done), total);
            }).ConfigureAwait(false);

            if (options.Ipv6 && !network.Remote)
            {
                await Quietly(() => PingAllIpv6Async(cancellationToken)).ConfigureAwait(false);
            }

            // 2. Hosts that only answer ARP.
            if (canReadMac)
            {
                var table = await platform.GetNeighboursAsync(network, cancellationToken).ConfigureAwait(false);
                await Parallel.ForEachAsync(
                    table.Where(n => IsOther(n.Address) && !hosts.ContainsKey(n.Address)), sweep, async (neighbour, token) =>
                    {
                        // The table may be old, so ask again.
                        if (await platform.ResolveMacAsync(neighbour.Address, token).ConfigureAwait(false) is { } mac)
                        {
                            Found(neighbour.Address).Mac = mac;
                        }
                    }).ConfigureAwait(false);

                var macs = table.Where(n => IsOther(n.Address)).ToLookup(n => n.Address, n => n.Mac);
                var ipv6 = table.Where(n => n.Address.AddressFamily == AddressFamily.InterNetworkV6 && !n.Address.IsIPv6Multicast)
                    .ToLookup(n => n.Mac, n => n.Address.ToString().Split('%')[0]);
                await Parallel.ForEachAsync(hosts.Values, sweep, async (host, token) =>
                {
                    host.Mac ??= macs[host.Address].FirstOrDefault()
                        ?? await platform.ResolveMacAsync(host.Address, token).ConfigureAwait(false);
                    lock (host)
                    {
                        host.Ipv6.UnionWith(host.Mac is null ? [] : ipv6[host.Mac].Take(10));
                    }
                }).ConfigureAwait(false);
            }

            // 3. The rest of the names and services.
            await listening.ConfigureAwait(false);
            await Task.WhenAll(details).ConfigureAwait(false);
            await Parallel.ForEachAsync(descriptions, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken },
                async (item, token) =>
                {
                    if (await Protocols.ReadDescriptionAsync(item.Value, token).ConfigureAwait(false) is { } device)
                    {
                        var host = hosts[item.Key];
                        lock (host)
                        {
                            host.UpnpId = device.Id;
                            host.UpnpType = device.Type;
                            host.UpnpName = device.Name;
                            host.UpnpModel = device.Model ?? host.UpnpModel;
                        }
                    }
                }).ConfigureAwait(false);
        }
    }

    private static async Task<bool> AnswersAsync(IPAddress address, TimeSpan patience, CancellationToken cancellationToken)
    {
        if (await PingAsync(address, (int)patience.TotalMilliseconds, cancellationToken).ConfigureAwait(false) is not null)
        {
            return true;
        }

        var checks = WakePorts.Select(p => PortScanner.CheckAsync(address, p, patience, cancellationToken)).ToList();
        while (checks.Count > 0)
        {
            var finished = await Task.WhenAny(checks).ConfigureAwait(false);
            checks.Remove(finished);
            try
            {
                if (await finished.ConfigureAwait(false) != PortState.Filtered)
                {
                    return true;
                }
            }
            catch (SocketException)
            {
                // Counts as no answer.
            }
        }

        return false;
    }

    /// <summary>Round trip time in milliseconds, or null when there is no answer.</summary>
    public static async Task<double?> PingAsync(IPAddress address, int timeout, CancellationToken cancellationToken)
    {
        using var ping = new Ping();
        try
        {
            var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(timeout), cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return reply.Status == IPStatus.Success ? reply.RoundtripTime : null;
        }
        catch (PingException)
        {
            return null;
        }
    }

    private static async Task PingAllIpv6Async(CancellationToken cancellationToken)
    {
        var scopes = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv6)
                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => (long)n.GetIPProperties().GetIPv6Properties().Index);
        await Task.WhenAll(scopes.Select(s => PingAsync(new IPAddress(IPAddress.Parse("ff02::1").GetAddressBytes(), s), 1000, cancellationToken)))
            .ConfigureAwait(false);
    }

    private static async Task EnrichAsync(HostObservation host, bool mayProbePorts, CancellationToken cancellationToken)
    {
        var name = ReverseLookupAsync(host.Address, cancellationToken);
        var netBios = Protocols.QueryNetBiosAsync(host.Address, cancellationToken);
        var snmp = Protocols.QuerySnmpAsync(host.Address, cancellationToken);
        var ports = mayProbePorts
            ? Task.WhenAll(TypePorts.Select(async p =>
                (Port: p, State: await PortScanner.CheckAsync(host.Address, p, TimeSpan.FromSeconds(1.5), cancellationToken).ConfigureAwait(false))))
            : Task.FromResult<(int Port, PortState State)[]>([]);
        await Task.WhenAll(name, netBios, snmp, ports).ConfigureAwait(false);
        lock (host)
        {
            host.HostName = name.Result ?? host.HostName;
            host.NetBiosName = netBios.Result;
            host.SnmpDescription = snmp.Result;
            host.OpenPorts.UnionWith(ports.Result.Where(p => p.State == PortState.Open).Select(p => p.Port));
        }
    }

    private static async Task<string?> ReverseLookupAsync(IPAddress address, CancellationToken cancellationToken)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(address.ToString(), cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            return IPAddress.TryParse(entry.HostName, out _) ? null : Registry.Clean(entry.HostName);
        }
        catch (Exception e) when (e is SocketException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>A blocked multicast query must not end the whole scan.</summary>
    private static async Task Quietly(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (SocketException)
        {
        }
    }
}
