using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace NetworkScanner.Core;

public sealed record PortScanResult(IReadOnlyList<PortResult> Open, int Closed, int Filtered, bool Complete);

public sealed class PortProfile
{
    public static readonly PortProfile Quick = new("Quick",
    [
        7, 9, 13, 21, 22, 23, 25, 26, 37, 53, 79, 80, 81, 88, 106, 110, 111, 113, 119, 135, 139, 143, 144, 179, 199, 389, 427, 443, 444,
        445, 465, 513, 514, 515, 543, 544, 548, 554, 587, 631, 646, 873, 990, 993, 995, 1025, 1026, 1027, 1028, 1029, 1110, 1400, 1433,
        1720, 1723, 1755, 1883, 1900, 2000, 2001, 2049, 2121, 2717, 3000, 3128, 3306, 3389, 3986, 4899, 5000, 5001, 5009, 5051, 5060, 5101,
        5190, 5357, 5432, 5631, 5666, 5800, 5900, 6000, 6001, 6379, 6646, 7000, 7070, 8000, 8001, 8008, 8009, 8080, 8081, 8123, 8443, 8554,
        8888, 9100, 9999, 10000, 27017, 32400, 32768, 49152, 49153, 49154, 49155, 49156, 49157, 62078,
    ]);

    public static readonly PortProfile Standard = new("Standard", [.. Enumerable.Range(1, 1024).Union(Quick.Ports).Order()]);

    public static readonly PortProfile Full = new("Full", [.. Enumerable.Range(1, 65535)]);

    private PortProfile(string name, IReadOnlyList<int> ports)
    {
        Name = name;
        Ports = ports;
    }

    public string Name { get; }

    public IReadOnlyList<int> Ports { get; }

    /// <summary>Reads text such as "22, 80, 8000-8100".</summary>
    public static bool TryParse(string? text, out PortProfile profile)
    {
        var ports = new SortedSet<int>();
        profile = Quick;
        foreach (var part in (text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length > 2
                || !int.TryParse(ends[0], System.Globalization.NumberStyles.None, null, out var first)
                || !int.TryParse(ends[^1], System.Globalization.NumberStyles.None, null, out var last)
                || first < 1 || last > 65535 || last < first)
            {
                return false;
            }

            ports.UnionWith(Enumerable.Range(first, last - first + 1));
        }

        profile = new PortProfile("Custom", [.. ports]);
        return true;
    }

    /// <summary>Finds a profile by name, or reads <paramref name="name"/> as a list of ports.</summary>
    public static PortProfile? Find(string? name) => name switch
    {
        "Quick" => Quick,
        "Standard" => Standard,
        "Full" => Full,
        _ => TryParse(name, out var custom) ? custom : null,
    };
}

public static class PortScanner
{
    private static readonly HashSet<int> TlsPorts = [443, 465, 636, 853, 990, 993, 995, 4443, 5001, 5061, 5986, 8443, 8883, 9443];
    private static readonly HashSet<int> PlainLoginPorts = [21, 23, 110, 143, 513, 514, 5900];

