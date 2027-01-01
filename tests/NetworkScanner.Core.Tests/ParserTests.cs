using System.Net;
using System.Text;
using System.Text.Json;
using NetworkScanner.Platform.Linux;

namespace NetworkScanner.Core.Tests;

/// <summary>Replies come from unknown devices, so every parser must survive damaged and hostile input.</summary>
public class ParserTests
{
    [Fact]
    public void Reads_the_neighbour_table_of_the_kernel()
    {
        static byte[] Message(ushort type, ushort state, byte[] address, byte[] mac)
        {
            byte[] body = [2, 0, 0, 0, 3, 0, 0, 0, (byte)state, 0, 0, 1,
                (byte)(4 + address.Length), 0, 1, 0, .. address,
                (byte)(4 + mac.Length), 0, 2, 0, .. mac, .. new byte[(4 - (mac.Length % 4)) % 4]];
            return [(byte)(16 + body.Length), 0, 0, 0, (byte)type, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, .. body];
        }

        byte[] mac = [0x00, 0x11, 0x32, 0xA8, 0x19, 0xC4];
        byte[] data =
        [
            .. Message(28, 0x02, [10, 0, 0, 5], mac), .. Message(28, 0x04, [10, 0, 0, 6], mac), .. Message(28, 0x20, [10, 0, 0, 7], mac),
            .. Message(28, 0x02, [10, 0, 0, 8], new byte[6]),
        ];
        var result = new List<NeighbourEntry>();
        Assert.False(NetlinkNeighbours.Parse(data, result));
        Assert.Equal(["10.0.0.5 00:11:32:A8:19:C4 True", "10.0.0.6 00:11:32:A8:19:C4 False"], result.Select(n => $"{n.Address} {n.Mac} {n.Confirmed}"));
        Assert.True(NetlinkNeighbours.Parse([20, 0, 0, 0, 3, 0, 2, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], result));
        Assert.Null(NetlinkNeighbours.Parse([20, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 243, 255, 255, 255], result));

        // Broken messages must neither crash nor loop.
        for (var i = 0; i < data.Length; i++)
        {
            NetlinkNeighbours.Parse(data.AsSpan(0, i), []);
            var broken = data.ToArray();
            broken[i] ^= 0xFF;
            NetlinkNeighbours.Parse(broken, []);
        }
    }

    private static byte[] NetBiosReply()
    {
        var reply = new byte[56];
        return [.. reply, 2, .. Encoding.ASCII.GetBytes("HOMEGROUP      "), 0, 0x84, 0, .. Encoding.ASCII.GetBytes("OFFICE-PC      "), 0, 0x04, 0];
    }

    private static byte[] SnmpReply(string text) =>
        [0x30, 0x40, 2, 1, 1, 0x30, 0, 6, 8, 0x2B, 6, 1, 2, 1, 1, 1, 0, 4, (byte)text.Length, .. Encoding.ASCII.GetBytes(text)];

    [Fact]
    public void Reads_the_computer_name_and_skips_the_group() => Assert.Equal("OFFICE-PC", Protocols.ParseNetBios(NetBiosReply()));

    [Fact]
    public void Reads_the_snmp_description() => Assert.Equal("Brother NC-8800h", Protocols.ParseSnmp(SnmpReply("Brother NC-8800h")));

    [Fact]
    public void Survives_damaged_packets()
    {
        var random = new Random(7);
        foreach (var original in new[] { NetBiosReply(), SnmpReply("Something") })
        {
            for (var length = 0; length <= original.Length; length++)
            {
                _ = Protocols.ParseNetBios(original.AsSpan(0, length));
                _ = Protocols.ParseSnmp(original.AsSpan(0, length));
            }

            for (var i = 0; i < 20_000; i++)
            {
                var copy = original.ToArray();
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
                _ = Protocols.ParseNetBios(copy);
                _ = Protocols.ParseSnmp(copy);
            }
        }
    }

    [Fact]
    public void Reads_a_upnp_description()
    {
        var device = Protocols.ParseDescription("""
            <?xml version="1.0"?><root xmlns="urn:schemas-upnp-org:device-1-0"><device>
            <deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType><friendlyName>Living room TV</friendlyName>
            <manufacturer>Samsung</manufacturer><modelName>QE55</modelName><UDN>uuid:1234</UDN></device></root>
            """);
        Assert.Equal(new UpnpDevice("uuid:1234", "urn:schemas-upnp-org:device:MediaRenderer:1", "Living room TV", "Samsung QE55"), device);
    }

    [Theory]
    [InlineData("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><root><device><friendlyName>&e;</friendlyName></device></root>")]
    [InlineData("<root><device>")]
    [InlineData("not xml")]
    [InlineData("")]
    public void Refuses_dangerous_or_broken_xml(string xml) => Assert.Null(Protocols.ParseDescription(xml));

