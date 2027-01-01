using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NetworkScanner.Core;
using NetworkScanner.ViewModels;

namespace NetworkScanner.Views;

/// <summary>Base for drawn parts. Colours come from the theme.</summary>
public abstract class Drawing : Control
{
    protected Drawing() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    protected IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    private static readonly FontFamily Inter = new("fonts:Inter#Inter, $Default");

    protected static FormattedText Text(string text, IBrush brush, double size = 14, FontWeight weight = FontWeight.Normal) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(Inter, weight: weight), size, brush);
}

/// <summary>Every address of the network as one square.</summary>
public sealed class AddressMap : Drawing
{
    public static readonly StyledProperty<AddressMapModel?> ModelProperty = AvaloniaProperty.Register<AddressMap, AddressMapModel?>(nameof(Model));

    private const int Columns = 32;
    private const double Gap = 3;
    private const double KeyHeight = 26;
    private static readonly IBrush Free = new SolidColorBrush(Color.Parse("#1E3569"));
    private static readonly IBrush Checked = new SolidColorBrush(Color.Parse("#35508E"));
    private static readonly IBrush New = new SolidColorBrush(Color.Parse("#FF4D88"));
    private static readonly IBrush Label = new SolidColorBrush(Color.Parse("#DBE3F8"));
    private static readonly IPen Missing = new Pen(new SolidColorBrush(Color.Parse("#A9B9E4")), 1.5);

    static AddressMap()
    {
        AffectsRender<AddressMap>(ModelProperty);
        AffectsMeasure<AddressMap>(ModelProperty);
    }

    public AddressMapModel? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Model is not { } model)
        {
            return;
        }

        var size = Cell(Bounds.Width);
        for (var i = 0; i < model.States.Length; i++)
        {
            var cell = new Rect(i % Columns * (size + Gap), i / Columns * (size + Gap), size, size);
            DrawState(context, model.States[i], cell);
        }

        var y = (Rows(model) * (size + Gap)) + 6;
        var x = 0.0;
        if (model.ShowKey)
        {
            foreach (var (state, name) in new (byte, string)[] { (2, "Online"), (3, "New"), (4, "No answer") })
            {
                var text = Text(name, Label);
                DrawState(context, state, new Rect(x, y + 4, 10, 10));
                context.DrawText(text, new Point(x + 16, y));
                x += text.Width + 30;
            }
        }

        var caption = Text(model.Caption, Label);
        if (x + caption.Width <= Bounds.Width)
        {
            context.DrawText(caption, new Point(x, y));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width;
        return new Size(width, Model is null ? 0 : (Rows(Model) * (Cell(width) + Gap)) + KeyHeight);
    }

    private static double Cell(double width) => Math.Max(2, (width - (Gap * (Columns - 1))) / Columns);

    private static int Rows(AddressMapModel model) => (model.States.Length + Columns - 1) / Columns;

    private static void DrawState(DrawingContext context, byte state, Rect cell)
    {
        if (state == 4)
        {
            context.DrawRectangle(null, Missing, cell.Deflate(0.75), 2, 2);
        }
        else
        {
            context.DrawRectangle(state switch { 0 => Free, 1 => Checked, 2 => Brushes.White, _ => New }, null, cell, 2, 2);
        }
    }
}

/// <summary>One series of bars. Touching or hovering a bar shows its value.</summary>
public sealed class BarChart : Drawing
{
    public static readonly StyledProperty<IReadOnlyList<double?>> ValuesProperty =
        AvaloniaProperty.Register<BarChart, IReadOnlyList<double?>>(nameof(Values), []);

    public static readonly StyledProperty<string> UnitProperty = AvaloniaProperty.Register<BarChart, string>(nameof(Unit), string.Empty);

    public static readonly StyledProperty<string> CaptionProperty = AvaloniaProperty.Register<BarChart, string>(nameof(Caption), string.Empty);

    private const double PlotHeight = 150;
    private int? _active;

    static BarChart() => AffectsRender<BarChart>(ValuesProperty, UnitProperty, CaptionProperty);

