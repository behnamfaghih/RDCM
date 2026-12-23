using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Application = System.Windows.Application;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Windows.Size;

/// <summary>
/// The layout rules every RDPlex window has to keep: what a person sees at once when a window is
/// careless. It reads the arranged visual tree only, so it needs no picture and gives the same answer on every machine.
/// Each problem is one line that names the element and the measurement.
/// </summary>
internal static class LayoutAudit
{
    /// <summary>Layout rounding moves an edge by up to one physical pixel; at 100% that is one DIP.</summary>
    private const double Tolerance = 1.01;
    /// <summary>Buttons further apart than this belong to different groups of the same bar.</summary>
    private const double GroupGap = 40;

    public static List<string> Problems(FrameworkElement root, bool pagesMustFit = false)
    {
        var found = new List<string>();
        var items = new List<Item>();
        Collect(root, root, new Rect(root.RenderSize), null, false, items);
        Text(items, found);
        Clipping(items, found);
        Edges(items, found);
        Buttons(items, found);
        SpokenNames(items, found);
        Overlaps(items, found);
        Labels(items, found);
        MainButton(items, found);
        FocusBoxes(items, found);
        if (ThemeManager.SimulateHighContrast) SelectionColours(items, found);
        if (pagesMustFit) Pages(items, found);
        return found.Distinct().ToList();
    }

    /// <summary>A visible element: its bounds, what its ancestors leave of it, and the scroller that can bring the rest into view.</summary>
    private sealed record Item(FrameworkElement Element, Rect Bounds, Rect Shown, ScrollViewer? Scroller, bool InsideControl);