    /// <summary>Checks one port with a normal TCP connection.</summary>
    public static async Task<PortState> CheckAsync(
        IPAddress target, int port, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var socket = CreateSocket(target);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await socket.ConnectAsync(target, port, limit.Token).ConfigureAwait(false);
            return PortState.Open;
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused)
        {
            return PortState.Closed;
        }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.TimedOut or SocketError.HostUnreachable
            or SocketError.NetworkUnreachable or SocketError.HostDown or SocketError.AccessDenied)
        {
            return PortState.Filtered;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PortState.Filtered;
        }
    }

    /// <summary>
    /// Scans the ports of one host. Cancelling returns the results so far with <see cref="PortScanResult.Complete"/> false.
    /// </summary>
    public static async Task<PortScanResult> ScanAsync(
        IPAddress target,
        IReadOnlyList<int> ports,
        int connections,
        Action<PortResult>? onOpen = null,
        Action<int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var open = new List<PortResult>();
        int closed = 0, filtered = 0, done = 0;
        var timeout = new AdaptiveTimeout();
        try
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = connections, CancellationToken = cancellationToken };
            await Parallel.ForEachAsync(ports, options, async (port, token) =>
            {
                var watch = Stopwatch.StartNew();
                var state = await CheckAsync(target, port, timeout.Current, token).ConfigureAwait(false);
                if (state == PortState.Filtered && timeout.Current < AdaptiveTimeout.Longest && ports.Count <= 2000)
                {
                    // One lost packet must not hide an open port.
                    state = await CheckAsync(target, port, AdaptiveTimeout.Longest, token).ConfigureAwait(false);
                }

                if (state == PortState.Open)
                {
                    timeout.Add(watch.Elapsed);
                    var result = await IdentifyAsync(target, port, token).ConfigureAwait(false);
                    lock (open)
                    {
                        open.Add(result);
                    }

                    onOpen?.Invoke(result);
                }
                else if (state == PortState.Closed)
                {
                    timeout.Add(watch.Elapsed);
                    Interlocked.Increment(ref closed);
                }
                else
                {
                    Interlocked.Increment(ref filtered);
                }

                var checkedPorts = Interlocked.Increment(ref done);
                onProgress?.Invoke(checkedPorts);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Partial results are still useful.
        }

        lock (open)
        {
            return new PortScanResult([.. open.OrderBy(p => p.Port)], closed, filtered, done == ports.Count);
        }
    }

    /// <summary>Reads a banner, a web page title or a certificate from an open port.</summary>
    internal static async Task<PortResult> IdentifyAsync(IPAddress target, int port, CancellationToken cancellationToken)
    {
        var service = Registry.ServiceName(port);
        var banner = string.Empty;
        var plain = PlainLoginPorts.Contains(port);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            if (TlsPorts.Contains(port) && await ReadTlsAsync(target, port, limit.Token).ConfigureAwait(false) is { } tls)
            {
                return new PortResult(port, service, tls, false);
            }

            // Raw printing would put the request on paper.
            if (port is 9100 or 515)
            {
                return new PortResult(port, service, banner, false);
            }

            var text = await ReadPlainAsync(target, port, limit.Token).ConfigureAwait(false);
            if (text.StartsWith("HTTP/", StringComparison.Ordinal))
            {
                service = service.StartsWith("HTTP", StringComparison.Ordinal) || service is "Unknown" ? "HTTP" : service;
                (banner, plain) = DescribeHttp(text);
            }
            else if (text.StartsWith("SSH-", StringComparison.Ordinal))
            {
                service = "SSH";
                banner = Registry.Clean(text.Split('\n')[0]) ?? string.Empty;
            }
            else
            {
                banner = Registry.Clean(text.Split('\n')[0]) ?? string.Empty;
            }
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or AuthenticationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        return new PortResult(port, service, banner, plain);
    }

    internal static (string Banner, bool PlainLogin) DescribeHttp(string text)
    {
        var lower = text.ToLowerInvariant();
        var server = lower.IndexOf("\nserver:", StringComparison.Ordinal);
        var start = lower.IndexOf("<title", StringComparison.Ordinal);
        var parts = new List<string>();
        if (start >= 0 && (start = lower.IndexOf('>', start)) >= 0)
        {
            var end = lower.IndexOf("</title", start, StringComparison.Ordinal);
            if (end > start && Registry.Clean(WebUtility.HtmlDecode(text[(start + 1)..end])) is { } title)
            {
                parts.Add(title);
            }
        }

        if (server >= 0 && Registry.Clean(text[(server + 8)..].Split('\n')[0]) is { } name)
        {
            parts.Add(name);
        }

        var login = lower.Contains("type=\"password\"", StringComparison.Ordinal)
            || lower.Contains("type='password'", StringComparison.Ordinal)
            || lower.Contains("\nwww-authenticate: basic", StringComparison.Ordinal);
        return (string.Join(", ", parts), login);
    }

    private static async Task<string?> ReadTlsAsync(IPAddress target, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(target.AddressFamily);
        await client.ConnectAsync(target, port, cancellationToken).ConfigureAwait(false);
        X509Certificate2? certificate = null;

        // Any certificate is accepted because it is only described, and nothing secret is sent.
        using var stream = new SslStream(client.GetStream(), false, (_, c, _, _) =>
        {
            certificate = c is null ? null : X509CertificateLoader.LoadCertificate(c.GetRawCertData());
            return true;
        });
        try
        {
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = string.Empty }, cancellationToken)
                .ConfigureAwait(false);
            var name = Registry.Clean(certificate?.GetNameInfo(X509NameType.SimpleName, false));
            var version = stream.SslProtocol switch
            {
                SslProtocols.Tls13 => "TLS 1.3",
                SslProtocols.Tls12 => "TLS 1.2",
                _ => "Old TLS version",
            };
            return name is null ? version : $"{version}, certificate {name}";
        }
        catch (Exception e) when (e is AuthenticationException or IOException)
        {
            return null;
        }
        finally
        {
            certificate?.Dispose();
        }
    }

    private static async Task<string> ReadPlainAsync(IPAddress target, int port, CancellationToken cancellationToken)
    {
        using var client = new TcpClient(target.AddressFamily);
        await client.ConnectAsync(target, port, cancellationToken).ConfigureAwait(false);
        var stream = client.GetStream();
        var buffer = new byte[16 * 1024];

        // Servers such as SSH speak first. Web servers wait for a request.
        var greeting = stream.ReadAsync(buffer, cancellationToken).AsTask();
        if (await Task.WhenAny(greeting, Task.Delay(700, cancellationToken)).ConfigureAwait(false) != greeting)
        {
            await stream.WriteAsync(
                Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {target}\r\nConnection: close\r\nAccept: */*\r\n\r\n"), cancellationToken)
                .ConfigureAwait(false);
        }

        var length = await greeting.ConfigureAwait(false);
        var isHttp = length >= 5 && buffer.AsSpan(0, 5).SequenceEqual("HTTP/"u8);
        while (isHttp && length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    private static Socket CreateSocket(IPAddress target)
    {
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        if (OperatingSystem.IsWindows())
        {
            // SIO_TCP_INITIAL_RTO without retransmissions. By default Windows repeats a refused connection for about 2 s.
            const int initialRto = unchecked((int)0x98000011);
            try
            {
                socket.IOControl(initialRto, [0xFF, 0xFF, 0xFE, 0], null);
            }
            catch (SocketException)
            {
                // Older systems keep the slow default.
            }
        }

        return socket;
    }

    /// <summary>Waits longer on slow networks and shorter on fast ones.</summary>
    private sealed class AdaptiveTimeout
    {
        public static readonly TimeSpan Longest = TimeSpan.FromSeconds(3);
        private readonly Lock _lock = new();
        private double _average;
        private double _deviation;
        private int _samples;

        public TimeSpan Current
        {
            get
            {
                lock (_lock)
                {
                    return _samples < 5
                        ? Longest
                        : TimeSpan.FromMilliseconds(Math.Clamp(_average + (4 * _deviation) + 200, 500, Longest.TotalMilliseconds));
                }
            }
        }

        public void Add(TimeSpan elapsed)
        {
            lock (_lock)
            {
                var value = elapsed.TotalMilliseconds;
                _deviation = _samples == 0 ? value / 2 : (_deviation * 0.75) + (Math.Abs(value - _average) * 0.25);
                _average = _samples == 0 ? value : (_average * 0.875) + (value * 0.125);
                _samples++;
            }
        }
    }
}