    [Theory]
    [InlineData("http://192.168.1.50:8080/d.xml", true)]
    [InlineData("http://192.168.1.1/admin?reboot=1", false)]
    [InlineData("http://example.com/d.xml", false)]
    [InlineData("file:///etc/passwd", false)]
    public void Follows_only_links_to_the_sender(string location, bool allowed)
    {
        var uri = Protocols.ReadLocation($"HTTP/1.1 200 OK\r\nLOCATION: {location}\r\n\r\n", IPAddress.Parse("192.168.1.50"));
        Assert.Equal(allowed, uri is not null);
    }

    [Theory]
    [InlineData("Tele\u0007vision\u202E\r\n  2", "Tele vision 2")]
    [InlineData("   ", null)]
    [InlineData("Büro 📷", "Büro 📷")]
    public void Cleans_text_from_the_network(string text, string? expected) => Assert.Equal(expected, Registry.Clean(text));

    [Fact]
    public void Cuts_long_text() => Assert.InRange(Registry.Clean(new string('x', 10_000))!.Length, 1, 121);

    [Fact]
    public void Describes_a_web_page()
    {
        var (banner, login) = PortScanner.DescribeHttp(
            "HTTP/1.1 200 OK\r\nServer: nginx\r\n\r\n<html><title>Admin &amp; more</title><input type=\"password\"></html>");
        Assert.Equal("Admin & more, nginx", banner);
        Assert.True(login);
    }

    [Fact]
    public void Reads_the_linux_arp_table()
    {
        var table = LinuxPlatform.Parse(
        [
            "IP address       HW type     Flags       HW address            Mask     Device",
            "192.168.1.1      0x1         0x2         3c:a6:2f:10:4b:01     *        eth0",
            "192.168.1.9      0x1         0x0         00:00:00:00:00:00     *        eth0",
            "172.17.0.2       0x1         0x2         02:42:ac:11:00:02     *        docker0",
        ], "eth0");
        Assert.Equal([new Neighbour(IPAddress.Parse("192.168.1.1"), "3C:A6:2F:10:4B:01")], table);
    }

    [Fact]
    public void Reads_registration_data()
    {
        using var json = JsonDocument.Parse("""
            {"ldhName":"example.com","events":[{"eventAction":"registration","eventDate":"1995-08-14T04:00:00Z"}],
             "entities":[{"roles":["registrar"],"vcardArray":["vcard",[["version",{},"text","4.0"],["fn",{},"text","Sample Registrar"]]]}],
             "nameservers":[{"ldhName":"ns1.example.com"}]}
            """);
        Assert.Equal(
            [new("Name", "example.com"), new("Registered", "14 Aug 1995"), new("Registrar", "Sample Registrar"), new("Name servers", "ns1.example.com"), new("Source", "RDAP")],
            Diagnostics.ParseRdap(json.RootElement));
    }

    [Fact]
    public void Reads_the_speed_server_list()
    {
        using var json = JsonDocument.Parse("""
            [{"name":"A","server":"https://a.example/backend","dlURL":"garbage.php","ulURL":"empty.php"},
             {"name":"B","server":"//b.example/","dlURL":"backend/garbage.php","ulURL":"backend/empty.php"},
             {"name":"C","server":"http://c.example/","dlURL":"garbage.php","ulURL":"empty.php"}]
            """);
        Assert.Equal(["https://a.example/backend/", "https://b.example/backend/"], SpeedServers.Parse(json.RootElement).Select(s => s.Address.ToString()));
    }

    [Fact]
    public void Builds_a_wake_packet()
    {
        var packet = Diagnostics.BuildWakePacket("00-11-32-a8-19-c4");
        Assert.Equal(102, packet.Length);
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x11, 0x32, 0xA8, 0x19, 0xC4], packet[..12]);
        Assert.Throws<InvalidOperationException>(() => Diagnostics.BuildWakePacket("nonsense"));
    }

    [Fact]
    public void Calculates_ping_statistics()
    {
        var s = PingStatistics.From([10, 20, null, 10]);
        Assert.Equal(new PingStatistics(4, 40.0 / 3, 10, 25), s);
        Assert.Equal(new PingStatistics(0, 0, 0, 0), PingStatistics.From([]));
    }

    [Theory]
    [InlineData(2437, 6, "2.4")]
    [InlineData(2484, 14, "2.4")]
    [InlineData(5180, 36, "5")]
    [InlineData(5955, 1, "6")]
    public void Knows_wifi_channels(int frequency, int channel, string band)
    {
        var point = new AccessPoint("x", "y", -50, frequency, false);
        Assert.Equal((channel, band), (point.Channel, point.Band));
    }

    [Fact]
    public void Knows_vendors_and_random_addresses()
    {
        Assert.Contains("Synology", Registry.Vendor("00:11:32:A8:19:C4"));
        Assert.Null(Registry.Vendor("6A:0F:B1:C2:97:3D"));
        Assert.True(MacAddress.IsRandom("6A:0F:B1:C2:97:3D"));
        Assert.False(MacAddress.IsRandom("00:11:32:A8:19:C4"));
        Assert.Equal("SSH", Registry.ServiceName(22));
    }
}
