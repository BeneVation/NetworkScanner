using System.Net;
using NetworkScanner.Data;

namespace NetworkScanner.Core.Tests;

public class EngineTests
{
    private const string Mac1 = "00:11:32:A8:19:C4";
    private const string Mac2 = "3C:A6:2F:10:4B:01";

    [Fact]
    public void Matches_the_strongest_identifier_first()
    {
        var nas = new Device { Ip = "10.0.0.5", Mac = Mac1, HostName = "nas" };
        var other = new Device { Ip = "10.0.0.6", Mac = Mac2 };
        Device[] all = [other, nas];
        Assert.Same(nas, DeviceMatcher.Find(all, Seen("10.0.0.6", mac: Mac1)));
        Assert.Same(nas, DeviceMatcher.Find(all, Seen("10.0.0.9", name: "NAS")));
        Assert.Same(other, DeviceMatcher.Find(all, Seen("10.0.0.6")));
    }

    [Fact]
    public void Does_not_mix_up_devices_that_share_an_address()
    {
        var old = new Device { Ip = "10.0.0.5", Mac = Mac1 };
        Assert.Null(DeviceMatcher.Find([old], Seen("10.0.0.5", mac: Mac2)));
        Assert.Null(DeviceMatcher.Find([old], Seen("10.0.0.5", mac: "6A:0F:B1:C2:97:3D")));
        var named = new Device { Ip = "10.0.0.5", HostName = "laptop" };
        Assert.Null(DeviceMatcher.Find([named], Seen("10.0.0.5", name: "printer")));
    }

    [Fact]
    public void Follows_a_phone_with_a_new_random_address_by_its_name()
    {
        var phone = new Device { Ip = "10.0.0.7", Mac = "6A:0F:B1:C2:97:3D", HostName = "alex-phone" };
        Assert.Same(phone, DeviceMatcher.Find([phone], Seen("10.0.0.8", "DA:41:9E:66:B8:20", "alex-phone")));
    }

    [Theory]
    [InlineData("Printer", "00:80:77:6D:3B:F1", "_ipp._tcp", 9100)]
    [InlineData("Network storage", Mac1, "_smb._tcp", 445)]
    [InlineData("Phone", "6A:0F:B1:C2:97:3D", "_companion-link._tcp", 62078)]
    public void Identifies_devices(string type, string mac, string service, int port)
    {
        var host = Seen("10.0.0.5", mac);
        host.Services.Add(service);
        host.OpenPorts.Add(port);
        var found = Fingerprint.Identify(new Device { Mac = mac, Vendor = Registry.Vendor(mac) }, host);
        Assert.Equal(type, found.Type);
        Assert.InRange(found.Confidence, 50, 99);
        Assert.NotEmpty(found.Evidence);
    }

    [Fact]
    public void Says_nothing_without_clues() => Assert.Null(Fingerprint.Identify(new Device(), Seen("10.0.0.5")).Type);

    [Fact]
    public async Task Reports_a_changed_gateway_and_missing_devices()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = new SqliteStore(":memory:");
        var platform = new FakePlatform();
        var engine = new ScanEngine(platform, store) { Options = new DiscoveryOptions(false, false), Continuous = true };

        // Loopback answers ping, so .1 and .2 are "found". No other host is touched.
        var network = new LocalNetwork("test", IPAddress.Parse("127.0.0.1"), IPAddress.Parse("127.0.0.2"), 30);
        platform.Macs[network.Address] = Mac1;
        platform.Macs[network.Gateway!] = Mac2;
        engine.Open(network);
        await engine.DiscoverAsync(token);
        var devices = await engine.GetDevicesAsync(token);
        Assert.Equal(["127.0.0.1", "127.0.0.2"], devices.Select(d => d.Ip).Order());
        Assert.All(devices, d => Assert.False(d.IsNew));
        Assert.Empty(await engine.GetEventsAsync(token));

        platform.Macs[network.Gateway!] = "BC:AD:28:E3:05:9A";
        await engine.DiscoverAsync(token);
        var warning = Assert.Single(await engine.GetEventsAsync(token));
        Assert.Equal((EventKinds.Warning, true), (warning.Kind, warning.Important));

        // A device that is gone counts as offline only after several misses.
        store.Save(new Device { Id = "gone", NetworkId = engine.NetworkId, Ip = "127.0.0.99", Online = true });
        engine.Open(network);
        for (var i = 1; i <= ScanEngine.MissesUntilOffline; i++)
        {
            Assert.True((await engine.GetDevicesAsync(token)).Single(d => d.Id == "gone").Online);
            await engine.DiscoverAsync(token);
        }

