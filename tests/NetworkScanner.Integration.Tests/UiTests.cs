using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetworkScanner.Core;
using NetworkScanner.Core.Tests;
using NetworkScanner.Data;
using NetworkScanner.ViewModels;
using NetworkScanner.Views;
using Page = NetworkScanner.ViewModels.Page;

namespace NetworkScanner.Integration.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Opens every page without a screen. Set NS_SHOTS to a folder to get a picture of each one.
/// </summary>
public class UiTests
{
    [Fact]
    public async Task Every_page_opens_on_phone_and_desktop()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"ns-ui-{Guid.NewGuid():N}");
        var shots = Environment.GetEnvironmentVariable("NS_SHOTS");
        Seed(folder);
        var session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
        var run = session.Dispatch(() =>
        {
            var model = new MainViewModel(new AppHost(new FakePlatform { Networks = [Network] }, folder));
            var view = new MainView { DataContext = model };
            var window = new Window { Content = view, Width = 390, Height = 800 };
            window.Show();
            if (shots is not null)
            {
                window.SetRenderScaling(2);
            }

            var problems = new List<string>();

            void Shot(string name)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                if (shots is not null)
                {
                    using var file = File.Create(Path.Combine(shots, $"{name}.png"));
                    frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }

                foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b is not RepeatButton && b.IsEffectivelyVisible && b.FindAncestorOfType<PageView>() is not null))
                {
                    if (button.Bounds.Height < 44)
                    {
                        problems.Add($"{name}: a button is only {button.Bounds.Height} high");
                    }
                }
            }

            Assert.NotNull(model.FirstStart);
            Shot("p-first");
            model.FirstStart = null;
            foreach (var width in new[] { 390, 1200 })
            {
                window.Width = width;
                Application.Current!.RequestedThemeVariant = width == 390 ? ThemeVariant.Light : ThemeVariant.Dark;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(width == 1200, model.IsWide);
                var prefix = width == 390 ? "p" : "d";
                foreach (var tab in model.Tabs)
                {
                    model.OpenTab(tab);
                    Shot($"{prefix}-{tab.Id}");
                }

                var camera = model.Devices.First(d => d.Id == "cam");
                (string Name, Page Page)[] pages =
                [
                    ("device", new DevicePage(model, "cam")), ("device-ports", new DevicePage(model, "nas", "Ports")),
                    ("device-control", new DevicePage(model, "nas", "Control")), ("results", new ResultsPage(model, ["nas", "cam"])),
                    ("ping", new PingPage(model)), ("trace", new TracePage(model)), ("dns", new DnsPage(model)), ("wake", new WakePage(model)),
                    ("speed", new SpeedPage(model)), ("wifi", new WifiPage(model)), ("people", new PeoplePage(model)), ("alerts", new AlertsPage(model)),
                    ("approval", new ApprovalPage(model)), ("cameras", new CamerasPage(model)), ("agent", new AgentPage(model)), ("network", new NetworkPage(model)),
                    ("scanning", new ScanningPage(model)), ("export", new ExportPage(model)), ("about", new AboutPage(model)),
                ];
                foreach (var (name, page) in pages)
                {
                    model.Show(page);
                    Assert.NotEmpty(page.Blocks);
                    Shot($"{prefix}-{name}");
                }

                model.OpenTab("devices");
                ScanSheet.Open(model, [camera]);
                Shot($"{prefix}-sheet-scan");
                model.ShowSheet(new EditSheet(model, camera));
                Shot($"{prefix}-sheet-edit");
                Assert.True(model.GoBack());
                Assert.Null(model.Sheet);
            }

            // Networks behind a VPN: added, selected, kept, removed.
            foreach (var wrong in new[] { "8.8.8.0/24", "10.0.0.0/8", "192.168.1.0/24", "x" })
            {
                Assert.Throws<InvalidOperationException>(() => model.AddRemoteNetwork("Wrong", wrong));
            }

            window.Width = 390;
            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            model.ShowSheet(new AddNetworkSheet(model));
            Shot("p-sheet-network");
            model.CloseSheet();
            var office = model.AddRemoteNetwork("Office", "10.0.20.0/24");
            model.SelectNetwork(office);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(model.Devices);
            Assert.Equal(office, Assert.Single(model.RemoteNetworks));
            Assert.Equal(Network, model.OwnNetwork);
            model.Show(new NetworkPage(model));
            Shot("p-network-remote");
            _ = model.RemoveRemoteNetworkAsync(office);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(model.RemoteNetworks);
            Assert.Equal(Network, model.Network);
            Assert.Equal(10, model.Devices.Count);

            // Android creates a new view when the app is started again. The old one must not stay connected to the model.
            window.Content = null;
            Assert.Null(view.DataContext);
            window.Content = new MainView { DataContext = model };
            Shot("p-second-view");
            Assert.Contains(window.GetVisualDescendants().OfType<PageView>(), p => p.DataContext == model.List);

            Assert.Empty(problems);
            window.Close();
            model.Dispose();
        }, TestContext.Current.CancellationToken);

        // Disposing waits for the UI thread, so it must not run on that thread.
        await Task.WhenAny(run);
        await Task.Run(session.Dispose, CancellationToken.None);
        await run;
        Directory.Delete(folder, true);
    }

    private static readonly LocalNetwork Network = new("Home Wi-Fi", IPAddress.Parse("192.168.1.31"), IPAddress.Parse("192.168.1.1"));

    private static void Seed(string folder)
    {
        using var store = new SqliteStore(Path.Combine(folder, "networkscanner.db"));
        var engine = new ScanEngine(new FakePlatform(), store);
        engine.Open(Network);
        void Add(string id, int ip, string name, string type, string vendor, string mac, int confidence, string[] evidence,
            bool online = true, bool isNew = false, params PortResult[] ports) => store.Save(new Device
            {
                Id = id,
                NetworkId = engine.NetworkId,
                Ip = $"192.168.1.{ip}",
                FoundName = name,
                FoundType = type,
                Vendor = vendor,
                Confidence = confidence,
                Mac = $"{mac}:A8:19:{ip:X2}",
                Evidence = [.. evidence],
                Online = online,
                IsNew = isNew,
                FirstSeen = DateTimeOffset.Now.AddHours(-3),
                LastSeen = DateTimeOffset.Now,
                Ports = [.. ports],
                PortsScannedAt = ports.Length > 0 ? DateTimeOffset.Now : null,
                PortProfile = "Quick",
                PortsClosed = 111 - ports.Length,
                IsGateway = ip == 1,
            });

        // Made-up devices. The pictures in README.md show them too.
        Add("router", 1, "Home router", "Router", "AVM", "3C:A6:2F", 95, ["Is the default gateway"], ports: [new(53, "DNS", "", false), new(443, "HTTPS", "TLS 1.3", false)]);
        Add("pi", 10, "Raspberry Pi", "Computer", "Raspberry Pi", "D8:3A:DD", 88, ["SSH is open"], ports: [new(22, "SSH", "OpenSSH 10.0", false)]);
        Add("nas", 20, "NAS", "Network storage", "Synology", "00:11:32", 96, ["Vendor makes network storage"], ports:
        [
            new(22, "SSH", "OpenSSH 8.2", false), new(80, "HTTP", "nginx", true), new(443, "HTTPS", "TLS 1.3", false),
            new(445, "SMB file sharing", "", false), new(5000, "HTTP", "Admin page, nginx", true),
        ]);
        Add("pc", 31, "Office PC", "Computer", "Intel", "A4:C3:F0", 94, ["Windows file sharing ports are open"]);
        Add("phone", 42, "Alex's phone", "Phone", "Samsung", "8C:79:F5", 85, ["The name says Android phone"]);
        Add("tv", 50, "Living room TV", "TV", "Samsung", "8C:79:F5", 93, ["mDNS offers video playback"]);
        Add("speaker", 52, "Kitchen speaker", "Speaker", "Sonos", "48:A6:B8", 99, ["Vendor is Sonos"]);
        Add("console", 60, "Game console", "Game console", "Nintendo", "94:58:CB", 78, ["Vendor is Nintendo"], online: false);
        Add("printer", 70, "Printer", "Printer", "Brother", "00:80:77", 98, ["A print port is open"], ports: [new(631, "IPP", "", false), new(9100, "Raw printing", "", true)]);
        Add("cam", 117, "", "Camera", "Hikvision", "BC:AD:28", 97, ["Answers ONVIF discovery", "A video stream port is open", "Vendor makes cameras"], isNew: true);
        store.AddEvent(engine.NetworkId, EventKinds.Left, "Game console left", "No answer in four searches", "console", false);
        store.AddEvent(engine.NetworkId, EventKinds.Joined, "Kitchen speaker joined", "192.168.1.52", "speaker", false);
        store.AddEvent(engine.NetworkId, EventKinds.Joined, "Unknown camera joined", "New device, 192.168.1.117", "cam", true);
        double[] downloads = [212, 198, 224, 187, 97, 205, 231, 236];
        for (var i = 0; i < downloads.Length; i++)
        {
            store.AddMeasurement(new Measurement(DateTimeOffset.Now.AddDays(i + 1 - downloads.Length), downloads[i], 41, 14, 2));
        }
    }
}
