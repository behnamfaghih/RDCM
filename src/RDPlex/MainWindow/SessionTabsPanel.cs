using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace RDCM;

/// <summary>
/// The tabs. Home comes first and stays in view. When the others don't fit they get narrower, down to a width that still
/// shows what each one is; after that they scroll beside Home, one whole tab at a time, and the strip's list button shows
/// them all.
/// </summary>
public sealed class SessionTabsPanel : Panel, IScrollInfo
{
    private const double Narrowest = 196;
    private double[] _widths = [];
    private double _offset;
    private Size _viewport;
    private Visual? _pending;

    // As in WPF's own tab panel: Tab enters and leaves the tabs once, at the chosen one, and the arrow keys go between them.
    static SessionTabsPanel()
    {
        KeyboardNavigation.TabNavigationProperty.OverrideMetadata(typeof(SessionTabsPanel), new FrameworkPropertyMetadata(KeyboardNavigationMode.Once));
        KeyboardNavigation.DirectionalNavigationProperty.OverrideMetadata(typeof(SessionTabsPanel), new FrameworkPropertyMetadata(KeyboardNavigationMode.Cycle));
    }

    /// <summary>
    /// Left and Right go to the tab beside, in view or not. WPF would choose by distance, and a tab that has scrolled under
    /// Home is as near as Home itself.
    /// </summary>
    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key is not (Key.Left or Key.Right) || e.KeyboardDevice.Modifiers != ModifierKeys.None ||
            e.OriginalSource is not TabItem tab || InternalChildren.IndexOf(tab) is not (>= 0 and var index)) return;
        var count = InternalChildren.Count;
        e.Handled = InternalChildren[(index + (e.Key == Key.Right ? 1 : count - 1)) % count].Focus();
    }

    private double HomeWidth => _widths.Length > 0 ? _widths[0] : 0;

    /// <summary>One tab while the strip scrolls, when they all have the same width.</summary>
    private double Step => _widths.Length > 1 ? _widths[1] : 0;

    /// <summary>
    /// Each session tab's width: its own when all fit in <paramref name="room"/>, otherwise at most one shared width. When
    /// that would be less than <paramref name="narrowest"/>, all get the width that fills the room with whole tabs.
    /// </summary>
    internal static double[] Share(IReadOnlyList<double> wanted, double room, double narrowest)
    {
        if (wanted.Sum() <= room) return [.. wanted];
        // The tabs that need less than an equal share keep their width and leave the rest to the others.
        var (left, count) = (room, wanted.Count);
        foreach (var width in wanted.Order())
        {
            if (width > left / count) break;
            left -= width;
            count--;
        }
        var most = count == 0 ? 0 : left / count;
        return most >= narrowest ? [.. wanted.Select(width => Math.Min(width, most))]
            : [.. Enumerable.Repeat(Math.Max(narrowest, room / Math.Max(1, Math.Floor(room / narrowest))), wanted.Count)];
    }

    protected override Size MeasureOverride(Size available)
    {
        var before = (_viewport.Width, Step);
        var children = InternalChildren;
        var wanted = new double[children.Count];
        var narrowest = Narrowest * TextScale.WindowFactor;
        for (var index = 0; index < children.Count; index++)
        {
            children[index].Measure(new Size(double.PositiveInfinity, available.Height));
            wanted[index] = children[index].DesiredSize.Width;
            // With large text a state mark, a long label and the close button can need more than that together. The name
            // can give up all of its room, they can't. One more for the whole pixels.
            if (index > 0 && HeaderOf(children[index]) is { } header) narrowest = Math.Max(narrowest, wanted[index] - header.NameWanted + 1);
        }
        _widths = children.Count == 0 || double.IsInfinity(available.Width) ? wanted
            : [wanted[0], .. Share(wanted[1..], available.Width - wanted[0], narrowest).Select(OnPixel)];
        var height = 0d;
        for (var index = 0; index < children.Count; index++)
        {
            if (_widths[index] != wanted[index]) children[index].Measure(new Size(_widths[index], available.Height));
            height = Math.Max(height, children[index].DesiredSize.Height);
        }
        var extent = _widths.Sum();
        SetViewport(new Size(double.IsInfinity(available.Width) ? extent : available.Width, height));
        // The chosen tab stays in view in a wider or narrower window. Scrolled away by the user, it stays away.
        if (before != (_viewport.Width, Step)) _pending ??= children.OfType<TabItem>().FirstOrDefault(tab => tab.IsSelected);
        return new Size(Math.Min(extent, _viewport.Width), height);
    }

    private static TabHeaderPanel? HeaderOf(DependencyObject element)
    {
        if (element is TabHeaderPanel header) return header;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            if (HeaderOf(VisualTreeHelper.GetChild(element, index)) is { } found) return found;
        return null;
    }

    protected override Size ArrangeOverride(Size final)
    {
        SetViewport(final);
        if (_pending is { } visual)
        {
            _pending = null;
            MakeVisible(visual, Rect.Empty);
        }
        var left = 0d;
        for (var index = 0; index < InternalChildren.Count; index++)
        {
            var child = InternalChildren[index];
            var at = index == 0 ? 0 : left - _offset;
            child.Arrange(new Rect(at, 0, _widths[index], final.Height));
            // What has scrolled past Home's edge isn't drawn, and can't be clicked, over Home.
            var hidden = index == 0 ? 0 : HomeWidth - at;
            // Whole pixels can leave a few over at the end, too few for more than the next tab's edge.
            if (index > 1 && final.Width - at < _widths[index] / 2) hidden = _widths[index];
            child.Clip = hidden <= 0 ? null : new RectangleGeometry(new Rect(Math.Min(hidden, _widths[index]), 0, Math.Max(0, _widths[index] - hidden), final.Height));
            left += _widths[index];
        }
        return final;
    }

    /// <summary>
    /// Down to a whole pixel. WPF puts each tab on whole pixels anyway, and rounds up as often as down: the last tab in view
    /// then ended a pixel outside the strip, without the line at its edge.
    /// </summary>
    private double OnPixel(double width)
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return Math.Floor(width * scale + 0.001) / scale;
    }

    /// <summary>
    /// How far the strip scrolls when its tabs are <paramref name="beyond"/> wider than it: to a tab's edge, which can leave
    /// a pixel or two free at the end.
    /// </summary>
    private double Furthest(double beyond) => beyond <= 0.5 || Step <= 0 ? 0 : Math.Min(Math.Ceiling(beyond / Step - 0.001), _widths.Length - 2) * Step;

    /// <summary>The nearest offset, up to <paramref name="most"/>, that starts at a tab's edge.</summary>
    private double Whole(double offset, double most)
    {
        if (most <= 0 || Step <= 0) return 0;
        return Math.Clamp(Math.Round(offset / Step) * Step, 0, most);
    }

    private void SetViewport(Size viewport)
    {
        var extent = _widths.Sum();
        var most = Furthest(extent - viewport.Width);
        extent = most > 0 ? viewport.Width + most : Math.Min(extent, viewport.Width);
        var offset = Whole(_offset, most);
        if (viewport == _viewport && offset == _offset && ExtentWidth == extent) return;
        (_viewport, _offset, ExtentWidth) = (viewport, offset, extent);
        ScrollOwner?.InvalidateScrollInfo();
    }

    // ----- IScrollInfo: sideways only -----

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; }
    public double ExtentWidth { get; private set; }
    public double ExtentHeight => _viewport.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset;
    public double VerticalOffset => 0;

    public void SetHorizontalOffset(double offset)
    {
        var next = Whole(double.IsNaN(offset) ? 0 : offset, ExtentWidth - ViewportWidth);
        if (next == _offset) return;
        _offset = next;
        InvalidateArrange();
        ScrollOwner?.InvalidateScrollInfo();
    }

    /// <summary>Scrolls a tab wholly into the part of the strip beside Home.</summary>
    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        // A tab chosen as it's added or closed: its place isn't known until the strip is laid out again.
        if (_widths.Length != InternalChildren.Count || !IsMeasureValid)
        {
            _pending = visual;
            InvalidateMeasure();
            return rectangle;
        }
        for (var index = 1; index < InternalChildren.Count; index++)
        {
            var child = InternalChildren[index];
            if (!ReferenceEquals(child, visual) && !child.IsAncestorOf(visual)) continue;
            var left = _widths.Take(index).Sum();
            if (left - _offset < HomeWidth) SetHorizontalOffset(left - HomeWidth);
            else if (left + _widths[index] - _offset > ViewportWidth) SetHorizontalOffset(left + _widths[index] - ViewportWidth);
            break;
        }
        return rectangle;
    }

    public void SetVerticalOffset(double offset) { }
    public void LineLeft() => SetHorizontalOffset(_offset - Step);
    public void LineRight() => SetHorizontalOffset(_offset + Step);
    public void MouseWheelLeft() => LineLeft();
    public void MouseWheelRight() => LineRight();
    public void MouseWheelUp() => LineLeft();
    public void MouseWheelDown() => LineRight();
    public void PageLeft() => SetHorizontalOffset(_offset - ViewportWidth + HomeWidth);
    public void PageRight() => SetHorizontalOffset(_offset + ViewportWidth - HomeWidth);
    public void LineUp() { }
    public void LineDown() { }
    public void PageUp() { }
    public void PageDown() { }
}

