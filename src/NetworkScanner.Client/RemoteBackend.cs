using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NetworkScanner.Core;

namespace NetworkScanner.Client;

/// <summary>Address, certificate and token of a paired agent. The token is a secret.</summary>
public sealed record AgentConnection(string Name, string Address, string Fingerprint, string Token);

[System.Text.Json.Serialization.JsonSerializable(typeof(AgentConnection))]
public sealed partial class ClientJson : System.Text.Json.Serialization.JsonSerializerContext;

/// <summary>Works against a paired agent. Only the certificate seen during pairing is accepted.</summary>
public sealed class RemoteBackend : IScanBackend, IAsyncDisposable
{
    public const int DefaultPort = 8443;

    private readonly AgentConnection _agent;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;

    public RemoteBackend(AgentConnection agent)
    {
        _agent = agent;
        _http = CreateClient(agent.Address, (_, c, _, _) => Fingerprint(c) == agent.Fingerprint);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agent.Token);
    }

    public event Action<BackendMessage>? Changed;

    /// <summary>Raised with false when the live connection is lost, and with true when it is back.</summary>
    public event Action<bool>? ConnectionChanged;

    public AgentConnection Agent => _agent;

    public bool CanReadMac => true;

    /// <summary>Connects without trust and returns the agent's certificate fingerprint for the user to compare.</summary>
    public static async Task<string> ReadFingerprintAsync(string address, CancellationToken cancellationToken)
    {
        string? fingerprint = null;
        using var http = CreateClient(Normalize(address), (_, c, _, _) =>
        {
            fingerprint = Fingerprint(c);
            return true;
        });
        using var reply = await http.GetAsync("api/hello", cancellationToken).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        return fingerprint!;
    }

    /// <summary>Sends the code only to the agent whose fingerprint the user has confirmed.</summary>
    public static async Task<AgentConnection> PairAsync(
        string address, string fingerprint, string code, string clientName, CancellationToken cancellationToken)
    {
        address = Normalize(address);
        using var http = CreateClient(address, (_, c, _, _) => Fingerprint(c) == fingerprint);
        using var reply = await http.PostAsJsonAsync(
            "api/pair", new PairRequest(code.Replace(" ", string.Empty), clientName), CoreJson.Default.PairRequest, cancellationToken).ConfigureAwait(false);
        if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            throw new InvalidOperationException("The code is wrong or too old. Create a new one on the agent.");
        }

        reply.EnsureSuccessStatusCode();
        var result = await reply.Content.ReadFromJsonAsync(CoreJson.Default.PairReply, cancellationToken).ConfigureAwait(false);
        return new AgentConnection(result!.AgentName, address, fingerprint, result.Token);
    }

    /// <summary>First part of the fingerprint in groups, short enough to compare by eye.</summary>
    public static string CheckCode(string fingerprint) => string.Join(' ', fingerprint[..16].Chunk(4).Select(c => new string(c)));

    public static string Fingerprint(X509Certificate? certificate) =>
        certificate is null ? string.Empty : Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    public Task<IReadOnlyList<Device>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        ReadListAsync("api/devices", CoreJson.Default.ListDevice, cancellationToken);

    public Task<IReadOnlyList<NetEvent>> GetEventsAsync(CancellationToken cancellationToken = default) =>
        ReadListAsync("api/events", CoreJson.Default.ListNetEvent, cancellationToken);

    public Task<IReadOnlyList<Person>> GetPeopleAsync(CancellationToken cancellationToken = default) =>
        ReadListAsync("api/people", CoreJson.Default.ListPerson, cancellationToken);

    public async Task<AgentInfo> GetInfoAsync(CancellationToken cancellationToken = default) =>
        (await _http.GetFromJsonAsync("api/info", CoreJson.Default.AgentInfo, cancellationToken).ConfigureAwait(false))!;

    public async Task<AgentSettings> GetSettingsAsync(CancellationToken cancellationToken = default) =>
        (await _http.GetFromJsonAsync("api/settings", CoreJson.Default.AgentSettings, cancellationToken).ConfigureAwait(false))!;

    public Task SaveSettingsAsync(AgentSettings settings, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, "api/settings", JsonContent.Create(settings, CoreJson.Default.AgentSettings), cancellationToken);

    public Task SendTestAlertAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/alerts/test", null, cancellationToken);

    public Task DeletePresenceAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, "api/people", null, cancellationToken);

    /// <summary>Removes this app's token from the agent.</summary>
    public Task UnpairAsync(CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, "api/pair", null, cancellationToken);

    public Task DiscoverAsync(CancellationToken cancellationToken = default) =>
        RunJobAsync("api/discover", null, cancellationToken);

    public Task ScanPortsAsync(PortScanRequest request, CancellationToken cancellationToken = default) =>
        RunJobAsync("api/ports", JsonContent.Create(request, CoreJson.Default.PortScanRequest), cancellationToken);

    public Task UpdateAsync(Device device, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, $"api/devices/{device.Id}", JsonContent.Create(device, CoreJson.Default.Device), cancellationToken);

    public Task ForgetAsync(string deviceId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"api/devices/{deviceId}", null, cancellationToken);

    public Task MergeAsync(string from, string into, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "api/devices/merge", JsonContent.Create(new MergeRequest(from, into), CoreJson.Default.MergeRequest), cancellationToken);

    /// <summary>Starts receiving live updates and reconnects after a failure.</summary>
    public void Listen() => _listener ??= ListenAsync(_stop.Token);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_listener is not null)
        {
            await _listener.ConfigureAwait(false);
        }

        _http.Dispose();
        _stop.Dispose();
    }

    private static string Normalize(string address)
    {
        address = address.Trim().Replace("https://", string.Empty, StringComparison.OrdinalIgnoreCase).TrimEnd('/');
        return address.Contains(':') ? address : $"{address}:{DefaultPort}";
    }

    private static HttpClient CreateClient(string address, RemoteCertificateValidationCallback validate)
    {
        if (!Uri.TryCreate($"https://{address}/", UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Enter an address like 192.168.1.10.");
        }

        return new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            SslOptions = { RemoteCertificateValidationCallback = validate },
        })
        {
            BaseAddress = uri,
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    private async Task<IReadOnlyList<T>> ReadListAsync<T>(string path, JsonTypeInfo<List<T>> type, CancellationToken cancellationToken) =>
        await _http.GetFromJsonAsync(path, type, cancellationToken).ConfigureAwait(false) ?? [];

    private async Task SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        using var reply = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (reply.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            throw new InvalidOperationException(await reply.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }

        reply.EnsureSuccessStatusCode();
    }

    /// <summary>Starts a job on the agent and stops it there when the caller cancels.</summary>
    private async Task RunJobAsync(string path, HttpContent? content, CancellationToken cancellationToken)
    {
        await SendAsync(HttpMethod.Post, path, content, cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                using var reply = await _http.GetAsync(path, cancellationToken).ConfigureAwait(false);
                if (reply.StatusCode == HttpStatusCode.NoContent)
                {
                    return;
                }

                reply.EnsureSuccessStatusCode();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await SendAsync(HttpMethod.Delete, path, null, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.RemoteCertificateValidationCallback = (_, c, _, _) => Fingerprint(c) == _agent.Fingerprint;
                socket.Options.SetRequestHeader("Authorization", $"Bearer {_agent.Token}");
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
                await socket.ConnectAsync(new Uri($"wss://{_agent.Address}/api/live"), cancellationToken).ConfigureAwait(false);
                ConnectionChanged?.Invoke(true);
                using var message = new MemoryStream();
                var buffer = new byte[16 * 1024];
                while (true)
                {
                    var received = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }

                    message.Write(buffer, 0, received.Count);
                    if (received.EndOfMessage)
                    {
                        message.Position = 0;
                        if (JsonSerializer.Deserialize(message, CoreJson.Default.BackendMessage) is { } update)
                        {
                            Changed?.Invoke(update);
                        }

                        message.SetLength(0);
                    }
                }
            }
            catch (Exception e) when (e is WebSocketException or IOException or HttpRequestException or OperationCanceledException)
            {
                // Handled below: report and try again.
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                ConnectionChanged?.Invoke(false);
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
