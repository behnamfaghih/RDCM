using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RDCM;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// The layout audit (Phase 10): opens every window with synthetic data and fails on what a person would call careless.
/// See <see cref="LayoutAudit"/> for the rules. Synthetic data in temporary folders only; no Remote Desktop control.
/// </summary>
internal static class LayoutAuditChecks
{
    internal enum Amount { Empty, Typical, Long }

    internal static readonly int[] Scales = [96, 120, 144, 168, 192];

    // ----- The rules themselves: each must report a planted fault, and pass a tidy window -----

    public static void Auditor()
    {
        var footer = (Style)Application.Current.FindResource("DialogFooter");
        Window Host(FrameworkElement content, double width = 400, double height = 300) => new()
        {
            Content = content, Width = width, Height = height, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = 60, Top = 60, Style = (Style)Application.Current.FindResource("AppWindowStyle")
        };
        Button Make(string text, double width = 100) => new() { Content = text, Width = width, Height = 32, VerticalAlignment = VerticalAlignment.Top };

        void Expect(string rule, FrameworkElement content, double width = 400, double height = 300, bool page = false)
        {
            var window = Host(content, width, height);
            try
            {
                window.Show();
                LayoutAuditWindows.Idle(window);
                var problems = LayoutAudit.Problems((FrameworkElement)window.Content, page);
                Check(rule.Length == 0 ? problems.Count == 0 : problems.Any(problem => problem.StartsWith(rule, StringComparison.Ordinal)),
                    $"expected {(rule.Length == 0 ? "no problem" : $"'{rule}'")}, got: {(problems.Count == 0 ? "none" : string.Join(" | ", problems))}");
            }
            finally
            {
                window.Close();
            }
        }

        StackPanel Row(params UIElement[] children)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var child in children) row.Children.Add(child);
            return row;
        }

        var wrap = new WrapPanel();
        foreach (var name in new[] { "New", "Edit", "Duplicate", "Delete" }) wrap.Children.Add(Make(name));
        var dock = new DockPanel();
        var done = Make("Done");
        DockPanel.SetDock(done, Dock.Right);
        dock.Children.Add(done);
        dock.Children.Add(wrap);
        var wrapped = new Border { Style = footer, Child = dock, VerticalAlignment = VerticalAlignment.Bottom };
        Expect("button on a second row in the footer", wrapped);

        var stacked = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var name in new[] { "Cancel", "Save" }) stacked.Children.Add(Make(name));
        Expect("button on a second row in the footer", new Border { Style = footer, Child = stacked, VerticalAlignment = VerticalAlignment.Bottom });

        var tall = Make("Done");
        tall.Height = 64;
        Expect("button heights differ", Row(Make("Edit"), tall));
        var low = Make("Low");
        low.Margin = new Thickness(0, 6, 0, 0);
        Expect("button baselines differ", Row(Make("High"), low));
        var (second, third) = (Make("Second"), Make("Third"));
        second.Margin = new Thickness(8, 0, 0, 0);
        third.Margin = new Thickness(20, 0, 0, 0);
        Expect("uneven button gaps", Row(Make("First"), second, third));

        Expect("cut off", new TextBlock { Text = "A line of text that is much too long for the space it was given", Width = 80 });
        Expect("text shortened without a tooltip", new TextBlock
        {
            Text = "A line of text that is much too long for the space it was given", Width = 80, TextTrimming = TextTrimming.CharacterEllipsis
        });
        Expect("", new TextBlock
        {
            Text = "A line of text that is much too long for the space it was given", Width = 80, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = "A line of text that is much too long for the space it was given"
        });

        Expect("cut off", new Canvas { Children = { Make("Wider than its window", 900) } });
        // The words of a list's item, in a panel that gives them all the width they ask for, in an item that doesn't have it.
        ListBox Choices(double width) => new()
        {
            Items = { Row(new TextBlock { Text = "Development" }) }, ItemContainerStyle = (Style)Application.Current.FindResource("NavListItem"), Width = width, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        var tight = Choices(60);
        ScrollViewer.SetHorizontalScrollBarVisibility(tight, ScrollBarVisibility.Disabled);
        Expect("cut off", tight);
        Expect("", Choices(200));
        Expect("overlap", new Grid { Children = { Make("One"), Make("Two") } });

        FrameworkElement Field(Thickness boxMargin, bool beside)
        {
            var box = new TextBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, Margin = boxMargin };
            var label = new Label { Content = "Name", Target = box };
            var panel = new StackPanel { Orientation = beside ? Orientation.Horizontal : Orientation.Vertical };
            panel.Children.Add(label);
            panel.Children.Add(box);
            return panel;
        }
        Expect("label beside its field", Field(default, beside: true));
        Expect("label out of line", Field(new Thickness(12, 0, 0, 0), beside: false));
        Expect("", Field(default, beside: false));

        // A picture for review is refused when nothing was drawn below the title bar.
        using (var picture = new System.Drawing.Bitmap(400, 300))
        using (var pen = System.Drawing.Graphics.FromImage(picture))
        {
            pen.Clear(System.Drawing.Color.Black);
            pen.FillRectangle(System.Drawing.Brushes.White, 0, 0, 230, 170);
            pen.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
            using var font = new System.Drawing.Font("Segoe UI", 12);
            pen.DrawString("Export connections", font, System.Drawing.Brushes.Black, 8, 8);
            Check(!SurfaceCaptures.IsDrawn(picture, 100), "a window with only its title is an empty picture");
            pen.DrawString("RDPlex never stores passwords", font, System.Drawing.Brushes.Black, 8, 90);
            Check(SurfaceCaptures.IsDrawn(picture, 100), "a window with text is not");
        }

        Button Spoken(string words, string name)
        {
            var button = new Button { Content = words, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, FocusVisualStyle = (Style)Application.Current.FindResource("FocusRing") };
            System.Windows.Automation.AutomationProperties.SetName(button, name);
            return button;
        }
        Expect("button named differently", Spoken("_Release keyboard", "Return focus to RDPlex"));
        Expect("", Spoken("_Connect…", "Connect to Web 1"));
        Expect("", Spoken("Recent · 12", "Recent"));
        Expect("button named differently", Spoken("Filter · Production", "Filter"));

        var main = new Button { Content = "Save", IsDefault = true, Margin = new Thickness(0, 600, 0, 0) };
        Expect("the main button can't be seen", new ScrollViewer { Content = main, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Expect("the page scrolls", new ScrollViewer { Content = new Border { Height = 900 }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, page: true);
        // Its place is a fraction of a pixel to the right of what is shown, as a tab's was, and below it.
        foreach (var (left, top) in new[] { (0.6, 0d), (0d, 0.6) })
        {
            Border Edge() => new() { Width = 80, Height = 30, BorderThickness = new Thickness(1), BorderBrush = System.Windows.Media.Brushes.Gray, RenderTransform = new System.Windows.Media.TranslateTransform(left, top) };
            Expect("border cut", new Grid { ClipToBounds = true, Width = 80, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, Children = { Edge() } });
            Expect("border cut", new ScrollViewer { Width = 80, Height = 30, HorizontalAlignment = HorizontalAlignment.Left, Content = Edge(), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        }
        Expect("dotted focus box", new Button { Content = "Plain", Style = new Style(typeof(Button)), HorizontalAlignment = HorizontalAlignment.Left });

        // A chosen row in High Contrast, in both ways a template paints it: around its content, and beside it.
        ThemeManager.SimulateHighContrast = true;
        try
        {
            ThemeManager.Apply("Light");
            foreach (var style in new[] { "NavListItem", "TableRow" })
            {
                ListBox Chosen(object colour)
                {
                    var text = new FrameworkElementFactory(typeof(TextBlock));
                    text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
                    if (colour is string role) text.SetResourceReference(TextBlock.ForegroundProperty, role);
                    else text.SetValue(TextBlock.ForegroundProperty, colour);
                    return new ListBox
                    {
                        Items = { "Production" }, ItemTemplate = new DataTemplate { VisualTree = text }, SelectedIndex = 0,
                        ItemContainerStyle = (Style)Application.Current.FindResource(style), VerticalAlignment = VerticalAlignment.Top
                    };
                }
                Expect("High Contrast", Chosen(System.Windows.SystemColors.WindowTextBrush));
                Expect("High Contrast", Chosen(System.Windows.SystemColors.HighlightBrush));
                Expect("", Chosen("SecondaryText"));
            }
            // The command or choice that the keyboard is on: the ordinary hover colour is the window's own colour in Windows' contrast themes.
            foreach (var item in new Control[] { new MenuItem { Header = "Edit", InputGestureText = "F2" }, new ComboBoxItem { Content = "Development" } })
            {
                item.GetType().GetProperty("IsHighlighted")!.GetSetMethod(nonPublic: true)!.Invoke(item, [true]);
                Expect("", new StackPanel { Children = { item } });
                Check(item.Template.FindName("Chrome", item) is Border { Background: System.Windows.Media.SolidColorBrush { Color: var marked } } && marked == System.Windows.SystemColors.HighlightColor,
                    $"High Contrast shows which {item.GetType().Name} the keyboard is on");
            }
        }
        finally
        {
            ThemeManager.SimulateHighContrast = false;
            ThemeManager.Apply("Dark");
        }

        var (save, cancel) = (Make("Save"), Make("Cancel"));
        cancel.Margin = new Thickness(8, 0, 0, 0);
        Expect("", new Border { Style = footer, Child = Row(save, cancel), VerticalAlignment = VerticalAlignment.Bottom });
    }

    // ----- Where windows open -----

    /// <summary>Every dialog, opened over a main window that is maximised, in the middle, or against an edge, on each monitor.</summary>
    public static void Placement()
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-placement-");
        var outside = new List<string>();
        try
        {
            foreach (var monitor in MonitorLayout.GetMonitors())
            {
                var area = monitor.WorkArea;
                var (width, height) = (Math.Min(monitor.Dpi.ToPhysical(900), area.Width), Math.Min(monitor.Dpi.ToPhysical(560), area.Height));
                foreach (var (where, left, top, maximized) in new[]
                         {
                             ("maximised", area.Left, area.Top, true),
                             ("in the top left corner", area.Left, area.Top, false),
                             ("in the bottom right corner", area.Right - width, area.Bottom - height, false)
                         })
                {
                    var data = folder.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
                    var settings = new AppSettingsStore(Path.Combine(data, "settings.json"));
                    settings.Save(new AppSettings
                    {
                        MainWindow = new WindowPlacementSettings
                        {
                            Left = left, Top = top, Width = width, Height = height, Maximized = maximized,
                            Format = WindowPlacementSettings.CurrentFormat, Dpi = monitor.Dpi.Value
                        }
                    });
                    var owner = new MainWindow(new ProfileStore(Path.Combine(data, "connections.json")), settings) { ShowActivated = false, ShowInTaskbar = false };
                    try
                    {
                        owner.Show();
                        LayoutAuditWindows.Idle(owner);
                        foreach (var (name, create) in Surfaces(data, Amount.Typical))
                        {
                            var dialog = create();
                            dialog.ShowActivated = false;
                            dialog.Owner = owner;
                            try
                            {
                                dialog.Show();
                                LayoutAuditWindows.Idle(dialog);
                                var bounds = LayoutAuditWindows.Bounds(dialog);
                                if (!area.Contains(bounds))
                                {
                                    outside.Add($"{name} over a main window {where} on {Describe(monitor)}: {Describe(bounds)} is outside {Describe(area)}" +
                                                (bounds.Top < area.Top ? $", title bar {area.Top - bounds.Top} px above it" : ""));
                                }
                            }
                            finally
                            {
                                dialog.Close();
                            }
                        }
                    }
                    finally
                    {
                        owner.Close();
                    }
                }
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
        Report("windows that open outside their monitor's work area", outside);
    }

    private static (string Name, MonitorDescription[] Monitors)[] Layouts()
    {
        static MonitorDescription Monitor(int left, int top, int width, int height, int percent, string taskbar = "bottom", bool primary = false)
        {
            var bounds = new Rectangle(left, top, width, height);
            var bar = 48 * percent / 100;
            var area = taskbar switch
            {
                "top" => Rectangle.FromLTRB(bounds.Left, bounds.Top + bar, bounds.Right, bounds.Bottom),
                "left" => Rectangle.FromLTRB(bounds.Left + bar, bounds.Top, bounds.Right, bounds.Bottom),
                "right" => Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right - bar, bounds.Bottom),
                _ => Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom - bar)
            };
            return new MonitorDescription(bounds, area, new Dpi(96 * percent / 100), primary);
        }

        return
        [
            ("a wide monitor at 100% above a laptop at 125%", [Monitor(0, 0, 1920, 1080, 125, primary: true), Monitor(-702, -1440, 3440, 1440, 100)]),
            ("a laptop at 175% below a monitor at 100%", [Monitor(0, 0, 1920, 1080, 100, primary: true), Monitor(200, 1080, 2560, 1600, 175)]),
            ("a 4K monitor at 200% on the left, taskbar at its top", [Monitor(0, 0, 1920, 1080, 100, primary: true), Monitor(-3840, -300, 3840, 2160, 200, "top")]),
            ("a small monitor at 150% on the right, taskbar on its right", [Monitor(0, 0, 2560, 1440, 100, "left", primary: true), Monitor(2560, 500, 1366, 768, 150, "right")])
        ];
    }

    /// <summary>
    /// Monitor layouts this machine may not have, with the same rules: above, below, left and right of each other, mixed
    /// scales, negative coordinates, a taskbar on any side. Windows' part (a new scale after a move) is simulated.
    /// </summary>
    public static void SimulatedPlacement()
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-monitors-");
        var outside = new List<string>();
        var surfaces = Surfaces(folder.FullName, Amount.Typical).Where(surface => surface.Name is
            "Connection editor" or "Settings" or "Templates" or "Message" or "Quick Connect" or "Keyboard shortcuts").ToArray();
        Window? owner = null;
        try
        {
            foreach (var (layoutName, monitors) in Layouts())
            {
                Simulate(monitors);
                foreach (var monitor in monitors)
                {
                    owner = new Window { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                    LayoutAuditWindows.AllowAnySize(owner);
                    owner.Show();
                    foreach (var fills in new[] { true, false })
                    {
                        var (over, area) = (owner, monitor.WorkArea);
                        LayoutAuditWindows.SetBounds(owner, fills ? area
                            : new Rectangle(area.Right - area.Width / 3, area.Bottom - area.Height / 3, area.Width / 3, area.Height / 3));
                        foreach (var (name, create) in surfaces)
                        {
                            var dialog = create();
                            dialog.ShowActivated = false;
                            dialog.Owner = over;
                            LayoutAuditWindows.AllowAnySize(dialog);
                            try
                            {
                                dialog.Show();
                                LayoutAuditWindows.Idle(dialog);
                                void Inside(string when, Rectangle work)
                                {
                                    var bounds = LayoutAuditWindows.Bounds(dialog);
                                    if (!work.Contains(bounds)) outside.Add($"{name}, {layoutName}, over a window {(fills ? "filling" : "in the corner of")} {Describe(monitor)}, {when}: {Describe(bounds)} is outside {Describe(work)}");
                                }
                                Inside("on opening", area);
                                if (!fills) continue;

                                // A larger scale, then a taskbar twice as tall, then the old layout again.
                                var larger = monitor with { Dpi = new Dpi(monitor.Dpi.Value + 48) };
                                Simulate([.. monitors.Select(item => item == monitor ? larger : item)]);
                                LayoutAuditWindows.SetDpi(dialog, larger.Dpi.Value);
                                Inside("after its scale grew", area);
                                var shorter = Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom - 160);
                                Simulate([.. monitors.Select(item => item == monitor ? larger with { WorkArea = shorter } : item)]);
                                LayoutAuditWindows.WorkAreaChanged(dialog);
                                Inside("after its work area shrank", shorter);
                                Simulate(monitors);
                                LayoutAuditWindows.SetDpi(dialog, monitor.Dpi.Value);
                                LayoutAuditWindows.WorkAreaChanged(dialog);
                                Inside("after the old layout came back", area);
                            }
                            finally
                            {
                                Simulate(monitors);
                                dialog.Close();
                            }
                        }
                    }
                    owner.Close();
                }
            }
        }
        finally
        {
            MonitorLayout.Simulated = null;
            owner?.Close();
            folder.Delete(recursive: true);
        }
        Report("windows outside their monitor's work area in a simulated layout", outside);
    }

    /// <summary>In a simulated layout a window takes the scale of the monitor it was moved to, as Windows would tell it.</summary>
    private static void Simulate(MonitorDescription[] monitors) => MonitorLayout.Simulated = new(monitors, handle =>
    {
        if (System.Windows.Interop.HwndSource.FromHwnd(handle)?.RootVisual is not Window window) return;
        if (MonitorLayout.MonitorNearest(MonitorLayout.GetBounds(handle)) is { } monitor) LayoutAuditWindows.ApplyDpi(window, monitor.Dpi.Value);
    });

    /// <summary>B16: a session's own window opens, and stays, wholly on one monitor; its dialogs open over it.</summary>
    public static void SessionWindows()
    {
        var outside = new List<string>();
        foreach (var monitor in MonitorLayout.GetMonitors())
        {
            var area = monitor.WorkArea;
            foreach (var (where, start) in new[]
                     {
                         ("the top left corner", area.Location),
                         ("the bottom right corner", new System.Drawing.Point(area.Right - 200, area.Bottom - 120)),
                         ("above the top edge", new System.Drawing.Point(area.Left + 40, area.Top - 8))
                     })
            {
                var window = new SessionWindow(new SessionView(), "Finance database", null)
                    { Width = monitor.Dpi.ToLogical(area.Width), Height = monitor.Dpi.ToLogical(area.Height), ShowActivated = false, ShowInTaskbar = false };
                WindowPlacer.Track(window, _ => start);
                try
                {
                    window.Show();
                    LayoutAuditWindows.Idle(window);
                    var bounds = LayoutAuditWindows.Bounds(window);
                    if (!area.Contains(bounds)) outside.Add($"a session window from {where} of {Describe(monitor)}: {Describe(bounds)} is outside {Describe(area)}");
                    var dialog = new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }) { Owner = window, ShowActivated = false };
                    dialog.Show();
                    LayoutAuditWindows.Idle(dialog);
                    bounds = LayoutAuditWindows.Bounds(dialog);
                    dialog.Close();
                    if (!area.Contains(bounds)) outside.Add($"a dialog over that session window on {Describe(monitor)}: {Describe(bounds)} is outside {Describe(area)}");
                }
                finally
                {
                    window.Release();
                }
            }
        }
        Report("session windows outside their monitor's work area", outside);
    }

    /// <summary>
    /// The same layouts for the windows that aren't dialogs: a session window opens inside, keeps a snapped size, fits after
    /// its monitor is unplugged while it is maximised, and Go to stays on its owner's monitor wherever the owner's edge is.
    /// </summary>
    public static void SimulatedWindows()
    {
        // The frame Windows reports: the ordinary invisible border, then one left from before a restore, which isn't used.
        var whole = new Rectangle(-8, 0, 976, 1048);
        Check(MonitorLayout.VisibleBounds(whole, new Rectangle(0, 0, 960, 1040)) == new Rectangle(0, 0, 960, 1040), "a snapped window's visible frame");
        Check(MonitorLayout.VisibleBounds(whole, new Rectangle(0, 0, 640, 480)) == whole && MonitorLayout.VisibleBounds(whole, default) == whole
            && MonitorLayout.VisibleBounds(whole, new Rectangle(0, 0, 1920, 1040)) == whole, "a frame of another size isn't this window's");

        var problems = new List<string>();
        try
        {
            foreach (var (layoutName, monitors) in Layouts())
            {
                foreach (var monitor in monitors)
                {
                    Simulate(monitors);
                    var area = monitor.WorkArea;
                    var session = new SessionWindow(new SessionView(), "Finance database", null) { Width = 960, Height = 640, ShowActivated = false, ShowInTaskbar = false };
                    WindowPlacer.Track(session, _ => new System.Drawing.Point(area.Right - 200, area.Bottom - 120));
                    LayoutAuditWindows.AllowAnySize(session);
                    try
                    {
                        session.Show();
                        LayoutAuditWindows.Idle(session);
                        void Inside(string when, params MonitorDescription[] any)
                        {
                            var seen = MonitorLayout.GetVisibleBounds(new System.Windows.Interop.WindowInteropHelper(session).Handle);
                            if (!any.Any(item => item.WorkArea.Contains(seen))) problems.Add($"a session window, {layoutName}, {Describe(monitor)}, {when}: {Describe(seen)} is not inside one monitor");
                        }
                        // From a corner it belongs to the monitor that would hold most of it, which can be the next one.
                        Inside("on opening", monitors);

                        // Snapped to the left half: what a person sees fills the work area; Windows' invisible border hangs over it.
                        var (bounds, visible) = (LayoutAuditWindows.Bounds(session), MonitorLayout.GetVisibleBounds(new System.Windows.Interop.WindowInteropHelper(session).Handle));
                        var snapped = new Rectangle(area.Left - (visible.Left - bounds.Left), area.Top - (visible.Top - bounds.Top),
                            area.Width / 2 + bounds.Width - visible.Width, area.Height + bounds.Height - visible.Height);
                        LayoutAuditWindows.SetBounds(session, snapped);
                        // This PC's own monitors may send their scale during the move, so the simulated one comes after it.
                        LayoutAuditWindows.SetDpi(session, monitor.Dpi.Value);
                        LayoutAuditWindows.SetBounds(session, snapped);
                        LayoutAuditWindows.WorkAreaChanged(session);
                        void Stays(string what, Rectangle expected)
                        {
                            var kept = LayoutAuditWindows.Bounds(session);
                            if (new[] { kept.Left - expected.Left, kept.Top - expected.Top, kept.Width - expected.Width, kept.Height - expected.Height }.Any(change => Math.Abs(change) > 1))
                                problems.Add($"{what}, {layoutName}, {Describe(monitor)}: {Describe(expected)} became {Describe(kept)}");
                        }
                        Stays("a snapped session window", snapped);
                        session.WindowState = WindowState.Minimized;
                        LayoutAuditWindows.Idle(session);
                        session.WindowState = WindowState.Normal;
                        LayoutAuditWindows.Idle(session);
                        Stays("a snapped session window, minimised and restored", snapped);
                        // Dropped partly off the monitor by the user: it comes back there too.
                        var dropped = new Rectangle(area.Right - area.Width / 4, area.Bottom - area.Height / 4, area.Width / 2, area.Height / 2);
                        LayoutAuditWindows.SetBounds(session, dropped);
                        LayoutAuditWindows.SetDpi(session, monitor.Dpi.Value);
                        LayoutAuditWindows.SetBounds(session, dropped);
                        session.WindowState = WindowState.Minimized;
                        LayoutAuditWindows.Idle(session);
                        session.WindowState = WindowState.Normal;
                        LayoutAuditWindows.Idle(session);
                        Stays("a session window over the edge, minimised and restored", dropped);
                        if (monitor == monitors[0]) continue;

                        session.WindowState = WindowState.Maximized;
                        LayoutAuditWindows.Idle(session);
                        Simulate([monitors[0]]);
                        LayoutAuditWindows.WorkAreaChanged(session);
                        session.WindowState = WindowState.Normal;
                        LayoutAuditWindows.Idle(session);
                        Inside("restored after its monitor was unplugged", monitors[0]);
                    }
                    finally
                    {
                        session.Release();
                    }
                }

                // Go to, over a window across the edge between the two monitors, mostly on one and then on the other.
                foreach (var (most, other) in new[] { (monitors[0], monitors[1]), (monitors[1], monitors[0]) })
                {
                    Simulate(monitors);
                    var shared = Rectangle.Intersect(Rectangle.Inflate(most.Bounds, 1, 1), Rectangle.Inflate(other.Bounds, 1, 1));
                    var size = new System.Drawing.Size(Math.Min(1000, most.WorkArea.Width - 80), Math.Min(700, most.WorkArea.Height - 40));
                    var centre = new System.Drawing.Point(shared.Left + shared.Width / 2, shared.Top + shared.Height / 2);
                    // A third of it hangs over the edge that the monitors share.
                    var start = shared.Width > shared.Height
                        ? new System.Drawing.Point(centre.X - size.Width / 2, most.Bounds.Top < other.Bounds.Top ? centre.Y - size.Height * 2 / 3 : centre.Y - size.Height / 3)
                        : new System.Drawing.Point(most.Bounds.Left < other.Bounds.Left ? centre.X - size.Width * 2 / 3 : centre.X - size.Width / 3, centre.Y - size.Height / 2);
                    var owner = new Window { Content = new Grid(), ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                    LayoutAuditWindows.AllowAnySize(owner);
                    CommandPalette? palette = null;
                    try
                    {
                        owner.Show();
                        LayoutAuditWindows.SetBounds(owner, new Rectangle(start, size));
                        LayoutAuditWindows.Idle(owner);
                        PaletteItem[] items = [.. Enumerable.Range(1, 60).Select(index => new PaletteItem(PaletteItemKind.Command, $"Command {index:00}", null, "", "Command", null, () => { }, [], true))];
                        palette = new CommandPalette(items, 0) { Owner = owner, ShowActivated = false };
                        var moves = 0;
                        palette.LocationChanged += (_, _) =>
                        {
                            if (++moves == 60) palette.Close();
                        };
                        palette.PlaceOver((FrameworkElement)owner.Content);
                        palette.Show();
                        LayoutAuditWindows.Idle(palette);
                        var where = $"{layoutName}, over a window mostly on {Describe(most)}";
                        if (moves >= 60)
                        {
                            problems.Add($"Go to, {where}, moves back and forth");
                            continue;
                        }
                        var opened = LayoutAuditWindows.Bounds(palette);
                        if (!most.WorkArea.Contains(opened)) problems.Add($"Go to, {where}: {Describe(opened)} is outside {Describe(most.WorkArea)}");
                        ((TextBox)palette.FindName("QueryBox")).Text = "Command 07";
                        LayoutAuditWindows.Idle(palette);
                        var shorter = LayoutAuditWindows.Bounds(palette);
                        if (!most.WorkArea.Contains(shorter)) problems.Add($"Go to, {where}, with one result: {Describe(shorter)} is outside {Describe(most.WorkArea)}");
                    }
                    finally
                    {
                        palette?.Close();
                        owner.Close();
                    }
                }
            }
        }
        finally
        {
            MonitorLayout.Simulated = null;
        }
        Report("problems with windows that aren't dialogs in a simulated layout", problems);
    }

    /// <summary>
    /// A dialog opened while a session's own window is in use belongs to that window, wherever the code that opens it is.
    /// Two windows stay with the main window on purpose: Go to, which is placed over it, and the backup, which isn't modal.
    /// </summary>
    public static void DialogOwners()
    {
        var folder = Path.Combine(ReadmeChecks.RepositoryRoot(), "src", "RDPlex", "MainWindow");
        var toMain = Directory.GetFiles(folder, "MainWindow*.cs")
            .SelectMany(file => File.ReadAllLines(file).Select((line, index) => (File: Path.GetFileName(file), Line: index + 1, Text: line)))
            .Where(item => System.Text.RegularExpressions.Regex.IsMatch(item.Text, @"\bOwner = this\b"))
            .Select(item => item.File).ToArray();
        Check(toMain.SequenceEqual(["MainWindow.Commands.cs", "MainWindow.WorkspaceBackup.cs"]),
            $"only Go to and the backup are owned by the main window by name; the others use DialogOwner: {string.Join(", ", toMain)}");
    }

    // ----- What is in them -----

    /// <summary>Every dialog and each of its pages with nothing, ordinary and very long content, at every scale, at its smallest, default and largest size.</summary>
    public static void Dialogs()
    {
        var problems = new List<string>();
        With("Light", 1, () => AuditDialogs("", Enum.GetValues<Amount>(), Scales, problems));
        // A fault that was fixed leaves the list, so the list can't hide the next one.
        problems.AddRange(Waiting.Where(item => !Found.Contains(item)).Select(item => $"{item.Surface} no longer has '{item.Rule}': take it off the waiting list"));
        Report("layout problems", problems);
    }

    /// <summary>The same rules in the dark theme, in High Contrast's colours and at Windows' largest text size.</summary>
    public static void Appearances()
    {
        var problems = new List<string>();
        Amount[] amounts = [Amount.Typical, Amount.Long];
        With("Dark", 1, () => AuditDialogs("Dark, ", amounts, [96, 168], problems));
        With("HighContrast", 1, () => AuditDialogs("High Contrast, ", amounts, [96, 168], problems));
        With("Light", TextScale.Largest, () => AuditDialogs("Largest text, ", amounts, [96, 144, 192], problems));
        Report("layout problems in other appearances", problems);
    }

    /// <summary>The palette that windows are measured in now, "Light", "Dark" or "HighContrast"; null when a check doesn't say.</summary>
    private static string? _palette;

    /// <summary>The setting a main window needs to open in that palette.</summary>
    internal static string Appearance => _palette == "Dark" ? "Dark" : "Light";

    /// <summary>
    /// Runs with a palette and a Windows text size. Both hold for a main window too, which applies its own settings when it
    /// opens, and <see cref="Audit"/> confirms them for everything it measures.
    /// </summary>
    internal static void With(string palette, double textSize, Action act)
    {
        (_palette, TextScale.Simulated, ThemeManager.SimulateHighContrast) = (palette, textSize, palette == "HighContrast");
        try
        {
            ThemeManager.Apply(palette);
            act();
        }
        finally
        {
            (_palette, TextScale.Simulated, ThemeManager.SimulateHighContrast) = (null, null, false);
            ThemeManager.Apply("System");
        }
    }

    /// <summary>What is about to be measured has the text size and the colours the pass is named for.</summary>
    private static void ConfirmAppearance(string name)
    {
        if (_palette is null) return;
        Check(TextScale.Factor == TextScale.Simulated, $"{name} is measured at text size {TextScale.Simulated}, not {TextScale.Factor}");
        var resources = Application.Current.Resources;
        var other = ThemeManager.GetPalette(_palette).Where(role => (resources[role.Key] as System.Windows.Media.SolidColorBrush)?.Color != role.Value).Select(role => role.Key).ToArray();
        Check(other.Length == 0, $"{name} is measured in the {_palette} colours ({string.Join(", ", other)} differ)");
    }

    private static void AuditDialogs(string appearance, Amount[] amounts, int[] scales, List<string> problems)
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-layout-");
        try
        {
            foreach (var amount in amounts)
            {
                foreach (var (name, create) in Surfaces(folder.FullName, amount))
                {
                    MonitorLayout.Simulated = new(OneScreen(96), _ => { });
                    var window = create();
                    // Before it opens: the screen this PC really has may leave it less.
                    var opensAt = new Size(window.Width, window.Height);
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    LayoutAuditWindows.AllowAnySize(window);
                    try
                    {
                        window.Show();
                        SurfaceCaptures.Prepare(window);
                        LayoutAuditWindows.Idle(window);
                        var found = new List<string>();
                        Audit(window, name, amount, scales, found, opensAt: opensAt);
                        problems.AddRange(found.Select(problem => appearance + problem));
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
        }
        finally
        {
            MonitorLayout.Simulated = null;
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// On a short screen a dialog has less space around its content, and all of it again on a higher one. The text and the
    /// controls keep their size.
    /// </summary>
    public static void ShortScreens()
    {
        var wrong = new List<string>();
        var profile = new ConnectionProfile { Name = "SQL 01", Host = "sql01.example.test" };
        MonitorLayout.Simulated = new(OneScreen(96), _ => { });
        var dialog = new ProfileDialog(profile, [profile]) { ShowActivated = false, ShowInTaskbar = false };
        LayoutAuditWindows.AllowAnySize(dialog);
        try
        {
            dialog.Show();
            ((System.Windows.Controls.ListBox)dialog.FindName("PageList")).SelectedIndex = 2;
            foreach (var dpi in new[] { 96, 168, 144, 192, 96 })
            {
                MonitorLayout.Simulated = new(OneScreen(dpi), _ => { });
                for (var attempt = 0; attempt < 2; attempt++) // this PC's own monitor may send its scale in between
                {
                    LayoutAuditWindows.SetDpi(dialog, dpi);
                    LayoutAuditWindows.WorkAreaChanged(dialog);
                }
                var isShort = dpi >= 168;
                var footer = HomeChecks.Descendants<System.Windows.Controls.Border>(dialog).Single(border => ReferenceEquals(border.Style, dialog.FindResource("DialogFooter")));
                var row = HomeChecks.Descendants<SettingRow>(dialog).First(row => row.IsVisible);
                var button = HomeChecks.Descendants<System.Windows.Controls.Button>(footer).First(button => button.IsVisible);
                var seen = (footer.Padding.Top, Row: Math.Round(row.ActualHeight), Button: Math.Round(button.ActualHeight));
                // A row's two lines can need a little more than its least height, depending on the font and the scale.
                if (seen.Top != (isShort ? 12 : 16) || seen.Row is < 60 or > 70 || seen.Row < 66 != isShort || seen.Button != 36) wrong.Add($"at {dpi * 100 / 96}%: {seen}");
            }
        }
        finally
        {
            dialog.Close();
            MonitorLayout.Simulated = null;
        }
        Report("dialogs with the wrong space for their screen", wrong);
    }

    /// <summary>
    /// A 1920 x 1080 screen at a scale, whatever the PC running the checks has. Windows 11's taskbar is 48 high at 100% and
    /// grows with the scale, so a larger scale leaves less room in two ways.
    /// </summary>
    internal static MonitorDescription[] OneScreen(int dpi) => [new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1080 - 48 * dpi / 96), new Dpi(dpi), true)];

    internal static void Audit(Window window, string name, Amount amount, int[] scales, List<string> problems, bool formMustFit = true, Size? opensAt = null)
    {
        ConfirmAppearance(name);
        var (width, height, minimum) = (opensAt?.Width ?? window.Width, opensAt?.Height ?? window.Height, window.MinHeight);
        var fixedSize = window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize;
        // A window whose size the user can't change has one all the same, unless its content decides.
        var hasSize = !fixedSize || (window.SizeToContent == SizeToContent.Manual && !double.IsNaN(width) && !double.IsNaN(height));
        var pages = window.FindName("PageList") as System.Windows.Controls.ListBox;
        foreach (var dpi in scales)
        {
            // The largest size is a 1920 x 1080 screen's work area at this scale; the height limit every dialog has applies.
            // Heights are less by what Windows' own title bar would take more at that scale.
            var screen = OneScreen(dpi);
            var (screenWidth, screenHeight) = (screen[0].WorkArea.Width * 96d / dpi, screen[0].WorkArea.Height * 96d / dpi);
            MonitorLayout.Simulated = new(screen, _ => { });
            LayoutAuditWindows.SetDpi(window, dpi);
            LayoutAuditWindows.WorkAreaChanged(window);
            var frame = LayoutAuditWindows.MissingFrame(window, dpi);
            var highest = screenHeight - Math.Max(0, frame);
            foreach (var size in fixedSize ? ["default"] : new[] { "default", "smallest", "largest" })
            {
                void Resize()
                {
                    (window.MinHeight, window.MaxHeight) = (Math.Clamp(minimum - frame, 0, highest), highest);
                    if (hasSize)
                    {
                        (window.Width, window.Height) = size switch
                        {
                            "smallest" => (window.MinWidth, window.MinHeight),
                            "largest" => (screenWidth, highest),
                            _ => (Math.Min(width, screenWidth), Math.Min(height - frame, highest))
                        };
                    }
                    LayoutAuditWindows.Idle(window);
                }
                Resize();
                if (System.Windows.Media.VisualTreeHelper.GetDpi(window).PixelsPerInchX != dpi)
                {
                    // This PC's own monitor under the window sent its scale, and the window took its limits from that.
                    LayoutAuditWindows.SetDpi(window, dpi);
                    LayoutAuditWindows.WorkAreaChanged(window);
                    Resize();
                    Check(System.Windows.Media.VisualTreeHelper.GetDpi(window).PixelsPerInchX == dpi, $"{name} is measured at {dpi * 100 / 96}%");
                }
                // A form fits without scrolling at its default size up to 175%; a list of unknown length may scroll. With
                // Windows' largest text a form may need more than the screen has.
                var pagesMustFit = formMustFit && size == "default" && dpi <= 168 && amount != Amount.Long && TextScale.Factor == 1;
                var before = new Size(window.ActualWidth, window.ActualHeight);
                Check(!hasSize || (Math.Abs(before.Width - window.Width) <= 1 && Math.Abs(before.Height - window.Height) <= 1 &&
                      (size != "largest" || (before.Width >= screenWidth - 1 && before.Height >= highest - 1))),
                    $"{name} is measured at its {size} size at {dpi * 100 / 96}%: {window.Width:0}x{window.Height:0}, not {before.Width:0}x{before.Height:0}");
                for (var page = 0; page < Math.Max(1, pages?.Items.Count ?? 1); page++)
                {
                    var where = name;
                    if (pages is not null)
                    {
                        pages.SelectedIndex = page;
                        LayoutAuditWindows.Idle(window);
                        where = $"{name}, {((ContentControl)pages.SelectedItem).Content} page";
                        if (Math.Abs(window.ActualWidth - before.Width) > 1 || Math.Abs(window.ActualHeight - before.Height) > 1)
                            problems.Add($"{where} ({dpi * 100 / 96}%, {size} size): the window changed from {before} to {window.ActualWidth}x{window.ActualHeight}");
                    }
                    var content = (FrameworkElement)window.Content;
                    var popups = HomeChecks.Descendants<System.Windows.Controls.Primitives.Popup>(content).Where(popup => popup.IsOpen).Select(popup => (FrameworkElement)popup.Child).ToArray();
                    problems.AddRange(LayoutAudit.Problems(content, pagesMustFit)
                        .Where(problem => !IsWaiting(name, problem))
                        .Select(problem => $"{where} ({amount} content, {dpi * 100 / 96}%, {size} size): {problem}"));
                    // An open popup is a window of its own. It keeps its monitor's real scale and size, so it's measured once.
                    if (dpi == scales[0] && size == "default")
                        problems.AddRange(popups.SelectMany(popup => LayoutAudit.Problems(popup)
                            .Select(problem => $"{where}, its popup ({amount} content, {System.Windows.Media.VisualTreeHelper.GetDpi(popup).PixelsPerInchX * 100 / 96:0}%): {problem}")));
                }
                if (pages is not null) pages.SelectedIndex = 0;
            }
        }
        // As it was, so that the next state of the same window, or a window it opens, starts from its own default size.
        MonitorLayout.Simulated = new(OneScreen(96), _ => { });
        LayoutAuditWindows.SetDpi(window, 96);
        (window.MinHeight, window.MaxHeight) = (minimum, OneScreen(96)[0].WorkArea.Height);
        if (hasSize) (window.Width, window.Height) = (width, height);
        LayoutAuditWindows.Idle(window);
        ConfirmAppearance(name);
    }

    /// <summary>
    /// Known faults that wait for the dialog's new pages (Phase 10 Part 3), by rule. A fault that isn't here fails; the list
    /// must be empty before a release.
    /// </summary>
    private static readonly (string Surface, string Rule)[] Waiting =
    [
    ];

    private static readonly HashSet<(string Surface, string Rule)> Found = [];

    private static bool IsWaiting(string surface, string problem)
    {
        var item = Waiting.FirstOrDefault(item => item.Surface == surface && problem.StartsWith(item.Rule, StringComparison.Ordinal));
        if (item.Surface is null) return false;
        Found.Add(item);
        return true;
    }

    internal static (string Name, Func<Window> Create)[] Surfaces(string folder, Amount amount)
    {
        if (amount == Amount.Typical)
        {
            // The windows in the pictures, and the states that only the template check has, such as a check that is still running.
            var pictured = SurfaceCaptures.AllDialogs(folder);
            return [.. pictured, .. DialogTemplateChecks.Dialogs(folder).Select(item => (pictured.Any(other => other.Name == item.Name) ? $"{item.Name}, plain" : item.Name, item.Create))];
        }

        var text = amount == Amount.Long;
        var longName = "Melbourne disaster recovery reporting database server, second instance (read only)";
        var longGroup = "Asia Pacific/Australia/New South Wales/Sydney/Data centre two/Production/Database servers";
        ConnectionProfile[] profiles = text
            ? [.. Enumerable.Range(1, 40).Select(index => new ConnectionProfile
            {
                Name = $"{longName} {index}",
                Host = $"reporting-database-replica-{index:00}.production.sydney.apac.corporate.example.com",
                Username = "CORPORATE-SERVICES\\administrator.reporting.database",
                Group = $"{longGroup}/{index}",
                Tags = [.. Enumerable.Range(1, 12).Select(tag => $"maintenance window {tag}")],
                Notes = string.Join(Environment.NewLine, Enumerable.Repeat("Restart the reporting service after a failover.", 20))
            })]
            : [];
        var groups = profiles.Select(profile => profile.Group).ToArray();
        var templates = profiles.Take(12).Select(profile => new ConnectionTemplate(Guid.NewGuid(), profile.Name, 3390, profile.Group)).ToArray();
        var views = profiles.Take(12).Select(profile => new SavedView(Guid.NewGuid(), profile.Name, $"group:\"{profile.Group}\" tag:\"maintenance window 1\"", ConnectionListMode.All)).ToArray();
        var one = profiles.FirstOrDefault() ?? new ConnectionProfile { Name = "A", Host = "a.example.test", Group = "" };
        ConnectionProfile[] some = profiles.Length > 0 ? profiles : [one];
        var message = text ? string.Join(" ", Enumerable.Repeat("The computer didn't answer, so nothing was changed. Check its name and try again.", 6)) : "Nothing was changed.";
        return
        [
            ("Message", () => ChoiceDialog.CreateMessage(text ? $"{longName} couldn't be opened because its settings changed" : "Done", message,
                ChoiceDialogKind.Error, text ? string.Join(Environment.NewLine, Enumerable.Repeat(message, 5)) : null)),
            ("Confirmation", () => new ChoiceDialog(text ? $"Save changes to {longName}?" : "Save?", message,
                [new("Save", "Save, and keep the open session unchanged", true), new("Save and reconnect", "Save and reconnect with the new settings"), new("Cancel", "Cancel the change")])),
            ("Quick Connect", () => new QuickConnectDialog()),
            ("Connection editor", () => new ProfileDialog(text ? one : null, profiles, templates: text ? null : templates)),
            ("Edit selected connections", () => new BulkEditDialog(some, groups)),
            ("Move to group", () => new MoveToGroupDialog(some, GroupPath.Tree(groups))),
            ("Add several connections", () => new AddSeveralDialog(GroupPath.Tree(groups))),
            ("Export connections", () => new ExportDialog(some, some)),
            ("Review import", () => new ProfileReviewDialog(ProfileChangePlan.Import([], some))),
            ("Restore connections", () => new ProfileReviewDialog([], _ => throw new InvalidOperationException("No synthetic recovery point."))),
            ("Saved views", () => new SavedViewsDialog(new SavedViewStore(Path.Combine(folder, $"views-{amount}.json")), views, "",
                ConnectionListMode.All, views.FirstOrDefault()?.Id, groups, [], [])),
            ("Saved view editor", () => new SavedViewEditorDialog(text ? "Edit saved view" : "Save current view",
                views.FirstOrDefault() ?? new SavedView(Guid.NewGuid(), "", "", ConnectionListMode.All), views, groups, [])),
            ("Filters", () => new SearchFiltersDialog(groups, [])),
            ("Manage tags", () => new TagManagerDialog(some, (_, _) => false)),
            ("Template editor", () => new TemplateEditorDialog("New template", templates)),
            ("Templates", () => new TemplateManagerDialog(new TemplateStore(Path.Combine(folder, $"templates-{amount}.json")), templates, text ? [.. some.Select(profile => profile.Name)] : null))
        ];
    }

    // ----- Reporting -----

    private static string Describe(MonitorDescription monitor) => $"the {monitor.Bounds.Width}x{monitor.Bounds.Height} monitor at {monitor.Dpi.Percent}%";

    private static string Describe(Rectangle rectangle) => $"({rectangle.Left}, {rectangle.Top}) {rectangle.Width}x{rectangle.Height}";

    /// <summary>Every problem goes to the log, grouped; the failure itself keeps to the first few.</summary>
    internal static void Report(string what, List<string> problems)
    {
        if (problems.Count == 0) return;
        foreach (var problem in problems) Console.WriteLine($"  LAYOUT {problem}");
        throw new InvalidOperationException($"{problems.Count} {what}: {string.Join(" | ", problems.Take(4))}");
    }

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException(scenario);
    }
}
