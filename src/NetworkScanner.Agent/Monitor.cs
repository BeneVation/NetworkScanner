using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MQTTnet;
using NetworkScanner.Core;

namespace NetworkScanner.Agent;

/// <summary>Keeps the settings. The mail password is encrypted where the system offers that.</summary>
public sealed class SettingsStore(IStore store, IPlatform platform)
{
    private const string Key = "agent-settings";

    public AgentSettings Load()
    {
        var settings = store.GetSetting(Key) is { } json ? JsonSerializer.Deserialize(json, CoreJson.Default.AgentSettings)! : new AgentSettings();
        if (settings.SmtpPassword is { } secret)
        {
            settings.SmtpPassword = Encoding.UTF8.GetString(platform.Unprotect(Convert.FromBase64String(secret)));
        }

        return settings;
    }

    /// <summary>Returns a problem text, or null when the settings were saved.</summary>
    public string? Save(AgentSettings settings)
    {
        if (settings.IntervalMinutes is < 1 or > 1440)
        {
            return "The interval must be between 1 and 1440 minutes.";
        }

        if (settings.PresenceDays is < 1 or > 365)
        {
            return "Presence history can be kept for 1 to 365 days.";
        }

        foreach (var url in new[] { settings.NtfyUrl, settings.WebhookUrl }.Where(u => !string.IsNullOrWhiteSpace(u)))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                return $"\"{url}\" is not a web address.";
            }
        }

        // An empty password means "keep the saved one".
        var password = string.IsNullOrEmpty(settings.SmtpPassword) ? Load().SmtpPassword : settings.SmtpPassword;
        settings.SmtpPassword = password is null ? null : Convert.ToBase64String(platform.Protect(Encoding.UTF8.GetBytes(password)));
        store.SetSetting(Key, JsonSerializer.Serialize(settings, CoreJson.Default.AgentSettings));
        return null;
    }
}

/// <summary>Sends alerts to all configured places.</summary>
public sealed class AlertSender(SettingsStore settings, IHttpClientFactory http, ILogger<AlertSender> log)
{
    public static bool Wanted(AgentSettings settings, NetEvent e) => e.Important && e.Kind switch
    {
        EventKinds.Joined => settings.AlertJoined,
        EventKinds.Left => settings.AlertCritical,
        EventKinds.Warning => settings.AlertSecurity,
        _ => false,
    };

