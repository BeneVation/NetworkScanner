using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace NetworkScanner.Core;

public sealed record PingStatistics(int Sent, double Average, double Jitter, double LossPercent)
{
    /// <param name="samples">Round trip times in milliseconds; null means no answer.</param>
    public static PingStatistics From(IReadOnlyList<double?> samples)
    {
        var answers = samples.OfType<double>().ToList();
        var jitter = answers.Zip(answers.Skip(1), (a, b) => Math.Abs(a - b)).DefaultIfEmpty(0).Average();
        return new PingStatistics(
            samples.Count,
            answers.DefaultIfEmpty(0).Average(),
            jitter,
            samples.Count == 0 ? 0 : 100.0 * (samples.Count - answers.Count) / samples.Count);
    }
}

public sealed record Hop(int Number, string? Address, string? Name, double? Milliseconds);

public sealed record LookupLine(string Label, string Value);

public static class Diagnostics
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        MaxResponseContentBufferSize = 1024 * 1024,

        // Some registration servers refuse requests without a client name.
        DefaultRequestHeaders = { { "User-Agent", "NetworkScanner" }, { "Accept", "application/rdap+json, application/json" } },
    };

    public static async Task<IPAddress> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        host = host.Trim();
        if (IPAddress.TryParse(host, out var address))
        {
            return address;
        }

        try
        {
            var all = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            return all.OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).FirstOrDefault()
                ?? throw new InvalidOperationException($"No address found for {host}.");
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            throw new InvalidOperationException($"No address found for {host}.", e);
        }
    }

    public static async Task TraceAsync(IPAddress target, Action<Hop> onHop, CancellationToken cancellationToken)
    {
        const int maxHops = 30;
        for (var ttl = 1; ttl <= maxHops; ttl++)
        {
            Hop? hop = null;
            var arrived = false;
            for (var attempt = 0; attempt < 2 && hop is null; attempt++)
            {
                using var ping = new Ping();
                var watch = Stopwatch.StartNew();
                var reply = await ping.SendPingAsync(target, TimeSpan.FromSeconds(1.5), new byte[32], new PingOptions(ttl, true), cancellationToken)
                    .ConfigureAwait(false);
                var elapsed = watch.Elapsed.TotalMilliseconds;
                if (reply.Status is IPStatus.TtlExpired or IPStatus.TimeExceeded or IPStatus.Success)
                {
                    arrived = reply.Status == IPStatus.Success;
                    hop = new Hop(ttl, reply.Address.ToString(), await NameAsync(reply.Address, cancellationToken).ConfigureAwait(false),
                        reply.RoundtripTime > 0 ? reply.RoundtripTime : Math.Round(elapsed));
                }
            }

            onHop(hop ?? new Hop(ttl, null, null, null));
            if (arrived)
            {
                return;
            }
        }
    }

    /// <summary>Asks the system's DNS server for the common records of a name.</summary>
    public static async Task<IReadOnlyList<LookupLine>> LookupAsync(string name, IPAddress? server, CancellationToken cancellationToken)
    {
        name = ToAscii(name);
        var lines = new List<LookupLine>();
        var watch = Stopwatch.StartNew();
        if (server is null)
        {
            // Android does not tell apps the DNS server in .NET, so only addresses are available.
            foreach (var address in await Dns.GetHostAddressesAsync(name, cancellationToken).ConfigureAwait(false))
            {
                lines.Add(new LookupLine(address.AddressFamily == AddressFamily.InterNetwork ? "IPv4" : "IPv6", address.ToString()));
            }

            return lines;
        }

        (int Type, string Label)[] types =
        [
            (DnsMessage.TypeA, "IPv4"), (DnsMessage.TypeAaaa, "IPv6"), (DnsMessage.TypeCname, "Alias"),
            (DnsMessage.TypeMx, "Mail"), (DnsMessage.TypeNs, "Name server"), (DnsMessage.TypeTxt, "Text"),
        ];
        var replies = await Task.WhenAll(types.Select(t => QueryAsync(name, t.Type, server, cancellationToken))).ConfigureAwait(false);
        for (var i = 0; i < types.Length; i++)
        {
            lines.AddRange(replies[i].Where(r => r.Type == types[i].Type && r.Data.Length > 0).Take(12)
                .Select(r => new LookupLine(types[i].Label, Registry.Clean(r.Data) ?? string.Empty)).Distinct());
        }

        lines.Add(new LookupLine("Answered by", $"{server} in {watch.ElapsedMilliseconds} ms"));
        return lines;
    }

    public static IPAddress? SystemDnsServer() => OperatingSystem.IsAndroid()
        ? null
        : NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderBy(n => n.GetIPProperties().GatewayAddresses.Count == 0)
            .SelectMany(n => n.GetIPProperties().DnsAddresses)
            .OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork)
            .FirstOrDefault(a => !a.IsIPv6SiteLocal);

    public static async Task<IReadOnlyList<LookupLine>> ReverseAsync(string text, CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(text.Trim(), out var address))
        {
            throw new InvalidOperationException("Enter an IP address, for example 192.168.1.1.");
        }

        return [new("Address", address.ToString()), new("Name", await NameAsync(address, cancellationToken).ConfigureAwait(false) ?? "No name found")];
    }

    /// <summary>Asks the registration data service (RDAP), the successor of WHOIS.</summary>
    public static async Task<IReadOnlyList<LookupLine>> WhoisAsync(string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        var isAddress = IPAddress.TryParse(text, out _);
        var url = isAddress ? $"https://rdap.org/ip/{text}" : $"https://rdap.org/domain/{Uri.EscapeDataString(ToAscii(text))}";
        using var response = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("No registration found. Not every country's registry offers this data.");
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ParseRdap(json.RootElement);
    }

    internal static IReadOnlyList<LookupLine> ParseRdap(JsonElement root)
    {
        var lines = new List<LookupLine>();
        void Add(string label, string? value)
        {
            if (Registry.Clean(value) is { } clean)
            {
                lines.Add(new LookupLine(label, clean));
            }
        }

        string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        IEnumerable<JsonElement> Items(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

        Add("Name", Text(root, "ldhName") ?? Text(root, "name"));
        Add("From", Text(root, "startAddress"));
        Add("To", Text(root, "endAddress"));
        Add("Country", Text(root, "country"));
        foreach (var item in Items(root, "events"))
        {
            var label = Text(item, "eventAction") switch
            {
                "registration" => "Registered",
                "expiration" => "Expires",
                "last changed" => "Changed",
                _ => null,
            };
            if (label is not null && DateTimeOffset.TryParse(Text(item, "eventDate"), System.Globalization.CultureInfo.InvariantCulture, out var date))
            {
                Add(label, date.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        foreach (var entity in Items(root, "entities"))
        {
            var role = Items(entity, "roles").Select(r => r.GetString()).FirstOrDefault(r => r is "registrar" or "registrant");
            var card = Items(entity, "vcardArray").Skip(1).FirstOrDefault();
            if (role is null || card.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var field in card.EnumerateArray())
            {
                if (field.ValueKind == JsonValueKind.Array && field.GetArrayLength() > 3 && field[0].ToString() == "fn")
                {
                    Add(role == "registrar" ? "Registrar" : "Registrant", field[3].ToString());
                }
            }
        }

        Add("Name servers", string.Join(", ", Items(root, "nameservers").Take(6).Select(n => Text(n, "ldhName"))));
        lines.Add(new LookupLine("Source", "RDAP"));
        return lines;
    }

    /// <summary>Sends the Wake-on-LAN packet to the local network.</summary>
    public static async Task WakeAsync(string mac, LocalNetwork network, CancellationToken cancellationToken)
    {
        var bytes = BuildWakePacket(mac);
        using var client = new UdpClient(new IPEndPoint(network.Address, 0)) { EnableBroadcast = true };
        var last = Subnet.ToNumber(network.Address) | (uint)((1L << (32 - network.PrefixLength)) - 1);
        var broadcast = new IPAddress(new[] { (byte)(last >> 24), (byte)(last >> 16), (byte)(last >> 8), (byte)last });
        foreach (var target in new[] { broadcast, IPAddress.Broadcast })
        {
            await client.SendAsync(bytes, new IPEndPoint(target, 9), cancellationToken).ConfigureAwait(false);
        }
    }

    internal static byte[] BuildWakePacket(string mac)
    {
        var address = Convert.FromHexString((MacAddress.Normalize(mac)
            ?? throw new InvalidOperationException("Enter a MAC address like 00:11:32:A8:19:C4.")).Replace(":", string.Empty));
        return [.. Enumerable.Repeat((byte)0xFF, 6), .. Enumerable.Repeat(address, 16).SelectMany(b => b)];
    }

    private static async Task<IReadOnlyList<DnsRecord>> QueryAsync(string name, int type, IPAddress server, CancellationToken cancellationToken)
    {
        var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        using var client = new UdpClient(server.AddressFamily);
        client.Connect(server, 53);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await client.SendAsync(DnsMessage.BuildQuery(name, type, id), limit.Token).ConfigureAwait(false);
            while (true)
            {
                var reply = (await client.ReceiveAsync(limit.Token).ConfigureAwait(false)).Buffer;
                if (reply.Length > 2 && reply[0] == id >> 8 && reply[1] == (byte)id)
                {
                    return DnsMessage.Read(reply);
                }
            }
        }
        catch (Exception e) when (e is SocketException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return [];
        }
    }

    private static async Task<string?> NameAsync(IPAddress address, CancellationToken cancellationToken)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(address.ToString(), cancellationToken).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken)
                .ConfigureAwait(false);
            return IPAddress.TryParse(entry.HostName, out _) ? null : Registry.Clean(entry.HostName);
        }
        catch (Exception e) when (e is SocketException or TimeoutException)
        {
            return null;
        }
    }

    private static string ToAscii(string name)
    {
        try
        {
            return new System.Globalization.IdnMapping().GetAscii(name.Trim().TrimEnd('.'));
        }
        catch (ArgumentException e)
        {
            throw new InvalidOperationException("Enter a name like example.com.", e);
        }
    }
}

