using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetworkScanner.Core;

namespace NetworkScanner.Data;

/// <summary>
/// Stores everything in one SQLite file. A device is kept as one JSON document, because the app always reads whole devices.
/// </summary>
public sealed class SqliteStore : IStore
{
    /// <summary>Numbered migrations. Never change an entry that was released, only add new ones.</summary>
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE device (id TEXT PRIMARY KEY, network_id TEXT NOT NULL, data TEXT NOT NULL);
        CREATE INDEX device_network ON device (network_id);
        CREATE TABLE event (
            id INTEGER PRIMARY KEY, network_id TEXT NOT NULL, time INTEGER NOT NULL, kind TEXT NOT NULL,
            title TEXT NOT NULL, detail TEXT NOT NULL, device_id TEXT, important INTEGER NOT NULL);
        CREATE INDEX event_network ON event (network_id, time);
        CREATE TABLE measurement (time INTEGER NOT NULL, download REAL, upload REAL, ping REAL, jitter REAL);
        CREATE TABLE setting (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """,
    ];

    private readonly Lock _lock = new();
    private readonly SqliteConnection _connection;

    public SqliteStore(string path)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
        }

        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        Execute("PRAGMA journal_mode = WAL");
        var version = Convert.ToInt32(Scalar("PRAGMA user_version"));
        if (version > Migrations.Length)
        {
            throw new InvalidDataException("The database was made by a newer version of NetworkScanner.");
        }

        for (; version < Migrations.Length; version++)
        {
            using var transaction = _connection.BeginTransaction();
            Execute(Migrations[version]);
            Execute($"PRAGMA user_version = {version + 1}");
            transaction.Commit();
        }
    }

    public IReadOnlyList<Device> LoadDevices(string networkId) =>
        Read("SELECT data FROM device WHERE network_id = $network", r => JsonSerializer.Deserialize(r.GetString(0), CoreJson.Default.Device)!,
            ("$network", networkId));

    public void Save(Device device) => Execute(
        "INSERT INTO device VALUES ($id, $network, $data) ON CONFLICT (id) DO UPDATE SET network_id = $network, data = $data",
        ("$id", device.Id), ("$network", device.NetworkId), ("$data", JsonSerializer.Serialize(device, CoreJson.Default.Device)));

    public void Delete(string deviceId) => Execute("DELETE FROM device WHERE id = $id", ("$id", deviceId));

    public NetEvent AddEvent(string networkId, string kind, string title, string detail, string? deviceId, bool important)
    {
        var time = DateTimeOffset.Now;
        var id = (long)Scalar(
            "INSERT INTO event (network_id, time, kind, title, detail, device_id, important) "
            + "VALUES ($network, $time, $kind, $title, $detail, $device, $important) RETURNING id",
            ("$network", networkId), ("$time", time.ToUnixTimeMilliseconds()), ("$kind", kind), ("$title", title), ("$detail", detail),
            ("$device", deviceId), ("$important", important ? 1 : 0))!;
        return new NetEvent(id, time, kind, title, detail, deviceId, important);
    }

    public IReadOnlyList<NetEvent> LoadEvents(string networkId, int limit = 500) =>
        Read("SELECT id, time, kind, title, detail, device_id, important FROM event WHERE network_id = $network ORDER BY time DESC, id DESC LIMIT $limit",
            r => new NetEvent(r.GetInt64(0), Time(r.GetInt64(1)), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.GetInt32(6) != 0),
            ("$network", networkId), ("$limit", limit));

    public void DeleteEvents(string networkId, DateTimeOffset olderThan, bool presenceOnly) => Execute(
        "DELETE FROM event WHERE network_id = $network AND time < $time" + (presenceOnly ? " AND kind IN ('joined', 'left')" : string.Empty),
        ("$network", networkId), ("$time", olderThan.ToUnixTimeMilliseconds()));

    public void AddMeasurement(Measurement m) => Execute(
        "INSERT INTO measurement VALUES ($time, $down, $up, $ping, $jitter)",
        ("$time", m.Time.ToUnixTimeMilliseconds()), ("$down", m.Download), ("$up", m.Upload), ("$ping", m.Ping), ("$jitter", m.Jitter));

    /// <summary>The newest measurements, oldest first.</summary>
    public IReadOnlyList<Measurement> LoadMeasurements(int limit = 12) =>
        [.. Read("SELECT time, download, upload, ping, jitter FROM measurement ORDER BY time DESC LIMIT $limit",
            r => new Measurement(Time(r.GetInt64(0)), r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4)),
            ("$limit", limit)).AsEnumerable().Reverse()];

    public string? GetSetting(string key) => Scalar("SELECT value FROM setting WHERE key = $key", ("$key", key)) as string;

    public void SetSetting(string key, string? value)
    {
        if (value is null)
        {
            Execute("DELETE FROM setting WHERE key = $key", ("$key", key));
        }
        else
        {
            Execute("INSERT INTO setting VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = $value", ("$key", key), ("$value", value));
        }
    }

    public void Dispose() => _connection.Dispose();

    private static DateTimeOffset Time(long milliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime();

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        lock (_lock)
        {
            using var command = Command(sql, parameters);
            command.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql, params (string Name, object? Value)[] parameters)
    {
        lock (_lock)
        {
            using var command = Command(sql, parameters);
            return command.ExecuteScalar();
        }
    }

    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        lock (_lock)
        {
            using var command = Command(sql, parameters);
            using var reader = command.ExecuteReader();
            var result = new List<T>();
            while (reader.Read())
            {
                result.Add(map(reader));
            }

            return result;
        }
    }
}
