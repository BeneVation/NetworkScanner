using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using NetworkScanner.Platform.Android;
using NetworkScanner.ViewModels;

namespace NetworkScanner.Android;

// No backup, because the database holds the devices of the user's home and the access token of the agent.
[Application(AllowBackup = false)]
public class Application : AvaloniaAndroidApplication<App>
{
    protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        App.Host = new AppHost(
            new AndroidPlatform(this, permission => MainActivity.Current?.RequestAsync(permission) ?? Task.FromResult(false)),
            FilesDir!.AbsolutePath);
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}
