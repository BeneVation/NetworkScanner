using NetworkScanner.Data;

namespace NetworkScanner.Core.Tests;

public class StoreTests
{
    [Fact]
    public void Keeps_data_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ns-{Guid.NewGuid():N}.db");
        try
        {
            using (var store = new SqliteStore(path))
            {
                store.Save(new Device { Id = "a", NetworkId = "n", Ip = "10.0.0.5", Ports = [new(22, "SSH", "x", false)] });
                store.Save(new Device { Id = "a", NetworkId = "n", Ip = "10.0.0.6", Ports = [new(22, "SSH", "x", false)] });
                store.AddEvent("n", EventKinds.Joined, "one", "", "a", true);
                store.AddEvent("n", EventKinds.Action, "two", "", null, false);
                store.SetSetting("k", "v");
                store.AddMeasurement(new Measurement(DateTimeOffset.Now, 1, 2, 3, 4));
            }

            using (var store = new SqliteStore(path))
            {
                var device = Assert.Single(store.LoadDevices("n"));
                Assert.Equal(("10.0.0.6", 22), (device.Ip, device.Ports[0].Port));
                Assert.Empty(store.LoadDevices("other"));
                Assert.Equal(["two", "one"], store.LoadEvents("n").Select(e => e.Title));
                Assert.Equal("v", store.GetSetting("k"));
                Assert.Equal(2, Assert.Single(store.LoadMeasurements()).Upload);
                store.DeleteEvents("n", DateTimeOffset.Now.AddMinutes(1), presenceOnly: true);
                Assert.Equal("two", Assert.Single(store.LoadEvents("n")).Title);
                store.SetSetting("k", null);
                Assert.Null(store.GetSetting("k"));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
