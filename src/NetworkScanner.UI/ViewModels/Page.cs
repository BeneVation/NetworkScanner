using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NetworkScanner.ViewModels;

/// <summary>A screen, a list on the left side, or a sheet.</summary>
public abstract partial class Page(MainViewModel app, string title) : ObservableObject
{
    public MainViewModel App => app;

    /// <summary>Lists of the main tabs have a coloured header and no back button.</summary>
    public bool IsRoot { get; protected init; }

    public ObservableCollection<Block> Blocks { get; } = [];

    /// <summary>Buttons that stay visible at the bottom, within reach of the thumb.</summary>
    public ObservableCollection<ButtonBlock> Dock { get; } = [];

    [ObservableProperty]
    public partial string Title { get; set; } = title;

    [ObservableProperty]
    public partial string? Subtitle { get; set; }

    /// <summary>Icon button in the header.</summary>
    [ObservableProperty]
    public partial ButtonBlock? HeaderButton { get; set; }

    [ObservableProperty]
    public partial AddressMapModel? Map { get; set; }

    public void Refresh()
    {
        Prepare();
        Block.Reconcile(Blocks, [.. Build()]);
        Block.Reconcile(Dock, [.. BuildDock()]);
    }

    /// <summary>Called once when the page is shown.</summary>
    public virtual void Opened()
    {
    }

    /// <summary>Called when the page is left. Stops everything the page has started.</summary>
    public virtual void Closed()
    {
    }

    protected virtual void Prepare()
    {
    }

    protected abstract IEnumerable<Block> Build();

    protected virtual IEnumerable<ButtonBlock> BuildDock() => [];

    protected IRelayCommand Do(Action action) => new RelayCommand(() =>
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            app.ShowError(e);
        }
    });

    protected IRelayCommand DoAsync(Func<Task> action) => new AsyncRelayCommand(async () =>
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // The user stopped it.
        }
        catch (Exception e)
        {
            app.ShowError(e);
        }
    });

    protected ButtonBlock Primary(string text, Action action, string? icon = null) => new(text, Do(action), ButtonKind.Primary, icon);

    protected ButtonBlock Plain(string text, Action action, string? icon = null) => new(text, Do(action), ButtonKind.Normal, icon);

    protected ButtonBlock Danger(string text, Action action, string? icon = null) => new(text, Do(action), ButtonKind.Danger, icon);

    protected ToggleBlock Toggle(string title, string? detail, bool value, Action<bool> set) => new(title, detail, value, Do(() =>
    {
        set(!value);
        Refresh();
    }));

    protected NoteBlock NeedsAgent(string text) =>
        new("lock", $"Needs a paired agent. {text}", false, Primary("Pair an agent", () => app.ShowSheet(new PairSheet(app))));
}

/// <param name="States">0 free, 1 checked, 2 online, 3 new, 4 no answer. One entry per address.</param>
public sealed record AddressMapModel(byte[] States, string Caption, bool ShowKey);
