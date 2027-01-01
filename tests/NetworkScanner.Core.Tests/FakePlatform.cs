using System.Net;

namespace NetworkScanner.Core.Tests;

/// <summary>A platform without a real network behind it.</summary>
internal sealed class FakePlatform : IPlatform
{
    public string Name => "Test";

    public bool CanReadMac { get; init; } = true;

    public int MaxConnections => 50;

    public Dictionary<IPAddress, string> Macs { get; } = [];

    public IReadOnlyList<LocalNetwork> GetNetworks() => Networks;

    public IReadOnlyList<LocalNetwork> Networks { get; init; } = [];

    public Task<bool> PrepareAsync() => Task.FromResult(true);

    public Task<IReadOnlyList<Neighbour>> GetNeighboursAsync(LocalNetwork network, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Neighbour>>([.. Macs.Select(m => new Neighbour(m.Key, m.Value))]);

    public Task<string?> ResolveMacAsync(IPAddress address, CancellationToken cancellationToken) => Task.FromResult(Macs.GetValueOrDefault(address));

    public Task<IReadOnlyList<AccessPoint>> GetAccessPointsAsync(CancellationToken cancellationToken) => throw new NotSupportedException("Test");

    public byte[] Protect(byte[] secret) => secret;

    public byte[] Unprotect(byte[] data) => data;
}