    public IReadOnlyList<double?> Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public string Unit
    {
        get => GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public string Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    private double Step => Math.Min(48, Bounds.Width / Math.Max(1, Values.Count));

    public override void Render(DrawingContext context)
    {
        // Makes the empty area react to the pointer too.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var top = Scale(Values.OfType<double>().DefaultIfEmpty(0).Max());
        var blue = Brush("Blue");
        var lost = new Pen(Brush("Hot"), 2, DashStyle.Dash);
        for (var i = 0; i < Values.Count; i++)
        {
            var width = Math.Max(1, Step - 2);
            if (Values[i] is { } value)
            {
                var height = Math.Max(2, value / top * PlotHeight);
                using (context.PushOpacity(_active == i ? 0.55 : 1))
                {
                    context.DrawRectangle(blue, null, new RoundedRect(
                        new Rect(i * Step, PlotHeight - height, width, height), Math.Min(4, width / 2), Math.Min(4, width / 2), 0, 0));
                }
            }
            else
            {
                context.DrawLine(lost, new Point((i * Step) + (width / 2), 0), new Point((i * Step) + (width / 2), PlotHeight));
            }
        }

        context.DrawLine(new Pen(Brush("Line")), new Point(0, PlotHeight), new Point(Bounds.Width, PlotHeight));
        var text = _active is { } active && active < Values.Count
            ? $"{active + 1} of {Values.Count}: {(Values[active] is { } v ? $"{v:0.#} {Unit}" : "no answer")}"
            : Values.Count == 0 ? Caption : $"{Caption} Scale 0 to {top:0.#} {Unit}.";
        var label = Text(text, Brush("Muted"));
        label.MaxTextWidth = Math.Max(1, Bounds.Width);
        context.DrawText(label, new Point(0, PlotHeight + 8));
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 300 : availableSize.Width, PlotHeight + 50);

    protected override void OnPointerPressed(PointerPressedEventArgs e) => Activate(e);

    protected override void OnPointerMoved(PointerEventArgs e) => Activate(e);

    protected override void OnPointerExited(PointerEventArgs e)
    {
        _active = null;
        InvalidateVisual();
    }

    /// <summary>The next round number above the largest value.</summary>
    private static double Scale(double max)
    {
        if (max <= 0)
        {
            return 1;
        }

        var power = Math.Pow(10, Math.Floor(Math.Log10(max)));
        return new[] { 1, 2, 5, 10 }.Select(f => f * power).First(v => v >= max);
    }

    private void Activate(PointerEventArgs e)
    {
        var index = (int)(e.GetPosition(this).X / Step);
        int? active = index >= 0 && index < Values.Count ? index : null;
        if (active != _active)
        {
            _active = active;
            InvalidateVisual();
        }
    }
}

/// <summary>Networks as humps: the position is the channel, the height is the signal.</summary>
public sealed class WifiChart : Drawing
{
    public static readonly StyledProperty<IReadOnlyList<AccessPoint>> PointsProperty =
        AvaloniaProperty.Register<WifiChart, IReadOnlyList<AccessPoint>>(nameof(Points), []);

    private const int MostLabels = 5;

    static WifiChart() => AffectsRender<WifiChart>(PointsProperty);

    public IReadOnlyList<AccessPoint> Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Points.Count == 0)
        {
            return;
        }

        var is24 = Points[0].Band == "2.4";
        var spread = is24 ? 2.0 : 3.0;
        var low = is24 ? -1 : Points.Min(p => p.Channel) - 6;
        var high = is24 ? 15 : Points.Max(p => p.Channel) + 6;
        var floor = Bounds.Height - 24;
        double X(double channel) => (channel - low) / (high - low) * Bounds.Width;
        double Y(int signal) => 24 + (Math.Clamp((-30.0 - signal) / 70, 0, 0.95) * (floor - 24));

        // Weak networks first, the own network on top.
        foreach (var p in Points.OrderBy(p => p.Connected).ThenBy(p => p.Signal))
        {
            var brush = Brush(p.Connected ? "Blue" : "Muted");
            var shape = new StreamGeometry();
            using (var path = shape.Open())
            {
                path.BeginFigure(new Point(X(p.Channel - spread), floor), true);
                path.QuadraticBezierTo(new Point(X(p.Channel), (2 * Y(p.Signal)) - floor), new Point(X(p.Channel + spread), floor));
                path.EndFigure(false);
            }

            using (context.PushOpacity(0.15))
            {
                context.DrawGeometry(brush, null, shape);
            }

            context.DrawGeometry(null, new Pen(brush, p.Connected ? 2.5 : 1.5), shape);
        }

        context.DrawLine(new Pen(Brush("Line")), new Point(0, floor), new Point(Bounds.Width, floor));
        var taken = new List<Rect>();
        foreach (var p in Points.OrderByDescending(p => p.Connected).ThenByDescending(p => p.Signal).Where(p => p.Ssid.Length > 0).Take(MostLabels))
        {
            var text = Text(p.Ssid, Brush(p.Connected ? "Ink" : "Muted"), 13, p.Connected ? FontWeight.SemiBold : FontWeight.Normal);
            text.MaxTextWidth = 130;
            text.MaxLineCount = 1;
            text.Trimming = TextTrimming.CharacterEllipsis;
            var place = new Rect(Math.Clamp(X(p.Channel) - (text.Width / 2), 0, Math.Max(0, Bounds.Width - text.Width)), Y(p.Signal) - 20, text.Width, 16);

            // The list below names every network, so a label without room is left out.
            if (!taken.Any(t => t.Intersects(place)))
            {
                taken.Add(place);
                context.DrawText(text, place.TopLeft);
            }
        }

        var next = double.MinValue;
        foreach (var channel in is24 ? Enumerable.Range(1, 13) : Points.Select(p => p.Channel).Distinct().Order())
        {
            var text = Text(channel.ToString(), Brush("Muted"), 13);
            var x = X(channel) - (text.Width / 2);
            if (x > next)
            {
                context.DrawText(text, new Point(x, floor + 5));
                next = x + text.Width + 4;
            }
        }
    }
}
