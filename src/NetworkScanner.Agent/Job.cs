using Microsoft.AspNetCore.Http.HttpResults;
using NetworkScanner.Core;

namespace NetworkScanner.Agent;

/// <summary>A long task that the app starts, watches and stops through the API. Only one runs at a time.</summary>
public sealed class Job(Func<CancellationToken, Task> work, CancellationToken stopping)
{
    private readonly Lock _lock = new();
    private CancellationTokenSource? _cancel;
    private Task _task = Task.CompletedTask;

    public bool TryStart(Action? prepare = null)
    {
        lock (_lock)
        {
            if (!_task.IsCompleted)
            {
                return false;
            }

            prepare?.Invoke();
            _cancel?.Dispose();
            _cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            var token = _cancel.Token;
            _task = Task.Run(() => work(token), CancellationToken.None);
            return true;
        }
    }

    public void Map(RouteGroupBuilder api, string path)
    {
        api.MapPost(path, Results<Accepted, Conflict<string>> () =>
            TryStart() ? TypedResults.Accepted((string?)null) : TypedResults.Conflict("This is already running."));
        MapState(api, path);
    }

    public void MapState(RouteGroupBuilder api, string path)
    {
        // 200 while running, 204 when idle.
        api.MapGet(path, Results<Ok, NoContent> () => _task.IsCompleted ? TypedResults.NoContent() : TypedResults.Ok());
        api.MapDelete(path, () =>
        {
            lock (_lock)
            {
                if (!_task.IsCompleted)
                {
                    _cancel?.Cancel();
                }
            }
        });
    }
}

public static class People
{
    /// <summary>A person is home while one of their phones, or any device if they have no phone, is online.</summary>
    public static List<Person> From(IReadOnlyList<Device> devices, IReadOnlyList<NetEvent> events) =>
        [.. devices.Where(d => !string.IsNullOrWhiteSpace(d.Owner)).GroupBy(d => d.Owner!.Trim(), StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var phones = g.Where(d => d.Type == "Phone").ToList();
            var used = phones.Count > 0 ? phones : [.. g];
            var device = used.OrderByDescending(d => d.Online).ThenByDescending(d => d.LastSeen).First();
            var kind = device.Online ? EventKinds.Joined : EventKinds.Left;
            var since = events.FirstOrDefault(e => e.DeviceId == device.Id && e.Kind == kind)?.Time ?? (device.Online ? device.FirstSeen : device.LastSeen);
            return new Person(g.Key, device.Online, since, device.Name);
        }).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
}
