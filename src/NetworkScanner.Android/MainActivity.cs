using Android.App;
using Android.Content.PM;
using Android.OS;
using Avalonia.Android;

namespace NetworkScanner.Android;

[Activity(
    Label = "NetworkScanner",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@mipmap/ic_launcher",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    private const int PermissionRequest = 1;
    private TaskCompletionSource<bool>? _permission;

    public static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
    }

    /// <summary>Asks for a permission unless it is granted already.</summary>
    public Task<bool> RequestAsync(string permission)
    {
        if (CheckSelfPermission(permission) == Permission.Granted)
        {
            return Task.FromResult(true);
        }

        _permission?.TrySetResult(false);
        _permission = new TaskCompletionSource<bool>();
        RequestPermissions([permission], PermissionRequest);
        return _permission.Task;
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == PermissionRequest)
        {
            _permission?.TrySetResult(grantResults is [Permission.Granted]);
        }
    }
}
