using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NetworkScanner.ViewModels;
using NetworkScanner.Views;

namespace NetworkScanner;

public partial class App : Application
{
    /// <summary>Set by the platform entry point before the framework starts.</summary>
    public static AppHost? Host { get; set; }

    public override void Initialize()
    {
        // The texts are English, so numbers must not follow the system language.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        this.AttachDeveloperTools();
#endif
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Host is { } host)
        {
            // One model for the whole process: Android can create the view several times.
            var model = new MainViewModel(host);
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.MainWindow = new MainWindow { DataContext = model };
                desktop.Exit += (_, _) => model.Dispose();
            }
            else if (ApplicationLifetime is IActivityApplicationLifetime activity)
            {
                activity.MainViewFactory = () => new MainView { DataContext = model };
            }
            else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            {
                singleView.MainView = new MainView { DataContext = model };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