/// <summary>Speed test against a LibreSpeed server.</summary>
public sealed class SpeedTest(Uri server)
{
    private const int Streams = 4;

    /// <summary>How long the download and the upload are measured.</summary>
    public TimeSpan Phase { get; init; } = TimeSpan.FromSeconds(8);

    /// <param name="onProgress">Phase name, percent of the whole test, current Mbit/s.</param>
    public async Task<Measurement> RunAsync(Action<string, double, double> onProgress, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { BaseAddress = server, Timeout = Timeout.InfiniteTimeSpan };
        var samples = new List<double?>();
        for (var i = 0; i < 10; i++)
        {
            onProgress("Measuring ping", i, 0);
            var watch = Stopwatch.StartNew();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            using var reply = await http.GetAsync($"empty.php?r={Random.Shared.Next()}", limit.Token).ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            if (i > 0)
            {
                // The first request also opens the connection.
                samples.Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        var ping = PingStatistics.From(samples);
        var download = await MeasureAsync(async (count, token) =>
        {
            using var reply = await http.GetAsync($"garbage.php?ckSize=25&r={Random.Shared.Next()}", HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            await using var stream = await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                count(read);
            }
        }, (p, v) => onProgress("Measuring download", 10 + (p * 45), v), cancellationToken).ConfigureAwait(false);
        var noise = new byte[256 * 1024];
        Random.Shared.NextBytes(noise);
        var upload = await MeasureAsync(async (count, token) =>
        {
            using var content = new ByteArrayContent(noise);
            using var reply = await http.PostAsync($"empty.php?r={Random.Shared.Next()}", content, token).ConfigureAwait(false);
            reply.EnsureSuccessStatusCode();
            count(noise.Length);
        }, (p, v) => onProgress("Measuring upload", 55 + (p * 45), v), cancellationToken).ConfigureAwait(false);
        return new Measurement(DateTimeOffset.Now, download, upload, ping.Average, ping.Jitter);
    }

    private async Task<double> MeasureAsync(
        Func<Action<int>, CancellationToken, Task> transfer, Action<double, double> onProgress, CancellationToken cancellationToken)
    {
        long bytes = 0;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workers = Enumerable.Range(0, Streams).Select(async _ =>
        {
            try
            {
                while (!limit.IsCancellationRequested)
                {
                    await transfer(n => Interlocked.Add(ref bytes, n), limit.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested)
            {
            }
        }).ToList();

        // The first second is not counted, because connections start slowly.
        await Task.WhenAny(Task.Delay(1000, cancellationToken), Task.WhenAll(workers)).ConfigureAwait(false);
        var start = Interlocked.Read(ref bytes);
        var watch = Stopwatch.StartNew();
        double speed = 0;
        while (watch.Elapsed < Phase && !workers.Any(w => w.IsFaulted))
        {
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            speed = (Interlocked.Read(ref bytes) - start) * 8 / 1e6 / watch.Elapsed.TotalSeconds;
            onProgress(Math.Min(1, watch.Elapsed / Phase), speed);
        }

        await limit.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(workers).ConfigureAwait(false);
        return speed;
    }
}

/// <summary>The public list of LibreSpeed servers.</summary>
public static class SpeedServers
{
    private const string ListUrl = "https://librespeed.org/backend-servers/servers.php";

    /// <summary>Returns the server that answers first.</summary>
    public static async Task<(string Name, Uri Address)> FindNearestAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1024 * 1024 };
        using var json = JsonDocument.Parse(await http.GetStringAsync(ListUrl, cancellationToken).ConfigureAwait(false));
        var servers = Parse(json.RootElement);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var checks = servers.Select(async s =>
        {
            // The first request opens the connection, the second shows the distance.
            (await http.GetAsync(new Uri(s.Address, "empty.php"), stop.Token).ConfigureAwait(false)).EnsureSuccessStatusCode().Dispose();
            var watch = Stopwatch.StartNew();
            (await http.GetAsync(new Uri(s.Address, "empty.php"), stop.Token).ConfigureAwait(false)).EnsureSuccessStatusCode().Dispose();
            return (Server: s, Time: watch.Elapsed);
        }).ToList();
        var results = new List<((string Name, Uri Address) Server, TimeSpan Time)>();
        while (checks.Count > 0 && results.Count < 5)
        {
            var finished = await Task.WhenAny(checks).ConfigureAwait(false);
            checks.Remove(finished);
            if (finished.IsCompletedSuccessfully)
            {
                results.Add(finished.Result);
            }
        }

        await stop.CancelAsync().ConfigureAwait(false);
        await ((Task)Task.WhenAll(checks)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        cancellationToken.ThrowIfCancellationRequested();
        return results.Count > 0
            ? results.MinBy(r => r.Time).Server
            : throw new InvalidOperationException("No test server can be reached.");
    }

    internal static IReadOnlyList<(string Name, Uri Address)> Parse(JsonElement list)
    {
        var result = new List<(string, Uri)>();
        foreach (var item in list.EnumerateArray())
        {
            var server = item.GetProperty("server").GetString() ?? string.Empty;
            var download = item.GetProperty("dlURL").GetString() ?? string.Empty;
            var upload = item.GetProperty("ulURL").GetString() ?? string.Empty;
            var folder = download[..(download.LastIndexOf('/') + 1)];
            server = server.StartsWith("//", StringComparison.Ordinal) ? "https:" + server : server;
            if (download.EndsWith("garbage.php", StringComparison.Ordinal) && upload == folder + "empty.php"
                && Uri.TryCreate($"{server.TrimEnd('/')}/{folder}", UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
            {
                result.Add((Registry.Clean(item.GetProperty("name").GetString()) ?? uri.Host, uri));
            }
        }

        return result;
    }
}
