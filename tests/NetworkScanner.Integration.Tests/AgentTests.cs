using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NetworkScanner.Client;
using NetworkScanner.Core;

namespace NetworkScanner.Integration.Tests;

/// <summary>Starts the real agent on loopback, so that nothing outside this computer is scanned.</summary>
public sealed partial class AgentTests : IAsyncLifetime
{
    private const string Address = "127.0.0.1";
    private const int Port = 18443;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"ns-agent-{Guid.NewGuid():N}");
    private Process? _agent;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _agent = Start();
        for (var i = 0; ; i++)
        {
            try
            {
                await RemoteBackend.ReadFingerprintAsync($"{Address}:{Port}", Token);
                return;
            }
            catch (HttpRequestException) when (i < 60 && !_agent.HasExited)
            {
                await Task.Delay(250, Token);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_agent is not null)
        {
            _agent.Kill(true);
            _agent.WaitForExit();
            _agent.Dispose();
        }

        Directory.Delete(_folder, true);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Pairs_and_works_like_the_local_engine()
    {
        var (code, check) = await PairAsync();
        var fingerprint = await RemoteBackend.ReadFingerprintAsync($"{Address}:{Port}", Token);
        Assert.Equal(check, RemoteBackend.CheckCode(fingerprint));

        // Another certificate must be refused before the code is sent.
        await Assert.ThrowsAsync<HttpRequestException>(() => RemoteBackend.PairAsync($"{Address}:{Port}", new string('0', 64), code, "test", Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemoteBackend.PairAsync($"{Address}:{Port}", fingerprint, "WRONG", "test", Token));
        var agent = await RemoteBackend.PairAsync($"{Address}:{Port}", fingerprint, code, "test", Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemoteBackend.PairAsync($"{Address}:{Port}", fingerprint, code, "again", Token));

        await using var backend = new RemoteBackend(agent);
        var connected = new TaskCompletionSource();
        var portMessages = 0;
        backend.ConnectionChanged += on => connected.TrySetResult();
        backend.Changed += m => Interlocked.Add(ref portMessages, m.Device?.Ports.Count > 0 ? 1 : 0);
        backend.Listen();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        // The agent scans by itself after the start.
        IReadOnlyList<Device> devices = [];
        for (var i = 0; i < 60 && devices.Count == 0; i++)
        {
            await Task.Delay(500, Token);
            devices = await backend.GetDevicesAsync(Token);
        }

        var device = devices.First(d => d.Ip == Address);
        await backend.ScanPortsAsync(new PortScanRequest([device.Id], $"{Port}"), Token);
        Assert.Equal(Port, Assert.Single((await backend.GetDevicesAsync(Token)).First(d => d.Id == device.Id).Ports).Port);
        await Task.Delay(300, Token);
        Assert.True(portMessages > 0, "No live update arrived.");

        device.CustomName = "This computer";
        await backend.UpdateAsync(device, Token);
        Assert.Equal("This computer", (await backend.GetDevicesAsync(Token)).First(d => d.Id == device.Id).Name);

        var settings = await backend.GetSettingsAsync(Token);
        Assert.False(settings.Presence);
        settings.SmtpPassword = "secret";
        settings.Presence = true;
        await backend.SaveSettingsAsync(settings, Token);
        settings = await backend.GetSettingsAsync(Token);
        Assert.True(settings.Presence);
        Assert.Null(settings.SmtpPassword);
        settings.WebhookUrl = "file:///etc/passwd";
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.SaveSettingsAsync(settings, Token));

        await backend.UnpairAsync(Token);
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => backend.GetDevicesAsync(Token));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Sends_alerts_and_limits_read_only_tokens()
    {
        using var token = Start("token", "test");
        var secret = (await token.StandardOutput.ReadToEndAsync(Token)).Trim();
        var fingerprint = await RemoteBackend.ReadFingerprintAsync($"{Address}:{Port}", Token);
        await using (var reader = new RemoteBackend(new AgentConnection("x", $"{Address}:{Port}", fingerprint, secret)))
        {
            _ = await reader.GetDevicesAsync(Token);
            var refused = await Assert.ThrowsAsync<HttpRequestException>(() => reader.DeletePresenceAsync(Token));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using var hook = new HttpListener();
        hook.Prefixes.Add("http://127.0.0.1:18444/");
        hook.Start();
        var (code, _) = await PairAsync();
        await using var backend = new RemoteBackend(await RemoteBackend.PairAsync($"{Address}:{Port}", fingerprint, code, "test", Token));
        var settings = await backend.GetSettingsAsync(Token);
        settings.WebhookUrl = "http://127.0.0.1:18444/hook";
        await backend.SaveSettingsAsync(settings, Token);
        var sending = backend.SendTestAlertAsync(Token);
        var call = await hook.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10), Token);
        using var body = new StreamReader(call.Request.InputStream);
        Assert.Contains("Test alert", await body.ReadToEndAsync(Token));
        call.Response.Close();
        await sending;
    }

    private async Task<(string Code, string Check)> PairAsync()
    {
        using var pair = Start("pair");
        var text = await pair.StandardOutput.ReadToEndAsync(Token);
        return (CodeLine().Match(text).Groups[1].Value, CheckLine().Match(text).Groups[1].Value);
    }

    private Process Start(params string[] command)
    {
        // The runtime of this test. A "dotnet" found by name may be an older one.
        var host = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet"));
        var start = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = command.Length > 0,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { typeof(NetworkScanner.Agent.Access).Assembly.Location }
            .Concat(command).Concat(["--data", _folder, "--address", Address, "--port", $"{Port}", "--prefix", "30"]))
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start)!;
    }

    [GeneratedRegex("Pairing code: (\\w{4} \\w{4})")]
    private static partial Regex CodeLine();

    [GeneratedRegex("Check code: +((?:\\w{4} ?){4})(?<! )")]
    private static partial Regex CheckLine();
}