        Assert.False((await engine.GetDevicesAsync(token)).Single(d => d.Id == "gone").Online);
        Assert.Contains(await engine.GetEventsAsync(token), e => e is { Kind: EventKinds.Left, DeviceId: "gone" });
    }

    [Fact]
    public async Task Keeps_what_the_user_wrote_when_devices_are_merged()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = new SqliteStore(":memory:");
        var engine = new ScanEngine(new FakePlatform(), store);
        var network = new LocalNetwork("test", IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.0.0.1"));
        engine.Open(network);
        store.Save(new Device { Id = "old", NetworkId = engine.NetworkId, Ip = "10.0.0.7", CustomName = "Alex's phone", Notes = "blue" });
        store.Save(new Device { Id = "new", NetworkId = engine.NetworkId, Ip = "10.0.0.8", Online = true });
        engine.Open(network);
        await engine.MergeAsync("new", "old", token);
        var device = Assert.Single(store.LoadDevices(engine.NetworkId));
        Assert.Equal(("old", "10.0.0.8", "Alex's phone", "blue", true), (device.Id, device.Ip, device.Name, device.Notes, device.Online));
    }

    [Fact]
    public async Task Does_not_scan_ports_of_protected_devices()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = new SqliteStore(":memory:");
        var engine = new ScanEngine(new FakePlatform(), store);
        var network = new LocalNetwork("test", IPAddress.Loopback, null);
        engine.Open(network);
        store.Save(new Device { Id = "a", NetworkId = engine.NetworkId, Ip = "127.0.0.1", NoScan = true });
        engine.Open(network);
        await engine.ScanPortsAsync(new PortScanRequest(["a"], "Quick"), token);
        Assert.Null(store.LoadDevices(engine.NetworkId).Single().PortsScannedAt);
        await Assert.ThrowsAsync<ArgumentException>(() => engine.ScanPortsAsync(new PortScanRequest(["a"], "nonsense"), token));
    }

    /// <summary>Android cannot read MAC addresses, so a host is only an address at first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shows_devices_while_the_search_runs(bool firstSearch)
    {
        var token = TestContext.Current.CancellationToken;
        using var store = new SqliteStore(":memory:");
        var network = new LocalNetwork("test", IPAddress.Loopback, null, 28);
        var engine = new ScanEngine(new FakePlatform { CanReadMac = false }, store) { Options = new DiscoveryOptions(true, false) };
        engine.Open(network);
        if (!firstSearch)
        {
            store.Save(new Device { Id = "old", NetworkId = engine.NetworkId, Ip = "127.0.0.200", HostName = "old" });
            engine.Open(network);
        }

        var shown = new Dictionary<string, string>();
        var shownDuringSweep = 0;
        engine.Changed += m =>
        {
            lock (shown)
            {
                if (m.Device is { Online: true } d)
                {
                    shown[d.Id] = d.Ip;
                }

                if (m.Removed is { } id)
                {
                    shown.Remove(id);
                }

                if (m.Discovery is { Total: > 0 } p && p.Done == p.Total)
                {
                    shownDuringSweep = shown.Values.Distinct().Count();
                }
            }
        };
        await engine.DiscoverAsync(token);

        Assert.True(shownDuringSweep >= 14, $"Only {shownDuringSweep} of 14 were shown when the sweep ended.");
        Assert.DoesNotContain(shown.Keys, id => id.StartsWith(ScanEngine.PendingPrefix, StringComparison.Ordinal));
        var online = (await engine.GetDevicesAsync(token)).Where(d => d.Online).ToList();
        Assert.Equal(online.Select(d => d.Id).Order(), shown.Keys.Order());
    }

    [Fact]
    public async Task Searches_a_network_behind_a_vpn()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = new SqliteStore(":memory:");
        Assert.True(Subnet.TryParse("127.0.1.0/29", out var subnet));
        var engine = new ScanEngine(new FakePlatform(), store);
        engine.Open(LocalNetwork.Behind("Office", subnet));
        await engine.DiscoverAsync(token);
        var devices = await engine.GetDevicesAsync(token);
        Assert.Equal(6, devices.Count(d => d.Online));
        Assert.DoesNotContain(devices, d => d.IsSelf || d.IsGateway);
    }

    [Fact]
    public async Task Keeps_devices_online_when_the_vpn_is_down()
    {
        var token = TestContext.Current.CancellationToken;
        using var store = new SqliteStore(":memory:");
        // Multicast addresses for documentation. The system itself refuses TCP connections to them. With other unused addresses,
        // a router on the way may refuse the connection, which counts as an answer.
        Assert.True(Subnet.TryParse("233.252.0.0/30", out var subnet));
        var engine = new ScanEngine(new FakePlatform(), store);
        engine.Open(LocalNetwork.Behind("Office", subnet));
        store.Save(new Device { Id = "a", NetworkId = engine.NetworkId, Ip = "233.252.0.1", Online = true });
        engine.Open(LocalNetwork.Behind("Office", subnet));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DiscoverAsync(token));
        Assert.True((await engine.GetDevicesAsync(token)).Single().Online);
        Assert.Empty(await engine.GetEventsAsync(token));
    }

    [Fact]
    public void Finds_signs_of_attacks()
    {
        var network = new LocalNetwork("test", IPAddress.Parse("10.0.0.2"), IPAddress.Parse("10.0.0.1"));
        Neighbour gateway = new(network.Gateway!, Mac1);
        Assert.True(SecurityChecks.CheckDuplicateMac(network, [gateway, new(IPAddress.Parse("10.0.0.5"), Mac2)]).Ok);
        Assert.False(SecurityChecks.CheckDuplicateMac(network, [gateway, new(IPAddress.Parse("10.0.0.5"), Mac1)]).Ok);
        Assert.Null(SecurityChecks.CheckDuplicateMac(network, []).Ok);

        AccessPoint own = new("Home", "A", -40, 2437, true), repeater = new("Home", "B", -50, 5180, false), twin = new("Home", "C", -45, 2412, false);
        Assert.Equal([twin], SecurityChecks.UnknownAccessPoints([own, repeater, twin, new("Other", "D", -45, 2412, false)], ["A", "B"]));
    }

    [Fact]
    public void Exports_safely()
    {
        var device = new Device { Ip = "10.0.0.5", CustomName = "=HYPERLINK(\"http://x\")", Notes = "a,b\nc" };
        var csv = Export.ToCsv([device]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", csv);
        Assert.Contains("\"a,b\nc\"", csv);
        Assert.Contains("10.0.0.5", Export.ToJson([device]));
        Assert.Equal("%PDF"u8.ToArray(), PdfReport.Create([device], "10.0.0.0/24")[..4]);
    }

    private static HostObservation Seen(string ip, string? mac = null, string? name = null) => new(IPAddress.Parse(ip)) { Mac = mac, HostName = name };
}
