namespace NetworkScanner.Core;

public sealed record PortScanRequest(List<string> DeviceIds, string Profile);

public sealed record MergeRequest(string From, string Into);

public sealed record PairRequest(string Code, string ClientName);

public sealed record PairReply(string Token, string AgentName);

public sealed record AgentInfo(string Name, string Network, DateTimeOffset StartedAt, int IntervalMinutes);

/// <summary>Home or away, taken from the devices that belong to a person.</summary>
public sealed record Person(string Name, bool Home, DateTimeOffset Since, string DeviceName);

/// <summary>Progress of a running job. <paramref name="Total"/> is 0 when nothing runs.</summary>
public sealed record JobProgress(int Done, int Total, int Found);

/// <summary>A live update. Exactly one of the fields is set.</summary>
public sealed record BackendMessage(
    Device? Device = null, string? Removed = null, NetEvent? Event = null, JobProgress? Discovery = null, JobProgress? Ports = null);

public sealed class AgentSettings
{
    public int IntervalMinutes { get; set; } = 5;

    public bool AlertJoined { get; set; } = true;

    public bool AlertCritical { get; set; } = true;

    public bool AlertSecurity { get; set; } = true;

    public string? NtfyUrl { get; set; }

    public string? WebhookUrl { get; set; }

    public string? MqttHost { get; set; }

    public string MqttTopic { get; set; } = "networkscanner/events";

    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 587;

    public string? SmtpUser { get; set; }

    /// <summary>Write only. The agent never returns it.</summary>
    public string? SmtpPassword { get; set; }

    public string? MailTo { get; set; }

    /// <summary>Off by default, because presence is personal data.</summary>
    public bool Presence { get; set; }

    public int PresenceDays { get; set; } = 30;
}

/// <summary>What the UI works against: the local engine or a paired agent.</summary>
public interface IScanBackend
{
    /// <summary>Raised on any thread.</summary>
    event Action<BackendMessage>? Changed;

    bool CanReadMac { get; }

    Task<IReadOnlyList<Device>> GetDevicesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NetEvent>> GetEventsAsync(CancellationToken cancellationToken = default);

    Task DiscoverAsync(CancellationToken cancellationToken = default);

    Task ScanPortsAsync(PortScanRequest request, CancellationToken cancellationToken = default);

    /// <summary>Saves the fields that the user can edit.</summary>
    Task UpdateAsync(Device device, CancellationToken cancellationToken = default);

    Task ForgetAsync(string deviceId, CancellationToken cancellationToken = default);

    Task MergeAsync(string from, string into, CancellationToken cancellationToken = default);
}