    private static void Collect(DependencyObject node, FrameworkElement root, Rect clip, ScrollViewer? scroller, bool insideControl, List<Item> items)
    {
        if (node is UIElement { IsVisible: false } or UIElement { Opacity: 0 }) return;
        if (node is FrameworkElement element && element.RenderSize is { Width: > 0, Height: > 0 })
        {
            GeneralTransform transform = ReferenceEquals(element, root) ? Transform.Identity : element.TransformToAncestor(root);
            var bounds = transform.TransformBounds(new Rect(element.RenderSize));
            if (VisualTreeHelper.GetClip(element) is { } own) clip = Rect.Intersect(clip, transform.TransformBounds(own.Bounds));
            if (element.ClipToBounds) clip = Rect.Intersect(clip, bounds);
            items.Add(new Item(element, bounds, Rect.Intersect(bounds, clip), scroller, insideControl));
            if (element is ScrollContentPresenter && element.TemplatedParent is ScrollViewer viewer)
            {
                clip = Rect.Intersect(clip, bounds);
                // A field that shows everything it holds scrolls with its page.
                if (scroller is null || viewer.ScrollableHeight > 0 || viewer.ScrollableWidth > 0) scroller = viewer;
            }
            if (IsControl(element)) insideControl = true;
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        {
            Collect(VisualTreeHelper.GetChild(node, index), root, clip, scroller, insideControl, items);
        }
    }

    // ----- Text that is cut off, or shortened with no way to read the rest -----

    private static void Text(List<Item> items, List<string> found)
    {
        foreach (var item in items)
        {
            if (item.Element is not TextBlock block || IsIcon(block)) continue;
            var text = TextOf(block);
            if (string.IsNullOrWhiteSpace(text)) continue;
            var wraps = block.TextWrapping != TextWrapping.NoWrap;
            var natural = Measure(block, text, wraps ? block.ActualWidth : double.PositiveInfinity);
            var tooWide = !wraps && natural.Width > block.ActualWidth + Tolerance + 1;
            var tooTall = wraps && natural.Height > block.ActualHeight + Tolerance + 1;
            if (!tooWide && !tooTall) continue;
            if (block.TextTrimming != TextTrimming.None && HasToolTip(block)) continue;
            var kind = block.TextTrimming != TextTrimming.None ? "text shortened without a tooltip" : "text cut off";
            found.Add($"{kind}: {Name(block)} needs {natural.Width:0}x{natural.Height:0}, has {block.ActualWidth:0}x{block.ActualHeight:0}");
        }
    }

    private static Size Measure(TextBlock block, string text, double width)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, System.Windows.Media.Brushes.Black,
            null, TextOptions.GetTextFormattingMode(block), VisualTreeHelper.GetDpi(block).PixelsPerDip);
        if (!double.IsNaN(block.LineHeight)) formatted.LineHeight = block.LineHeight;
        if (!double.IsInfinity(width)) formatted.MaxTextWidth = Math.Max(1, width + 1); // One DIP absorbs layout rounding.
        return new Size(formatted.WidthIncludingTrailingWhitespace, formatted.Height);
    }

    private static bool HasToolTip(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { ToolTip: not null }) return true;
        }
        return false;
    }

    // ----- High Contrast: what is drawn on the selection colour uses the selection's text colour -----

    private static void SelectionColours(List<Item> items, List<string> found)
    {
        foreach (var item in items)
        {
            var brush = item.Element switch
            {
                TextBlock block when !string.IsNullOrWhiteSpace(TextOf(block)) => block.Foreground,
                System.Windows.Shapes.Shape shape => shape.Fill ?? shape.Stroke,
                _ => null
            };
            if (brush is not SolidColorBrush { Color: { A: > 0 } colour } || BehindIt(item.Element) is not { } behind) continue;
            if (colour == behind) found.Add($"High Contrast: {Name(item.Element)} has the colour of what is behind it, {colour}");
            if (behind != System.Windows.SystemColors.HighlightColor) continue;
            if (colour == System.Windows.SystemColors.HighlightTextColor || colour == System.Windows.SystemColors.GrayTextColor) continue;
            found.Add($"High Contrast: {Name(item.Element)} is {colour} on the selection colour, not the selection's text colour");
        }
    }

    /// <summary>The colour an element is drawn on: that of what holds it, or of what a panel painted under it before.</summary>
    private static System.Windows.Media.Color? BehindIt(Visual element)
    {
        var below = element;
        for (var node = VisualTreeHelper.GetParent(element) as Visual; node is not null; (below, node) = (node, VisualTreeHelper.GetParent(node) as Visual))
        {
            for (var index = VisualTreeHelper.GetChildrenCount(node) - 1; index >= 0; index--)
            {
                if (VisualTreeHelper.GetChild(node, index) is not Border { IsVisible: true } border || ReferenceEquals(border, below)) continue;
                if (node is Panel panel && panel.Children.IndexOf(border) < panel.Children.IndexOf((UIElement)below) && Opaque(border.Background) is { } under &&
                    border.TransformToVisual(node).TransformBounds(new Rect(border.RenderSize)).Contains(
                        element.TransformToVisual(node).Transform(new System.Windows.Point(1, ((FrameworkElement)element).ActualHeight / 2)))) return under;
            }
            var brush = node switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                _ => null
            };
            if (Opaque(brush) is { } colour) return colour;
        }
        return null;

        static System.Windows.Media.Color? Opaque(System.Windows.Media.Brush? brush) => brush is SolidColorBrush { Color: { A: 255 } colour } ? colour : null;
    }

    // ----- Controls and text that something else cuts -----

    private static void Clipping(List<Item> items, List<string> found)
    {
        foreach (var item in items)
        {
            var isText = item.Element is TextBlock block && !IsIcon(block) && !string.IsNullOrWhiteSpace(TextOf(block));
            // Text counts wherever it is: a list's item or a button can be narrower than its words.
            if (!isText && (item.InsideControl ? item.Element is not ButtonBase || IsTemplatePart(item.Element) : !IsControl(item.Element))) continue;
            var lostWidth = item.Bounds.Width - (item.Shown.IsEmpty ? 0 : item.Shown.Width);
            var lostHeight = item.Bounds.Height - (item.Shown.IsEmpty ? 0 : item.Shown.Height);
            if (item.Scroller is { } scroller)
            {
                // Scrolled out of view isn't cut off.
                if (scroller.ScrollableHeight > 0) lostHeight = 0;
                if (scroller.ScrollableWidth > 0) lostWidth = 0;
                if (item.Shown.IsEmpty && (scroller.ScrollableHeight > 0 || scroller.ScrollableWidth > 0)) continue;
            }
            if (lostWidth > Tolerance || lostHeight > Tolerance)
            {
                found.Add($"cut off: {Name(item.Element)} loses {Math.Max(0, lostWidth):0.#} of {item.Bounds.Width:0.#} wide, {Math.Max(0, lostHeight):0.#} of {item.Bounds.Height:0.#} tall");
            }
        }
    }

    // ----- One row, one height, one baseline, equal gaps -----

    private static void Buttons(List<Item> items, List<string> found)
    {
        var buttons = items.Where(item => item.Element is ButtonBase and not RepeatButton && !IsTemplatePart(item.Element)).ToList();
        foreach (var group in buttons.GroupBy(item => FooterOf(item.Element) ?? VisualTreeHelper.GetParent(item.Element) as Panel))
        {
            // Tags in a tag field are its value, in as many rows as they need, not a row of actions.
            if (group.Key is null || group.Count() < 2 || IsIn<TagField>(group.Key)) continue;
            // Check boxes and buttons down a form aren't a row of buttons.
            if (group.Key is StackPanel { Orientation: System.Windows.Controls.Orientation.Vertical }) continue;
            // A footer is one row whatever panels it is made of. Elsewhere, a grid's rows are separate groups.
            var rows = group.Key is Grid
                ? group.GroupBy(item => Grid.GetRow(item.Element)).Select(set => set.ToList())
                : [group.ToList()];
            foreach (var row in rows)
            {
                ButtonRow(row, group.Key is Border ? "footer" : $"{group.Key.GetType().Name} '{group.Key.Name}'", items, found);
            }
        }
    }

    /// <summary>Voice control finds a button by the words on it, so its accessible name has to contain them.</summary>
    private static void SpokenNames(List<Item> items, List<string> found)
    {
        foreach (var item in items)
        {
            if (item.Element is not ButtonBase { Content: string content } button || !content.Any(char.IsLetter)) continue;
            // The access key's mark, a number after the words and the dots of a command that asks for more aren't spoken.
            var words = System.Text.RegularExpressions.Regex.Replace(content.Replace("_", ""), @" · \d+$", "").TrimEnd('…', '.').Trim();
            var name = UIElementAutomationPeer.CreatePeerForElement(button)?.GetName() ?? "";
            if (!name.Contains(words, StringComparison.CurrentCultureIgnoreCase)) found.Add($"button named differently from its words: \"{words}\" is called \"{name}\"");
        }
    }

    private static void ButtonRow(List<Item> row, string where, List<Item> items, List<string> found)
    {
        if (row.Count < 2) return;
        var ordered = row.OrderBy(item => item.Bounds.Left).ToList();
        var first = ordered[0].Bounds;
        // Buttons one below the other are a column, except in a footer: there it is a row that wrapped.
        if (where != "footer" && row.All(item => Math.Abs(item.Bounds.Left - first.Left) <= Tolerance && Math.Abs(item.Bounds.Width - first.Width) <= Tolerance))
        {
            Gaps([.. row.OrderBy(item => item.Bounds.Top)], item => item.Bounds.Top, item => item.Bounds.Bottom, where, items, found, vertical: true);
            return;
        }
        foreach (var item in ordered.Skip(1))
        {
            var bounds = item.Bounds;
            if (bounds.Top >= first.Bottom - Tolerance || bounds.Bottom <= first.Top + Tolerance)
            {
                found.Add($"button on a second row in the {where}: {Name(item.Element)} at y {bounds.Top:0.#}, {Name(ordered[0].Element)} at y {first.Top:0.#}");
            }
            else if (Math.Abs(bounds.Height - first.Height) > Tolerance)
            {
                found.Add($"button heights differ in the {where}: {Name(item.Element)} is {bounds.Height:0.#}, {Name(ordered[0].Element)} is {first.Height:0.#}");
            }
            else if (Math.Abs(bounds.Top + bounds.Bottom - first.Top - first.Bottom) / 2 > Tolerance)
            {
                found.Add($"button baselines differ in the {where}: {Name(item.Element)} at y {bounds.Top:0.#}, {Name(ordered[0].Element)} at y {first.Top:0.#}");
            }
        }
        Gaps(ordered, item => item.Bounds.Left, item => item.Bounds.Right, where, items, found, vertical: false);
    }

    private static void Gaps(List<Item> ordered, Func<Item, double> start, Func<Item, double> end, string where, List<Item> items,
        List<string> found, bool vertical)
    {
        double? expected = null;
        for (var index = 1; index < ordered.Count; index++)
        {
            var (before, after) = (ordered[index - 1], ordered[index]);
            var gap = start(after) - end(before);
            if (gap > GroupGap || gap < -Tolerance) continue; // Another group, or an overlap, which has its own rule.
            // A divider, icon or text between two buttons is a deliberate break.
            if (items.Any(item => item.Element is Border or TextBlock or System.Windows.Shapes.Shape && Between(item, before, after, start, end, vertical))) continue;
            expected ??= gap;
            if (Math.Abs(gap - expected.Value) > Tolerance)
            {
                found.Add($"uneven button gaps in the {where}: {gap:0.#} before {Name(after.Element)}, {expected:0.#} elsewhere");
            }
        }
    }

    // ----- Borders that lose a pixel -----

    /// <summary>A border that something cuts by less than the tolerance above: one side of the box is then thinner than the others.</summary>
    private static void Edges(List<Item> items, List<string> found)
    {
        const double least = 0.3;
        foreach (var item in items)
        {
            if (item.Element is not Border { BorderBrush: SolidColorBrush { Color.A: > 0 }, BorderThickness: var edge } border || item.Shown.IsEmpty) continue;
            var left = edge.Left > 0 ? item.Shown.Left - item.Bounds.Left : 0;
            var right = edge.Right > 0 ? item.Bounds.Right - item.Shown.Right : 0;
            // While something scrolls, its first and last row may be cut.
            var whole = item.Scroller is not { ScrollableHeight: > 0 };
            var top = edge.Top > 0 && whole ? item.Shown.Top - item.Bounds.Top : 0;
            var bottom = edge.Bottom > 0 && whole ? item.Bounds.Bottom - item.Shown.Bottom : 0;
            var most = new[] { left, right, top, bottom }.Max();
            if (most > least && most <= Tolerance) found.Add($"border cut by {most:0.00}: {Name(border)} in {Name((FrameworkElement?)border.TemplatedParent ?? border)}");
        }
    }

    private static bool Between(Item item, Item before, Item after, Func<Item, double> start, Func<Item, double> end, bool vertical) =>
        start(item) >= end(before) - 0.5 && end(item) <= start(after) + 0.5 && end(item) > start(item) &&
        (vertical
            ? item.Bounds.Left < after.Bounds.Right && item.Bounds.Right > after.Bounds.Left
            : item.Bounds.Top < after.Bounds.Bottom && item.Bounds.Bottom > after.Bounds.Top);

    // ----- Overlap -----

    /// <summary>A button at the end of a text box, in the edge that the box's padding keeps free of text.</summary>
    private static bool InFreeEdge(Item box, Item button) => box.Element is TextBox { Padding.Right: > 0 } text && button.Element is ButtonBase &&
        button.Bounds.Left >= box.Bounds.Right - text.Padding.Right - Tolerance && button.Bounds.Right <= box.Bounds.Right + Tolerance;

    private static void Overlaps(List<Item> items, List<string> found)
    {
        // A list with nothing in it paints nothing; its empty state is shown in its place.
        var parts = items.Where(item => !item.InsideControl && !item.Shown.IsEmpty && item.Element is not System.Windows.Controls.ListBox { HasItems: false } &&
            (IsControl(item.Element) || item.Element is TextBlock text && !IsIcon(text) && !string.IsNullOrWhiteSpace(TextOf(text)))).ToList();
        Compare(parts, found);
        // A row of a list counts as one control above, but its own texts, icons and buttons mustn't meet either.
        foreach (var row in items.Where(item => item.InsideControl && !item.Shown.IsEmpty && (item.Element is SessionMark or EnvironmentBadge ||
                         item.Element is ButtonBase && !IsTemplatePart(item.Element) ||
                         item.Element is TextBlock text && !string.IsNullOrWhiteSpace(TextOf(text)) && !IsIn<ButtonBase>(text) && !IsIn<SessionMark>(text) && !IsIn<EnvironmentBadge>(text)))
                     .GroupBy(item => RowOf(item.Element)).Where(row => row.Key is not null))
        {
            Compare([.. row], found);
        }
    }

    private static ListBoxItem? RowOf(DependencyObject? element)
    {
        while (element is not null and not ListBoxItem) element = VisualTreeHelper.GetParent(element);
        return element as ListBoxItem;
    }

    private static void Compare(List<Item> parts, List<string> found)
    {
        for (var first = 0; first < parts.Count; first++)
        {
            for (var second = first + 1; second < parts.Count; second++)
            {
                var overlap = Rect.Intersect(parts[first].Shown, parts[second].Shown);
                if (overlap.IsEmpty || overlap.Width <= Tolerance || overlap.Height <= Tolerance) continue;
                if (parts[first].Element.IsAncestorOf(parts[second].Element) || parts[second].Element.IsAncestorOf(parts[first].Element)) continue;
                if (InFreeEdge(parts[first], parts[second]) || InFreeEdge(parts[second], parts[first])) continue;
                found.Add($"overlap of {overlap.Width:0.#}x{overlap.Height:0.#}: {Name(parts[first].Element)} and {Name(parts[second].Element)}");
            }
        }
    }

    // ----- Labels sit above their field and start where it starts, or in a setting row with the control at the right -----

    /// <summary>What a person sees as the field: for tags, the whole box with the chips in it, not the text part inside.</summary>
    private static DependencyObject? FieldOf(Label label)
    {
        for (DependencyObject? element = label.Target; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ContentControl && VisualTreeHelper.GetParent(element) is TagField) return element;
        }
        return label.Target;
    }

    private static bool IsIn<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T) element = VisualTreeHelper.GetParent(element);
        return element is not null;
    }

    private static void Labels(List<Item> items, List<string> found)
    {
        var pairs = items.Where(item => item.Element is Label { Target: FrameworkElement { IsVisible: true } })
            .Select(item => (Label: item, Field: items.FirstOrDefault(other => ReferenceEquals(other.Element, FieldOf((Label)item.Element)))))
            .Where(pair => pair.Field is not null)
            .Select(pair => (pair.Label, Field: pair.Field!)).ToList();
        var rows = pairs.Where(pair => IsSettingRow(pair.Label.Element)).ToList();
        foreach (var (label, field) in pairs.Except(rows))
        {
            if (label.Bounds.Bottom > field.Bounds.Top + Tolerance)
            {
                found.Add($"label beside its field instead of above it: {Name(label.Element)}");
            }
            else if (Math.Abs(label.Bounds.Left - field.Bounds.Left) > Tolerance)
            {
                found.Add($"label out of line: {Name(label.Element)} starts at {label.Bounds.Left:0.#}, its field at {field.Bounds.Left:0.#}");
            }
        }
        foreach (var column in rows.GroupBy(pair => Math.Round(pair.Label.Bounds.Left / 4)))
        {
            var rights = column.Select(pair => pair.Field.Bounds.Right).ToList();
            if (rights.Max() - rights.Min() > Tolerance)
            {
                found.Add($"controls at the right of their rows end at different places: {string.Join(", ", column.Select(pair => $"{Name(pair.Field.Element)} at {pair.Field.Bounds.Right:0.#}"))}");
            }
        }
    }

    /// <summary>A settings row: name and help at the left, its control at the right (the shared SettingRow control).</summary>
    private static bool IsSettingRow(FrameworkElement label)
    {
        for (DependencyObject? node = label; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node.GetType().Name == "SettingRow") return true;
        }
        return false;
    }

    // ----- The main button can be seen without scrolling -----

    private static void MainButton(List<Item> items, List<string> found)
    {
        foreach (var item in items.Where(item => item.Element is Button { IsDefault: true }))
        {
            var shown = item.Shown.IsEmpty ? 0 : item.Shown.Width * item.Shown.Height;
            if (shown < item.Bounds.Width * item.Bounds.Height * 0.98 || item.Scroller is { ScrollableHeight: > 0 })
            {
                found.Add($"the main button can't be seen without scrolling: {Name(item.Element)}");
            }
        }
    }

    // ----- Windows' dotted focus box -----

    private static void FocusBoxes(List<Item> items, List<string> found)
    {
        foreach (var item in items)
        {
            if (item.Element is ButtonBase or ComboBox or Slider or Expander or ListBoxItem or TabItem && item.Element is Control { Focusable: true, IsTabStop: true } control &&
                control.FocusVisualStyle is { } style && IsDotted(style))
            {
                found.Add($"dotted focus box: {Name(control)}");
            }
        }
    }

    private static readonly Dictionary<Style, bool> Dotted = [];

    private static bool IsDotted(Style style)
    {
        if (Dotted.TryGetValue(style, out var known)) return known;
        var template = style.Setters.OfType<Setter>().Select(setter => setter.Value).OfType<ControlTemplate>().FirstOrDefault();
        return Dotted[style] = template?.LoadContent() is System.Windows.Shapes.Shape { StrokeDashArray.Count: > 0 };
    }

    // ----- A page fits at its default size -----

    private static void Pages(List<Item> items, List<string> found)
    {
        foreach (var item in items)
        {
            if (item.Element is ScrollViewer { TemplatedParent: null, ScrollableHeight: > 1 } viewer)
            {
                found.Add($"the page scrolls at its default size: {Name(viewer)} hides {viewer.ScrollableHeight:0} of {viewer.ExtentHeight:0}");
            }
        }
    }

    // ----- Helpers -----

    private static bool IsControl(FrameworkElement element) =>
        element is ButtonBase or TextBoxBase or PasswordBox or ComboBox or ListBox or Slider or ProgressBar;

    /// <summary>A button in another control's template (a scroll bar's arrow, a drop-down's chevron) is that control's own business.</summary>
    private static bool IsTemplatePart(FrameworkElement element) => element.TemplatedParent is Control and not TabControl;

    private static bool IsIcon(TextBlock block) =>
        block.FontFamily.Source.Contains("Icons", StringComparison.Ordinal) || block.FontFamily.Source.Contains("MDL2", StringComparison.Ordinal);

    private static FrameworkElement? FooterOf(FrameworkElement element)
    {
        var style = Application.Current.TryFindResource("DialogFooter");
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Border border && style is not null && ReferenceEquals(border.Style, style)) return border;
        }
        return null;
    }

    /// <summary>The text as drawn: a caption's access key underscore isn't.</summary>
    private static string TextOf(TextBlock block)
    {
        var text = block.Inlines.Count > 1 ? new System.Windows.Documents.TextRange(block.ContentStart, block.ContentEnd).Text : block.Text;
        return VisualTreeHelper.GetParent(block) is AccessText or null ? text.Replace("_", "") : text;
    }

    internal static string Name(FrameworkElement element)
    {
        var text = element switch
        {
            TextBlock block => TextOf(block),
            ContentControl { Content: string content } => content,
            _ => AutomationProperties.GetName(element)
        };
        text = text.ReplaceLineEndings(" ");
        if (text.Length > 48) text = $"{text[..48]}…";
        return $"{element.GetType().Name}{(element.Name.Length > 0 ? $" {element.Name}" : "")} \"{text}\"";
    }
}

