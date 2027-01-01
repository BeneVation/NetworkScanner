using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace NetworkScanner.Views;

public partial class PageView : UserControl
{
    public static readonly StyledProperty<bool> ShowBackProperty = AvaloniaProperty.Register<PageView, bool>(nameof(ShowBack), true);

    public PageView() => InitializeComponent();

    public bool ShowBack
    {
        get => GetValue(ShowBackProperty);
        set => SetValue(ShowBackProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowBackProperty && BackButton is not null)
        {
            BackButton.IsVisible = ShowBack;
        }
        else if (change.Property == DataContextProperty && Scroller is not null)
        {
            Scroller.Offset = default;
        }
    }
}

public static class Converters
{
    /// <summary>A value without a unit is a code, which needs more room than a number.</summary>
    public static IValueConverter HeroSize { get; } = new FuncValueConverter<string?, double>(unit => string.IsNullOrEmpty(unit) ? 30 : 64);
}
