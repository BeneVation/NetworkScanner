using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.HttpResults;
using NetworkScanner.Agent;
using NetworkScanner.Core;
using NetworkScanner.Data;
using NetworkScanner.Platform.Linux;
using NetworkScanner.Platform.Windows;

// NetworkScanner.Agent                    runs the agent
// NetworkScanner.Agent pair               shows a pairing code
// NetworkScanner.Agent token <name>       makes a read-only token for other programs
// Options: --data <folder>  --address <IP address to listen on>  --port <port>  --prefix <prefix length to watch>
var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = [.. args.Where(a => a is not ("pair" or "token"))],
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Services.AddWindowsService(o => o.ServiceName = "NetworkScannerAgent");
builder.Services.AddSystemd();

IPlatform platform = OperatingSystem.IsWindows() ? new WindowsPlatform(shared: true) : new LinuxPlatform();
var folder = builder.Configuration["data"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetworkScanner");

// The database holds secrets.
if (OperatingSystem.IsWindows())
{
    AgentFolder.Create(folder);
}
else
{
    Directory.CreateDirectory(folder);
    File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}

using var store = new SqliteStore(Path.Combine(folder, "agent.db"));
var access = new Access(store);
var certificate = AgentCertificate.Load(store, platform);
var fingerprint = Convert.ToHexString(SHA256.HashData(certificate.RawData));

var wanted = builder.Configuration["address"];
var network = platform.GetNetworks().FirstOrDefault(n => wanted is null ? n.Gateway is not null : n.Address.ToString() == wanted);
if (network is null && IPAddress.TryParse(wanted, out var own) && IPAddress.IsLoopback(own))
{
    // For tests: nothing outside this computer is scanned.
    network = new LocalNetwork("loopback", own, null, 30);
}

if (network is null)
{
    Console.Error.WriteLine(wanted is null ? "No network with a router found." : $"This computer does not have the address {wanted}.");
    return 1;
}

network = network with { PrefixLength = builder.Configuration.GetValue("prefix", network.PrefixLength) };
var port = builder.Configuration.GetValue("port", 8443);
switch (args.FirstOrDefault())
{
    case "pair":
        Console.WriteLine($"Address:      {network.Address}:{port}");
        Console.WriteLine($"Pairing code: {access.CreateCode()}   (works once, for 10 minutes)");
        Console.WriteLine($"Check code:   {string.Join(' ', fingerprint[..16].Chunk(4).Select(c => new string(c)))}   (compare it with the app)");
        return 0;
    case "token" when args.Length > 1:
        Console.WriteLine(access.CreateToken(args[1], readOnly: true));
        Console.Error.WriteLine("Read-only token, shown only once.");
        return 0;
}

if (network.Subnet.IsLarge)
{
    Console.Error.WriteLine($"{network.Subnet} is too large to scan all the time.");
    return 1;
}

var engine = new ScanEngine(platform, store) { Continuous = true };
engine.Open(network);

builder.WebHost.ConfigureKestrel(k =>
{
    k.Limits.MaxRequestBodySize = 256 * 1024;
    k.Listen(network.Address, port, l => l.UseHttps(certificate));
});
builder.Services.AddHttpClient();
builder.Services.AddOpenApi();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, CoreJson.Default));
builder.Services.AddSingleton<IPlatform>(platform);
builder.Services.AddSingleton<IStore>(store);
builder.Services.AddSingleton(access);
builder.Services.AddSingleton(engine);
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<AlertSender>();
builder.Services.AddSingleton<NetworkScanner.Agent.Monitor>();
builder.Services.AddHostedService(s => s.GetRequiredService<NetworkScanner.Agent.Monitor>());

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20) });

