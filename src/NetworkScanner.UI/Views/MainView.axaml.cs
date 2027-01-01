using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NetworkScanner.ViewModels;

namespace NetworkScanner.Views;

public partial class MainView : UserControl
{
    private const double WideFrom = 860;

    public MainView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            top.BackRequested += OnBack;
            ExportPage.SaveFile = (name, content) => SaveAsync(top, name, content);
            MainViewModel.OpenUri = link => OpenAsync(top, link);
            MainViewModel.CopyText = text => top.Clipboard?.SetTextAsync(text) ?? Task.CompletedTask;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } top)
        {
            top.BackRequested -= OnBack;
        }

        // When the app is left and started again, Android creates a new view for the same model and drops this one.
        // It must let go of the model. Otherwise it reacts to every change while the garbage collector takes it apart,
        // and Avalonia fails with "Collection listener not registered".
        DataContext = null;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        SheetFrame.MaxHeight = e.NewSize.Height * 0.92;
        Arrange(e.NewSize.Width >= WideFrom);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Arrange(Bounds.Width >= WideFrom);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && DataContext is MainViewModel model)
        {
            e.Handled = model.GoBack();
        }
    }

    private static async Task<bool> OpenAsync(TopLevel top, Uri link)
    {
        if (OperatingSystem.IsWindows())
        {
            // Windows has its own programs for these two, but no link type.
            if (link.Scheme == "smb")
            {
                Process.Start("explorer.exe", $@"\\{link.Host}");
                return true;
            }

            if (link.Scheme == "rdp")
            {
                Process.Start("mstsc.exe", $"/v:{link.Host}:{link.Port}");
                return true;
            }

            // Otherwise Windows would offer to search the Store.
            using var type = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(link.Scheme);
            if (type?.GetValue("URL Protocol") is null)
            {
                return false;
            }
        }

        return await top.Launcher.LaunchUriAsync(link);
    }

    private static async Task<bool> SaveAsync(TopLevel top, string name, byte[] content)
    {
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = name });
        if (file is null)
        {
            return false;
        }

        await using var stream = await file.OpenWriteAsync();
        await stream.WriteAsync(content);
        return true;
    }

    /// <summary>Side by side on wide screens. On a phone the detail page covers the list, which keeps its scroll position.</summary>
    private void Arrange(bool wide)
    {
        Panes.ColumnDefinitions = new ColumnDefinitions(wide ? "420,Auto,*" : "*,Auto,0");
        Grid.SetColumn(DetailPane, wide ? 2 : 0);
        DetailPane.ShowBack = !wide;
        SheetFrame.VerticalAlignment = wide ? Avalonia.Layout.VerticalAlignment.Center : Avalonia.Layout.VerticalAlignment.Bottom;
        SheetFrame.CornerRadius = wide ? new CornerRadius(24) : new CornerRadius(24, 24, 0, 0);
        if (DataContext is MainViewModel model)
        {
            model.IsWide = wide;
        }
    }

    private void OnBack(object? sender, RoutedEventArgs e) => e.Handled = DataContext is MainViewModel model && model.GoBack();

    private void CloseSheet(object? sender, PointerPressedEventArgs e) => (DataContext as MainViewModel)?.CloseSheet();

    private void KeepSheet(object? sender, PointerPressedEventArgs e) => e.Handled = true;
}
