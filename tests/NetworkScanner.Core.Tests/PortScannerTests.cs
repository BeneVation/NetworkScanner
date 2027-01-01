using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetworkScanner.Core.Tests;

public class PortScannerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Finds_open_ports_and_reads_what_they_say()
    {
        using var web = Serve("", "HTTP/1.1 200 OK\r\nServer: test\r\nConnection: close\r\n\r\n<title>Hello</title>");
        using var ssh = Serve("SSH-2.0-Test_1.0\r\n", "");
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        int[] ports = [Port(web), Port(ssh), Port(closed)];
        closed.Stop();

        var found = new List<int>();
        var result = await PortScanner.ScanAsync(IPAddress.Loopback, ports, 10, p =>
        {
            lock (found)
            {
                found.Add(p.Port);
            }
        }, cancellationToken: Token);

        Assert.True(result.Complete);
        Assert.Equal((2, 1, 0), (result.Open.Count, result.Closed, result.Filtered));
        Assert.Equal(ports[..2].Order(), found.Order());
        Assert.Equal("Hello, test", result.Open.Single(p => p.Port == ports[0]).Banner);
        Assert.Equal(("SSH", "SSH-2.0-Test_1.0"), result.Open.Where(p => p.Port == ports[1]).Select(p => (p.Service, p.Banner)).Single());
    }

    [Fact]
    public async Task Keeps_partial_results_when_cancelled()
    {
        using var web = Serve("hello\n", "");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var ports = new[] { Port(web) }.Concat(Enumerable.Range(1, 60_000)).ToList();
        var result = await PortScanner.ScanAsync(IPAddress.Loopback, ports, 4, _ => stop.Cancel(), cancellationToken: stop.Token);
        Assert.False(result.Complete);
        Assert.Contains(result.Open, p => p.Port == Port(web));
    }

    [Theory]
    [InlineData(80, "HTTP", "", "http://10.0.0.5/")]
    [InlineData(443, "HTTPS", "TLS 1.3", "https://10.0.0.5/")]
    [InlineData(5000, "HTTP", "Admin page", "http://10.0.0.5:5000/")]
    [InlineData(12345, "Unknown", "TLS 1.2, certificate nas", "https://10.0.0.5:12345/")]
    [InlineData(2222, "SSH", "SSH-2.0", "ssh://10.0.0.5:2222/")]
    [InlineData(445, "SMB", "", "smb://10.0.0.5/")]
    [InlineData(3389, "Remote desktop", "", "rdp://10.0.0.5:3389/")]
    [InlineData(993, "IMAPS", "TLS 1.3", null)]
    [InlineData(3306, "MySQL", "", null)]
    public void Knows_what_opens_a_port(int port, string service, string banner, string? expected) =>
        Assert.Equal(expected, PortLink.For("10.0.0.5", new PortResult(port, service, banner, false))?.AbsoluteUri);

    [Theory]
    [InlineData("22, 80,8000-8002", new[] { 22, 80, 8000, 8001, 8002 })]
    [InlineData("65535", new[] { 65535 })]
    public void Reads_port_lists(string text, int[] expected)
    {
        Assert.True(PortProfile.TryParse(text, out var profile));
        Assert.Equal(expected, profile.Ports);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("90-80")]
    [InlineData("1-2-3")]
    [InlineData("-5")]
    [InlineData("80,,90")]
    [InlineData("http")]
    public void Refuses_bad_port_lists(string text) => Assert.Null(PortProfile.Find(text));

    [Fact]
    public void Profiles_have_the_documented_size()
    {
        Assert.InRange(PortProfile.Quick.Ports.Count, 95, 140);
        Assert.Equal(65535, PortProfile.Full.Ports.Count);
        Assert.Equal(PortProfile.Quick.Ports.Count, PortProfile.Quick.Ports.Distinct().Count());
    }

    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>A server that speaks first if it has a greeting, and otherwise answers a request.</summary>
    private static TcpListener Serve(string greeting, string answer)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync();
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            try
                            {
                                var stream = client.GetStream();
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(greeting));
                                if (await stream.ReadAsync(new byte[1000]) > 0)
                                {
                                    await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
                                }
                            }
                            catch (IOException)
                            {
                            }
                        }
                    });
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
            }
        });
        return listener;
    }
}