// Everything needs a token, except the two calls used for pairing.
app.Use(async (context, next) =>
{
    if (context.Request.Path.Value is "/api/hello" || (context.Request.Path.Value is "/api/pair" && HttpMethods.IsPost(context.Request.Method)))
    {
        await next();
        return;
    }

    var token = access.Find(context.Request.Headers.Authorization);
    if (token is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    if (token.ReadOnly && !HttpMethods.IsGet(context.Request.Method))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    context.Items["token"] = token;
    await next();
});

app.MapOpenApi("/api/openapi.json");
var api = app.MapGroup("/api");
api.MapGet("hello", () => "NetworkScanner Agent");
api.MapPost("pair", Results<Ok<PairReply>, ForbidHttpResult, StatusCodeHttpResult> (PairRequest request) =>
    access.Pair(request.Code, request.ClientName) is { } token
        ? TypedResults.Ok(new PairReply(token, Environment.MachineName))
        : TypedResults.StatusCode(StatusCodes.Status403Forbidden));
api.MapDelete("pair", (HttpContext context) => access.Revoke((StoredToken)context.Items["token"]!));
api.MapGet("info", (SettingsStore settings, NetworkScanner.Agent.Monitor monitor) =>
    new AgentInfo(Environment.MachineName, network.Subnet.ToString(), monitor.StartedAt, settings.Load().IntervalMinutes));

api.MapGet("devices", async () => (await engine.GetDevicesAsync()).ToList());
api.MapPut("devices/{id}", async (string id, Device device) =>
{
    device.Id = id;
    await engine.UpdateAsync(device);
});
api.MapDelete("devices/{id}", (string id) => engine.ForgetAsync(id));
api.MapPost("devices/merge", (MergeRequest request) => engine.MergeAsync(request.From, request.Into));
api.MapGet("events", async () => (await engine.GetEventsAsync()).ToList());

api.MapGet("people", async (SettingsStore settings) => settings.Load().Presence
    ? People.From(await engine.GetDevicesAsync(), await engine.GetEventsAsync())
    : []);
api.MapDelete("people", () => store.DeleteEvents(engine.NetworkId, DateTimeOffset.Now.AddMinutes(1), presenceOnly: true));

api.MapGet("settings", (SettingsStore settings) =>
{
    var current = settings.Load();
    current.SmtpPassword = null;
    return current;
});
api.MapPut("settings", Results<Ok, BadRequest<string>> (AgentSettings changed, SettingsStore settings) =>
{
    var problem = settings.Save(changed);
    engine.LogPresence = changed.Presence;
    return problem is null ? TypedResults.Ok() : TypedResults.BadRequest(problem);
});
api.MapPost("alerts/test", async Task<Results<Ok, BadRequest<string>>> (AlertSender alerts, CancellationToken token) =>
{
    var failed = await alerts.SendAsync(
        new NetEvent(0, DateTimeOffset.Now, EventKinds.Warning, "Test alert", "Alerts from NetworkScanner arrive here.", null, true), token);
    return failed.Count == 0 ? TypedResults.Ok() : TypedResults.BadRequest($"Could not send by {string.Join(", ", failed)}.");
});

var stopping = app.Lifetime.ApplicationStopping;
new Job(engine.DiscoverAsync, stopping).Map(api, "discover");
Job? portJob = null;
PortScanRequest? ports = null;
portJob = new Job(token => engine.ScanPortsAsync(ports!, token), stopping);
api.MapPost("ports", Results<Accepted, Conflict<string>, BadRequest<string>> (PortScanRequest request) =>
{
    if (PortProfile.Find(request.Profile) is null)
    {
        return TypedResults.BadRequest("Unknown ports. Example: 22, 80, 8000-8100.");
    }

    return portJob.TryStart(() => ports = request) ? TypedResults.Accepted((string?)null) : TypedResults.Conflict("A port scan is already running.");
});
portJob.MapState(api, "ports");

// Live updates.
api.MapGet("live", async (HttpContext context) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });
    void Send(BackendMessage message) => queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(message, CoreJson.Default.BackendMessage));
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
    engine.Changed += Send;
    try
    {
        var closed = WaitForCloseAsync();
        await foreach (var message in queue.Reader.ReadAllAsync(stop.Token))
        {
            await socket.SendAsync(message, WebSocketMessageType.Text, true, stop.Token);
        }

        await closed;
    }
    catch (Exception e) when (e is OperationCanceledException or WebSocketException)
    {
        // The app went away or the agent stops.
    }
    finally
    {
        engine.Changed -= Send;
    }

    async Task WaitForCloseAsync()
    {
        try
        {
            while ((await socket.ReceiveAsync(new byte[1024], stop.Token)).MessageType != WebSocketMessageType.Close)
            {
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException)
        {
        }

        await stop.CancelAsync();
    }
});

app.Logger.LogInformation("Watching {Subnet}. Run \"NetworkScanner.Agent pair\" to connect the app to {Address}:{Port}.", network.Subnet, network.Address, port);
await app.RunAsync();
return 0;