/// <summary>
/// A tab's state, name, environment and close button, in that order. The name takes what the others leave. When the tab is
/// narrower than all of it, the name also gets the close button's place, except in the chosen tab, or while the pointer or
/// the keyboard is there: only then is that button shown.
/// </summary>
public sealed class TabHeaderPanel : Panel
{
    /// <summary>The most a name takes by itself. A tab that got more room than it asked for gives the rest to its name.</summary>
    private const double NameWidth = 180;

    public static readonly DependencyProperty IsCloseShownProperty = DependencyProperty.Register(
        nameof(IsCloseShown), typeof(bool), typeof(TabHeaderPanel), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool IsCloseShown { get => (bool)GetValue(IsCloseShownProperty); set => SetValue(IsCloseShownProperty, value); }

    private double _needed;

    /// <summary>The room the name asks for when the tab has no limit.</summary>
    internal double NameWanted { get; private set; }

    /// <summary>
    /// The strip gives each tab at least the room for all but its name. A narrow tab stays as wide as it was when only that
    /// grows (larger text, another state), so WPF wouldn't measure the strip again.
    /// </summary>
    private void Need(double width)
    {
        if (width == _needed) return;
        _needed = width;
        DependencyObject? parent = this;
        while (parent is not (null or SessionTabsPanel)) parent = VisualTreeHelper.GetParent(parent);
        (parent as SessionTabsPanel)?.InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        var (mark, name, badge, close) = (InternalChildren[0], (FrameworkElement)InternalChildren[1], InternalChildren[2], InternalChildren[3]);
        name.MaxWidth = NameWidth;
        var unlimited = new Size(double.PositiveInfinity, available.Height);
        foreach (UIElement child in InternalChildren) child.Measure(unlimited);
        NameWanted = name.DesiredSize.Width;
        var fixedWidth = mark.DesiredSize.Width + badge.DesiredSize.Width;
        Need(fixedWidth + close.DesiredSize.Width);
        var all = fixedWidth + name.DesiredSize.Width + close.DesiredSize.Width;
        if (all > available.Width)
            name.Measure(new Size(Math.Max(0, available.Width - fixedWidth - (IsCloseShown ? close.DesiredSize.Width : 0)), available.Height));
        else if (!double.IsInfinity(available.Width))
        {
            name.MaxWidth = NameWidth + available.Width - all;
            name.Measure(unlimited);
            all = fixedWidth + name.DesiredSize.Width + close.DesiredSize.Width;
        }
        return new Size(Math.Min(all, available.Width), InternalChildren.Cast<UIElement>().Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (left, close) = (0d, InternalChildren[3]);
        for (var index = 0; index < 3; index++)
        {
            var child = InternalChildren[index];
            child.Arrange(new Rect(left, 0, child.DesiredSize.Width, final.Height));
            left += child.DesiredSize.Width;
        }
        close.Arrange(new Rect(Math.Max(0, final.Width - close.DesiredSize.Width), 0, close.DesiredSize.Width, final.Height));
        return final;
    }
}
