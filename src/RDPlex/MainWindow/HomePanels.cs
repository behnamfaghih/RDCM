using System.Windows;
using System.Windows.Controls;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// The tab strip: the tabs first, then the buttons that follow them. The tabs give way when there isn't room, so the
/// buttons stay in view right after the last tab.
/// </summary>
public sealed class TabStripPanel : Panel
{
    protected override Size MeasureOverride(Size available)
    {
        var (width, height) = (0d, 0d);
        for (var index = InternalChildren.Count - 1; index >= 0; index--)
        {
            var child = InternalChildren[index];
            child.Measure(new Size(Math.Max(0, index == 0 ? available.Width - width : double.PositiveInfinity), available.Height));
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width), height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var others = InternalChildren.Cast<UIElement>().Skip(1).Sum(child => child.DesiredSize.Width);
        var left = 0d;
        foreach (UIElement child in InternalChildren)
        {
            var width = left == 0 && ReferenceEquals(child, InternalChildren[0]) ? Math.Clamp(final.Width - others, 0, child.DesiredSize.Width) : child.DesiredSize.Width;
            child.Arrange(new Rect(left, 0, width, final.Height));
            left += width;
        }
        return final;
    }
}

/// <summary>Cards of one width in rows, with equal gaps. A few cards keep the width they would have in a full row.</summary>
public sealed class CardPanel : Panel
{
    internal const double Gap = 12;
    private const double Narrowest = 200;
    private const int Most = 6;

    /// <summary>How many cards fit side by side.</summary>
    internal static int Columns(double width) => Math.Clamp((int)((width + Gap) / (Narrowest * Math.Max(1, TextScale.WindowFactor) + Gap)), 1, Most);

    protected override Size MeasureOverride(Size available)
    {
        var width = CardWidth(available.Width);
        var height = 0d;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        var rows = (int)Math.Ceiling(InternalChildren.Count / (double)Columns(available.Width));
        return new Size(available.Width, rows == 0 ? 0 : rows * height + (rows - 1) * Gap);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, width) = (Columns(final.Width), CardWidth(final.Width));
        var height = InternalChildren.Cast<UIElement>().Select(child => child.DesiredSize.Height).DefaultIfEmpty().Max();
        for (var index = 0; index < InternalChildren.Count; index++)
            InternalChildren[index].Arrange(new Rect(index % columns * (width + Gap), index / columns * (height + Gap), width, height));
        return final;
    }

    private static double CardWidth(double width) => Math.Max(0, (width - (Columns(width) - 1) * Gap) / Columns(width));
}

/// <summary>One line of details, the most useful first: those that fit whole, up to the first that doesn't.</summary>
public sealed class WholeDetails : Decorator
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(
        nameof(Parts), typeof(IReadOnlyList<string>), typeof(WholeDetails), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private readonly TextBlock _line = new() { VerticalAlignment = VerticalAlignment.Center };

    public WholeDetails()
    {
        _line.SetResourceReference(StyleProperty, "CaptionText");
        Child = _line;
    }

    public IReadOnlyList<string>? Parts
    {
        get => (IReadOnlyList<string>?)GetValue(PartsProperty);
        set => SetValue(PartsProperty, value);
    }

    protected override Size MeasureOverride(Size available)
    {
        var shown = "";
        foreach (var part in Parts ?? [])
        {
            _line.Text = shown.Length == 0 ? part : $"{shown} · {part}";
            _line.Measure(new Size(double.PositiveInfinity, available.Height));
            if (_line.DesiredSize.Width > available.Width) break;
            shown = _line.Text;
        }
        _line.Text = shown;
        _line.Measure(new Size(double.PositiveInfinity, available.Height));
        return _line.DesiredSize;
    }
}

/// <summary>
/// One line: a name, a detail such as its address and, in a compact row, its environment. The environment is always whole,
/// the name takes what it needs of the rest, and the detail shows only when all of it fits after the name, unless it can
/// itself make do with less.
/// </summary>
public sealed class NameLinePanel : Panel
{
    /// <summary>The detail gets what the name leaves, such as <see cref="WholeDetails"/>, which shows the parts that fit.</summary>
    public bool FitsDetail { get; set; }

    /// <summary>In less than this a detail is a letter or two and an ellipsis.</summary>
    private const double LeastDetail = 48;

    protected override Size MeasureOverride(Size available)
    {
        var (name, address, last) = Parts();
        last?.Measure(new Size(double.PositiveInfinity, available.Height));
        var lastWidth = last?.DesiredSize.Width ?? 0;
        var room = Math.Max(0, available.Width - lastWidth);
        name.Measure(new Size(room, available.Height));
        var left = Math.Max(0, room - name.DesiredSize.Width);
        address.Measure(new Size(!FitsDetail ? double.PositiveInfinity : left >= LeastDetail ? left : 0, available.Height));
        if (!FitsDetail && address.DesiredSize.Width > left) address.Measure(new Size(0, available.Height));
        var width = name.DesiredSize.Width + address.DesiredSize.Width + lastWidth;
        return new Size(double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width), InternalChildren.Cast<UIElement>().Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (name, address, last) = Parts();
        last?.Arrange(new Rect(Math.Max(0, final.Width - last.DesiredSize.Width), 0, last.DesiredSize.Width, final.Height));
        // Without room it isn't drawn at all: a text with no width still draws its ellipsis.
        address.Opacity = address.DesiredSize.Width > 0 ? 1 : 0;
        address.Arrange(new Rect(name.DesiredSize.Width, 0, address.DesiredSize.Width, final.Height));
        name.Arrange(new Rect(0, 0, name.DesiredSize.Width, final.Height));
        return final;
    }

    private (UIElement Name, UIElement Address, UIElement? Last) Parts() => (InternalChildren[0], InternalChildren[1], InternalChildren.Count > 2 ? InternalChildren[2] : null);
}
