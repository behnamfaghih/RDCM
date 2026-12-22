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
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// The layout audit (Phase 10): opens every window with synthetic data and fails on what a person would call careless.
/// See <see cref="LayoutAudit"/> for the rules. Synthetic data in temporary folders only; no Remote Desktop control.
/// </summary>
internal static class LayoutAuditChecks
{
    internal enum Amount { Empty, Typical, Long }

    private static readonly int[] Scales = [96, 120, 144, 168, 192];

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

        var main = new Button { Content = "Save", IsDefault = true, Margin = new Thickness(0, 600, 0, 0) };
        Expect("the main button can't be seen", new ScrollViewer { Content = main, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Expect("the page scrolls", new ScrollViewer { Content = new Border { Height = 900 }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, page: true);
        Expect("dotted focus box", new Button { Content = "Plain", Style = new Style(typeof(Button)), HorizontalAlignment = HorizontalAlignment.Left });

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

    // ----- What is in them -----

    /// <summary>Every dialog with nothing, ordinary and very long content, at every scale, at its smallest, default and largest size.</summary>
    public static void Dialogs()
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-layout-");
        var problems = new List<string>();
        try
        {
            foreach (var amount in Enum.GetValues<Amount>())
            {
                foreach (var (name, create) in Surfaces(folder.FullName, amount))
                {
                    var window = create();
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    LayoutAuditWindows.AllowAnySize(window);
                    try
                    {
                        window.Show();
                        LayoutAuditWindows.Idle(window);
                        Audit(window, name, amount, problems);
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
            folder.Delete(recursive: true);
        }
        Report("layout problems", problems);
    }

    private static void Audit(Window window, string name, Amount amount, List<string> problems)
    {
        var (width, height) = (window.Width, window.Height);
        var fixedSize = window.ResizeMode is ResizeMode.NoResize or ResizeMode.CanMinimize;
        foreach (var dpi in Scales)
        {
            // The largest size is a 1920 x 1080 screen's work area at this scale; the height limit every dialog has applies.
            var (screenWidth, screenHeight) = (1920 * 96d / dpi, 1032 * 96d / dpi);
            LayoutAuditWindows.SetDpi(window, dpi);
            foreach (var size in fixedSize ? ["default"] : new[] { "default", "smallest", "largest" })
            {
                window.MaxHeight = screenHeight;
                if (!fixedSize)
                {
                    (window.Width, window.Height) = size switch
                    {
                        "smallest" => (window.MinWidth, window.MinHeight),
                        "largest" => (screenWidth, screenHeight),
                        _ => (Math.Min(width, screenWidth), Math.Min(height, screenHeight))
                    };
                }
                LayoutAuditWindows.Idle(window);
                // A form fits without scrolling at its default size up to 150%; a list of unknown length may scroll.
                var pagesMustFit = size == "default" && dpi <= 144 && amount != Amount.Long && !LongResults.Contains(name);
                problems.AddRange(LayoutAudit.Problems((FrameworkElement)window.Content, pagesMustFit)
                    .Select(problem => $"{name} ({amount} content, {dpi * 100 / 96}%, {size} size): {problem}"));
            }
        }
    }

    /// <summary>Long results: their length is unknown, so they scroll while their summary and buttons stay in view.</summary>
    private static readonly string[] LongResults = ["Keyboard shortcuts", "Connection security"];

    internal static (string Name, Func<Window> Create)[] Surfaces(string folder, Amount amount)
    {
        if (amount == Amount.Typical) return DialogTemplateChecks.Dialogs(folder);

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
                [new("Save; keep session", "Save and keep the session", true), new("Save & reconnect", "Save and reconnect"), new("Cancel", "Cancel the change")])),
            ("Quick Connect", () => new QuickConnectDialog()),
            ("Connection editor", () => new ProfileDialog(text ? one : null, profiles, templates: text ? null : templates)),
            ("Edit selected connections", () => new BulkEditDialog(some, groups)),
            ("Move to group", () => new MoveToGroupDialog(some, GroupPath.Tree(groups))),
            ("Add several connections", () => new AddSeveralDialog(GroupPath.Tree(groups))),
            ("Export connections", () => new ExportDialog(some, some)),
            ("Review import", () => new ProfileReviewDialog(ProfileChangePlan.Import([], some))),
            ("Restore profiles", () => new ProfileReviewDialog([], _ => throw new InvalidOperationException("No synthetic recovery point."))),
            ("Saved views", () => new SavedViewsDialog(new SavedViewStore(Path.Combine(folder, $"views-{amount}.json")), views, "",
                ConnectionListMode.All, views.FirstOrDefault()?.Id, groups, [], [])),
            ("Saved view editor", () => new SavedViewEditorDialog(text ? "Edit saved view" : "Save current view",
                views.FirstOrDefault() ?? new SavedView(Guid.NewGuid(), "", "", ConnectionListMode.All), views, groups, [])),
            ("Filters", () => new SearchFiltersDialog(groups, [])),
            ("Manage tags", () => new TagManagerDialog(some, (_, _) => false)),
            ("Template editor", () => new TemplateEditorDialog("New template", templates)),
            ("Templates", () => new TemplateManagerDialog(new TemplateStore(Path.Combine(folder, $"templates-{amount}.json")), templates, text ? 12 : 0))
        ];
    }

    // ----- Reporting -----

    private static string Describe(MonitorDescription monitor) => $"the {monitor.Bounds.Width}x{monitor.Bounds.Height} monitor at {monitor.Dpi.Percent}%";

    private static string Describe(Rectangle rectangle) => $"({rectangle.Left}, {rectangle.Top}) {rectangle.Width}x{rectangle.Height}";

    /// <summary>Every problem goes to the log, grouped; the failure itself keeps to the first few.</summary>
    private static void Report(string what, List<string> problems)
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