    /// <summary>Returns the places that failed.</summary>
    public async Task<IReadOnlyList<string>> SendAsync(NetEvent e, CancellationToken cancellationToken)
    {
        var s = settings.Load();
        var jobs = new List<(string Name, Task Job)>();
        void Add(string? target, string name, Func<string, Task> send)
        {
            if (!string.IsNullOrWhiteSpace(target))
            {
                jobs.Add((name, send(target)));
            }
        }

        Add(s.NtfyUrl, "ntfy", async url =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(e.Detail) };

            // Headers must be ASCII; ntfy decodes this form.
            request.Headers.Add("Title", $"=?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(e.Title))}?=");
            await PostAsync(request, cancellationToken).ConfigureAwait(false);
        });
        Add(s.WebhookUrl, "Webhook", async url =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(e) };
            await PostAsync(request, cancellationToken).ConfigureAwait(false);
        });
        Add(s.MqttHost, "MQTT", host => PublishAsync(host, s.MqttTopic, e, cancellationToken));
        Add(s.MailTo, "Email", to => MailAsync(s, to, e, cancellationToken));

        var failed = new List<string>();
        foreach (var (name, job) in jobs)
        {
            try
            {
                await job.ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                log.LogWarning("Alert by {Place} failed: {Error}", name, error.Message);
                failed.Add(name);
            }
        }

        return failed;
    }

    private async Task PostAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(10);
        using var reply = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
    }

    private static async Task PublishAsync(string host, string topic, NetEvent e, CancellationToken cancellationToken)
    {
        var parts = host.Split(':');
        var port = parts.Length > 1 && int.TryParse(parts[1], out var p) ? p : 1883;
        using var client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(
            new MqttClientOptionsBuilder().WithTcpServer(parts[0], port).WithTimeout(TimeSpan.FromSeconds(10)).Build(), cancellationToken).ConfigureAwait(false);
        await client.PublishStringAsync(topic, JsonSerializer.Serialize(e, JsonSerializerOptions.Web), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        await client.DisconnectAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task MailAsync(AgentSettings s, string to, NetEvent e, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(s.SmtpHost))
        {
            throw new InvalidOperationException("No mail server is set.");
        }

        using var client = new System.Net.Mail.SmtpClient(s.SmtpHost, s.SmtpPort)
        {
            EnableSsl = true,
            Credentials = s.SmtpUser is null ? null : new NetworkCredential(s.SmtpUser, s.SmtpPassword),
        };
        using var mail = new System.Net.Mail.MailMessage(s.SmtpUser?.Contains('@') == true ? s.SmtpUser : to, to, e.Title, $"{e.Detail}\n\n{e.Time:g}");
        await client.SendMailAsync(mail, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Scans on a schedule, checks for attacks and sends alerts.</summary>
public sealed class Monitor(ScanEngine engine, SettingsStore settings, AlertSender alerts, ILogger<Monitor> log) : BackgroundService
{
    private readonly Channel<NetEvent> _events = Channel.CreateBounded<NetEvent>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest });
    private bool _duplicateReported;

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        engine.Changed += OnChanged;
        try
        {
            await Task.WhenAll(ScanAsync(stoppingToken), SendAlertsAsync(stoppingToken)).ConfigureAwait(false);
        }
        finally
        {
            engine.Changed -= OnChanged;
        }
    }

    private void OnChanged(BackendMessage message)
    {
        if (message.Event is { } e)
        {
            _events.Writer.TryWrite(e);
        }
    }

    private async Task SendAlertsAsync(CancellationToken cancellationToken)
    {
        await foreach (var e in _events.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            if (AlertSender.Wanted(settings.Load(), e))
            {
                await alerts.SendAsync(e, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var current = settings.Load();
            try
            {
                engine.LogPresence = current.Presence;
                await engine.DiscoverAsync(cancellationToken).ConfigureAwait(false);
                await CheckAsync(cancellationToken).ConfigureAwait(false);
                engine.Store.DeleteEvents(engine.NetworkId, DateTimeOffset.Now.AddDays(-current.PresenceDays), presenceOnly: true);
                engine.Store.DeleteEvents(engine.NetworkId, DateTimeOffset.Now.AddYears(-1), presenceOnly: false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The network may be down for a while. The service must go on.
                log.LogWarning("Scan failed: {Error}", e.Message);
            }

            await Task.Delay(TimeSpan.FromMinutes(current.IntervalMinutes), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        var network = engine.Network!;
        var result = SecurityChecks.CheckDuplicateMac(
            network, await engine.Platform.GetNeighboursAsync(network, cancellationToken).ConfigureAwait(false));
        if (result.Ok == false && !_duplicateReported)
        {
            engine.Log(EventKinds.Warning, result.Title, result.Detail, null, true);
        }

        _duplicateReported = result.Ok == false;

        foreach (var device in (await engine.GetDevicesAsync(cancellationToken).ConfigureAwait(false)).Where(d => d.Critical && d.Online))
        {
            var samples = new List<double?>();
            for (var i = 0; i < 10; i++)
            {
                samples.Add(await Discovery.PingAsync(IPAddress.Parse(device.Ip), 1000, cancellationToken).ConfigureAwait(false));
            }

            // A device that never answers ping has no measurable loss.
            var loss = PingStatistics.From(samples).LossPercent;
            if (loss is >= 20 and < 100)
            {
                engine.Log(EventKinds.Changed, $"Packet loss on {device.Name}", $"{loss:F0}% of 10 pings", device, false);
            }
        }
    }
}
