using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetworkScanner.Core;

namespace NetworkScanner.ViewModels;

/// <summary>
/// One part of a page, such as a row or a button. Pages are lists of blocks, and Views/Blocks.axaml says how each one looks.
/// </summary>
public abstract class Block : ObservableObject
{
    /// <summary>Two blocks with the same signature look the same and do the same.</summary>
    protected virtual string? Signature => null;

    /// <summary>Replaces only what changed, so that scroll position, focus and running taps survive an update.</summary>
    public static void Reconcile<T>(ObservableCollection<T> current, IReadOnlyList<T> next)
        where T : Block
    {
        for (var i = 0; i < next.Count; i++)
        {
            if (i >= current.Count)
            {
                current.Add(next[i]);
            }
            else if (!Same(current[i], next[i]))
            {
                current[i] = next[i];
            }
        }

        while (current.Count > next.Count)
        {
            current.RemoveAt(current.Count - 1);
        }
    }

    private static bool Same(Block a, Block b) =>
        ReferenceEquals(a, b) || (a.GetType() == b.GetType() && a.Signature is { } s && s == b.Signature);
}

public sealed class HeadingBlock(string text) : Block
{
    public string Text => text;

    protected override string Signature => text;
}

public sealed class ParagraphBlock(string text, bool small = false) : Block
{
    public string Text => text;

    public bool Small => small;

    protected override string Signature => text;
}

public sealed class RowBlock(string icon, string title, string? detail, IRelayCommand? command = null, string? key = null) : Block
{
    public string Icon => icon;

    public string Title => title;

    public string? Detail => detail;

    public IRelayCommand? Command => command;

    public string? End { get; init; }

    public bool Hot { get; init; }

    public bool Current { get; init; }

    /// <summary>Null when the row cannot be selected.</summary>
    public bool? Checked { get; init; }

    public bool ShowCheck => Checked is not null;

    public bool ShowChevron => command is not null && Checked is null;

    protected override string Signature => string.Join('\u001f', key, icon, title, detail, End, Hot, Current, Checked, command is null);
}

public sealed class OptionBlock(string title, string detail, bool selected, IRelayCommand command) : Block
{
    public string Title => title;

    public string Detail => detail;

    public bool Selected => selected;

    public IRelayCommand Command => command;

    protected override string Signature => $"{title}\u001f{detail}\u001f{selected}";
}

public sealed class ToggleBlock(string title, string? detail, bool value, IRelayCommand command) : Block
{
    public string Title => title;

    public string? Detail => detail;

    public bool Value => value;

    public IRelayCommand Command => command;

    protected override string Signature => $"{title}\u001f{detail}\u001f{value}";
}

public enum ButtonKind
{
    Normal,
    Primary,
    Danger,
}

public sealed class ButtonBlock(string text, IRelayCommand command, ButtonKind kind = ButtonKind.Normal, string? icon = null) : Block
{
    public string Text => text;

    public string? Icon => icon;

    public IRelayCommand Command => command;

    public bool IsPrimary => kind == ButtonKind.Primary;

    public bool IsDanger => kind == ButtonKind.Danger;

    protected override string Signature => $"{text}\u001f{kind}\u001f{icon}";

    public string Describe() => Signature;
}

public sealed class ButtonsBlock(params ButtonBlock[] buttons) : Block
{
    public IReadOnlyList<ButtonBlock> Buttons => buttons;

    protected override string Signature => string.Join('\u001e', buttons.Select(b => b.Describe()));
}

public sealed class NoteBlock(string icon, string text, bool hot = false, params ButtonBlock[] buttons) : Block
{
    public string Icon => icon;

    public string Text => text;

    public bool Hot => hot;

    public IReadOnlyList<ButtonBlock> Buttons => buttons;

    public bool HasButtons => buttons.Length > 0;

    protected override string Signature => $"{icon}\u001f{text}\u001f{hot}\u001f{string.Join('\u001e', buttons.Select(b => b.Describe()))}";
}

/// <summary>A text field. Pages keep one instance, so that typing survives an update.</summary>
public sealed partial class FieldBlock(string label, string value = "", string placeholder = "") : Block
{
    public string Label => label;

    public string Placeholder => placeholder;

    public bool Password { get; init; }

    public bool Multiline { get; init; }

    public char PasswordChar => Password ? '•' : '\0';

    public double MinHeight => Multiline ? 88 : 48;

    [ObservableProperty]
    public partial string Value { get; set; } = value;
}

public sealed partial class SearchBlock(string placeholder, Action changed, ButtonBlock? button = null) : Block
{
    public string Placeholder => placeholder;

    [ObservableProperty]
    public partial ButtonBlock? Button { get; set; } = button;

    [ObservableProperty]
    public partial string Value { get; set; } = string.Empty;

    public bool Matches(params string?[] texts) =>
        Value.Trim().Length == 0 || texts.Any(t => t?.Contains(Value.Trim(), StringComparison.CurrentCultureIgnoreCase) == true);

    partial void OnValueChanged(string value) => changed();
}

public sealed record Segment(string Text, bool Selected, IRelayCommand Command);

/// <summary>A choice shown side by side, or as scrolling chips.</summary>
public sealed class SegmentsBlock(bool chips, params Segment[] segments) : Block
{
    public bool Chips => chips;

    public int Columns => Math.Max(1, segments.Length);

    public IReadOnlyList<Segment> Segments => segments;

    protected override string Signature => $"{chips}{string.Join('\u001e', segments.Select(s => $"{s.Text}{s.Selected}"))}";
}

public sealed class FactsBlock(IReadOnlyList<LookupLine> lines) : Block
{
    public IReadOnlyList<LookupLine> Lines => lines;

    protected override string Signature => string.Join('\u001e', lines.Select(l => $"{l.Label}\u001f{l.Value}"));
}

public sealed class PortBlock(PortResult port, string ip, IRelayCommand command) : Block
{
    public IRelayCommand Command => command;

    public bool CanOpen => PortLink.For(ip, port) is not null;

    public int Port => port.Port;

    public string Service => port.Service;

    public string Banner => port.Banner;

    public bool Unencrypted => port.Unencrypted;

    protected override string Signature => $"{ip} {port}";
}

/// <summary>A large value with up to three smaller ones below it. Changes while a test runs.</summary>
public sealed partial class FiguresBlock : Block
{
    [ObservableProperty]
    public partial string Value { get; set; } = "–";

    [ObservableProperty]
    public partial string Unit { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Caption { get; set; } = string.Empty;

    /// <summary>0 to 100, or null to hide the bar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowProgress))]
    public partial double? Progress { get; set; }

    public bool ShowProgress => Progress is not null;

    [ObservableProperty]
    public partial IReadOnlyList<LookupLine> Figures { get; set; } = [];
}

public sealed partial class BarsBlock(string unit) : Block
{
    public string Unit => unit;

    /// <summary>Null is shown as a gap, for example a lost ping.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<double?> Values { get; set; } = [];

    [ObservableProperty]
    public partial string Caption { get; set; } = string.Empty;
}

public sealed class LevelBlock(string title, double percent, string detail) : Block
{
    public string Title => title;

    public double Percent => percent;

    public string Detail => detail;

    protected override string Signature => $"{title}\u001f{percent}\u001f{detail}";
}

public sealed class WifiBlock(IReadOnlyList<AccessPoint> points) : Block
{
    public IReadOnlyList<AccessPoint> Points => points;
}