/// <summary>Puts a window at any scale without the display itself changing.</summary>
internal static class LayoutAuditWindows
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmDpiChanged = 0x02E0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, ref NativeRect lParam);

    public static Rectangle Bounds(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out var rect);
        return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    /// <summary>Lets a window be larger than this machine's screen: Windows otherwise caps it, and a hosted runner has 1024 x 768.</summary>
    public static void AllowAnySize(Window window)
    {
        // A window that is open already, such as a session's own, has its handle.
        if (new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero) HwndSource.FromHwnd(handle)?.AddHook(AnySize);
        else window.SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(AnySize);
    }

    private static IntPtr AnySize(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo) return IntPtr.Zero;
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        info.MaxTrackSize = new NativePoint { X = 20000, Y = 20000 };
        Marshal.StructureToPtr(info, lParam, false);
        // Not handled: WPF's own handler comes next and has to take this limit instead of the screen's.
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>The list of pages of a dialog that has them (its items are named for screen readers), or null.</summary>
    public static System.Windows.Controls.Primitives.Selector? PageList(Window window) =>
        window.FindName("PageList") as System.Windows.Controls.Primitives.Selector;

    public static void SetBounds(Window window, Rectangle bounds)
    {
        SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0014);
        Idle(window);
    }

    /// <summary>What Windows sends every window after a taskbar or monitor change.</summary>
    public static void WorkAreaChanged(Window window)
    {
        SendMessage(new WindowInteropHelper(window).Handle, 0x001A, 0x002F, IntPtr.Zero);
        Idle(window);
    }

    /// <summary>Tells the window its monitor's scale changed, as Windows does; WPF then lays it out at that scale.</summary>
    public static void SetDpi(Window window, int dpi)
    {
        ApplyDpi(window, dpi);
        Idle(window);
    }

    /// <summary>As <see cref="SetDpi"/>, without waiting for layout: Windows sends the message in the middle of a move.</summary>
    public static void ApplyDpi(Window window, int dpi)
    {
        var current = VisualTreeHelper.GetDpi(window).PixelsPerInchX;
        if ((int)Math.Round(current) == dpi) return;
        var bounds = Bounds(window);
        var rect = new NativeRect
        {
            Left = bounds.Left, Top = bounds.Top,
            Right = bounds.Left + (int)Math.Round(bounds.Width * dpi / current), Bottom = bounds.Top + (int)Math.Round(bounds.Height * dpi / current)
        };
        SendMessage(new WindowInteropHelper(window).Handle, WmDpiChanged, dpi | dpi << 16, ref rect);
    }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr hwnd);

    /// <summary>
    /// Windows draws a title bar and border for the monitor the window is really on, whatever scale it was told. This is how
    /// much higher they would be at <paramref name="dpi"/>, in the window's own units; the content has that much less room there.
    /// </summary>
    public static double MissingFrame(Window window, int dpi)
    {
        var handle = new WindowInteropHelper(window).Handle;
        GetClientRect(handle, out var client);
        return (Bounds(window).Height - client.Bottom) * (96d / GetDpiForWindow(handle) - 96d / dpi);
    }

    public static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
}
