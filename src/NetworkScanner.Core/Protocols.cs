using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetworkScanner.Core;

public sealed record UpnpDevice(string? Id, string? Type, string? Name, string? Model);

/// <summary>Name and service queries. All replies are untrusted: sizes are limited and errors mean "no answer".</summary>
public static class Protocols
{
    private const int MaxReply = 9000;
    private const int MaxDescription = 256 * 1024;
    private static readonly IPAddress MdnsGroup = IPAddress.Parse("224.0.0.251");
    private static readonly IPAddress SsdpGroup = IPAddress.Parse("239.255.255.250");

    private static readonly string[] CommonServices =
    [
        "_googlecast._tcp.local", "_airplay._tcp.local", "_raop._tcp.local", "_ipp._tcp.local", "_printer._tcp.local",
        "_hap._tcp.local", "_hue._tcp.local", "_sonos._tcp.local", "_spotify-connect._tcp.local", "_smb._tcp.local",
        "_workstation._tcp.local", "_androidtvremote2._tcp.local", "_device-info._tcp.local", "_ssh._tcp.local",
        "_companion-link._tcp.local", "_matter._tcp.local", "_shelly._tcp.local", "_esphomelib._tcp.local",
    ];

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(2),
    })
    {
        Timeout = TimeSpan.FromSeconds(4),
        MaxResponseContentBufferSize = MaxDescription,
    };

    /// <summary>Asks for all advertised services and reports every record with its sender.</summary>
    public static async Task ListenMdnsAsync(
        LocalNetwork network, TimeSpan duration, Action<IPAddress, IReadOnlyList<DnsRecord>> onAnswer, CancellationToken cancellationToken)
    {
        using var socket = OpenMulticast(network);
        var target = new IPEndPoint(MdnsGroup, 5353);
        var asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task AskAsync(string service)
        {
            if (asked.Count < 80 && asked.Add(service))
            {
                await socket.SendToAsync(DnsMessage.BuildPtrQuery(service), target, cancellationToken).ConfigureAwait(false);
            }
        }

        await AskAsync("_services._dns-sd._udp.local").ConfigureAwait(false);
        foreach (var service in CommonServices)
        {
            await AskAsync(service).ConfigureAwait(false);
        }

        await ReceiveAsync(socket, duration, async (from, data) =>
        {
            var records = DnsMessage.Read(data.Span);
            if (records.Count == 0)
            {
                return;
            }

            onAnswer(from, records);
            foreach (var found in records.Where(r => r.Type == DnsMessage.TypePtr && r.Name.StartsWith("_services.", StringComparison.OrdinalIgnoreCase)))
            {
                await AskAsync(found.Data).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public static void ApplyMdns(HostObservation host, IReadOnlyList<DnsRecord> records)
    {
        foreach (var record in records)
        {
            switch (record.Type)
            {
                case DnsMessage.TypePtr when record.Name.StartsWith("_services.", StringComparison.OrdinalIgnoreCase):
                    AddService(host, record.Data);
                    break;
                case DnsMessage.TypePtr when record.Name.StartsWith('_'):
                    AddService(host, record.Name);
                    var split = record.Data.IndexOf("._", StringComparison.Ordinal);

                    // AirPlay audio puts the MAC address in front of the name.
                    var name = split > 0 ? record.Data[..split].Split('@')[^1] : null;
                    if (name is not null && !LooksLikeId(name))
                    {
                        host.MdnsName ??= Registry.Clean(name);
                    }

                    break;
                case DnsMessage.TypeTxt:
                    foreach (var pair in record.Data.Split('\n'))
                    {
                        if (pair.StartsWith("fn=", StringComparison.Ordinal))
                        {
                            host.MdnsName = Registry.Clean(pair[3..]);
                        }
                        else if (pair.StartsWith("md=", StringComparison.Ordinal) || pair.StartsWith("model=", StringComparison.Ordinal))
                        {
                            host.UpnpModel ??= Registry.Clean(pair[(pair.IndexOf('=') + 1)..]);
                        }
                    }

                    break;
                case DnsMessage.TypeA when record.Data == host.Address.ToString():
                    host.HostName ??= Registry.Clean(record.Name);
                    break;
                case DnsMessage.TypeAaaa when host.Ipv6.Count < 10:
                    host.Ipv6.Add(record.Data);
                    break;
            }
        }
    }

    /// <summary>Searches for UPnP devices. Reports the sender and the address of its description.</summary>
    public static async Task SearchUpnpAsync(
        LocalNetwork network, TimeSpan duration, Action<IPAddress, Uri> onFound, CancellationToken cancellationToken)
    {
        using var socket = OpenMulticast(network);
        var request = Encoding.ASCII.GetBytes(
            "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: upnp:rootdevice\r\n\r\n");
        for (var i = 0; i < 2; i++)
        {
            await socket.SendToAsync(request, new IPEndPoint(SsdpGroup, 1900), cancellationToken).ConfigureAwait(false);
        }

        await ReceiveAsync(socket, duration, (from, data) =>
        {
            if (ReadLocation(Encoding.UTF8.GetString(data.Span), from) is { } location)
            {
                onFound(from, location);
            }

            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns the LOCATION header, but only if it points back at the sender.</summary>
    internal static Uri? ReadLocation(string reply, IPAddress from)
    {
        var line = reply.Split('\n').FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
        return line is not null
            && Uri.TryCreate(line[9..].Trim(), UriKind.Absolute, out var uri)
            && uri.Scheme == "http"
            && IPAddress.TryParse(uri.Host, out var host)
            && host.Equals(from)
                ? uri
                : null;
    }

    public static async Task<UpnpDevice?> ReadDescriptionAsync(Uri location, CancellationToken cancellationToken)
    {
        try
        {
            return ParseDescription(await Http.GetStringAsync(location, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static UpnpDevice? ParseDescription(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxDescription,
            });
            var device = XDocument.Load(reader).Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
            string? Value(string name) => Registry.Clean(device?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value);
            return device is null
                ? null
                : new UpnpDevice(
                    Value("UDN"), Value("deviceType"), Value("friendlyName"), Registry.Clean($"{Value("manufacturer")} {Value("modelName")}"));
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Finds cameras that support ONVIF.</summary>
    public static async Task SearchOnvifAsync(
        LocalNetwork network, TimeSpan duration, Action<IPAddress> onFound, CancellationToken cancellationToken)
    {
        using var socket = OpenMulticast(network);
        var probe = "<?xml version=\"1.0\"?><e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" "
            + "xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" "
            + "xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\"><e:Header><w:MessageID>uuid:" + Guid.NewGuid()
            + "</w:MessageID><w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>"
            + "<w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header>"
            + "<e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body></e:Envelope>";
        await socket.SendToAsync(Encoding.UTF8.GetBytes(probe), new IPEndPoint(SsdpGroup, 3702), cancellationToken).ConfigureAwait(false);
        await ReceiveAsync(socket, duration, (from, data) =>
        {
            if (Encoding.UTF8.GetString(data.Span).Contains("NetworkVideoTransmitter", StringComparison.Ordinal))
            {
                onFound(from);
            }

            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<string?> QueryNetBiosAsync(IPAddress address, CancellationToken cancellationToken)
    {
        // Node status request for the name "*".
        byte[] request =
        [
            0x4E, 0x53, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 32, (byte)'C', (byte)'K',
            .. Enumerable.Repeat((byte)'A', 30), 0, 0, 0x21, 0, 1,
        ];
        var reply = await ExchangeAsync(address, 137, request, cancellationToken).ConfigureAwait(false);
        return reply is null ? null : ParseNetBios(reply);
    }

    internal static string? ParseNetBios(ReadOnlySpan<byte> reply)
    {
        const int countOffset = 56;
        if (reply.Length <= countOffset)
        {
            return null;
        }

        for (var i = 0; i < reply[countOffset]; i++)
        {
            var offset = countOffset + 1 + (i * 18);
            if (offset + 18 > reply.Length)
            {
                break;
            }

            // Suffix 0 without the group flag is the computer name.
            if (reply[offset + 15] == 0 && (reply[offset + 16] & 0x80) == 0)
            {
                return Registry.Clean(Encoding.ASCII.GetString(reply.Slice(offset, 15)));
            }
        }

        return null;
    }

    /// <summary>Reads sysDescr with the read-only community "public".</summary>
    public static async Task<string?> QuerySnmpAsync(IPAddress address, CancellationToken cancellationToken)
    {
        byte[] request =
        [
            0x30, 41, 2, 1, 1, 4, 6, .. "public"u8, 0xA0, 28, 2, 4, 0x4E, 0x53, 0x4E, 0x53, 2, 1, 0, 2, 1, 0,
            0x30, 14, 0x30, 12, 6, 8, 0x2B, 6, 1, 2, 1, 1, 1, 0, 5, 0,
        ];
        var reply = await ExchangeAsync(address, 161, request, cancellationToken).ConfigureAwait(false);
        return reply is null ? null : ParseSnmp(reply);
    }

    internal static string? ParseSnmp(ReadOnlySpan<byte> reply)
    {
        ReadOnlySpan<byte> oid = [6, 8, 0x2B, 6, 1, 2, 1, 1, 1, 0];
        var start = reply.IndexOf(oid);
        if (start < 0 || start + oid.Length + 2 > reply.Length || reply[start + oid.Length] != 4)
        {
            return null;
        }

        var offset = start + oid.Length + 1;
        int length = reply[offset++];
        if ((length & 0x80) != 0)
        {
            var size = length & 0x7F;
            if (size is 0 or > 2 || offset + size > reply.Length)
            {
                return null;
            }

            length = size == 1 ? reply[offset] : BinaryPrimitives.ReadUInt16BigEndian(reply[offset..]);
            offset += size;
        }

        return offset + length <= reply.Length ? Registry.Clean(Encoding.UTF8.GetString(reply.Slice(offset, length))) : null;
    }

    private static void AddService(HostObservation host, string name)
    {
        var clean = Registry.Clean(name.Replace(".local", string.Empty, StringComparison.OrdinalIgnoreCase));
        if (clean is not null && host.Services.Count < 40)
        {
            host.Services.Add(clean);
        }
    }

    private static bool LooksLikeId(string name) =>
        name.Length >= 12 && name.All(c => char.IsAsciiHexDigit(c) || c is '-' or ':' or '_');

    private static Socket OpenMulticast(LocalNetwork network)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(network.Address, 0));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, network.Address.GetAddressBytes());
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task ReceiveAsync(
        Socket socket, TimeSpan duration, Func<IPAddress, ReadOnlyMemory<byte>, Task> onReply, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxReply];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(duration);
        while (true)
        {
            try
            {
                var received = await socket.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), limit.Token)
                    .ConfigureAwait(false);
                await onReply(((IPEndPoint)received.RemoteEndPoint).Address, buffer.AsMemory(0, received.ReceivedBytes)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
            {
                // Windows reports an earlier "port unreachable" or an oversized packet here. Keep listening.
            }
        }
    }

    private static async Task<byte[]?> ExchangeAsync(IPAddress address, int port, byte[] request, CancellationToken cancellationToken)
    {
        using var client = new UdpClient(address.AddressFamily);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            client.Connect(address, port);
            await client.SendAsync(request, limit.Token).ConfigureAwait(false);
            return (await client.ReceiveAsync(limit.Token).ConfigureAwait(false)).Buffer;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
