using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RDCM;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;

/// <summary>What the third independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class ThirdReviewChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>A command looks and reads the same wherever it is, and a favourite is marked in every list.</summary>
    public static void MainWindowLists() => HomeChecks.WithWindow((window, _) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        T Find<T>(string name) where T : class => window.FindName(name) as T ?? throw new InvalidOperationException($"Third review check failed: {name} is missing.");
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;

        foreach (var card in Find<StackPanel>("FirstRunActions").Children.OfType<Button>().Where(card => card.Content is DockPanel))
        {
            var icon = ((Glyph)((Border)((DockPanel)card.Content).Children[0]).Child).Text;
            Expect(icon == commands.Get((string)card.Tag).Icon, $"the welcome page's {card.Name} has another icon than its command");
        }
        var list = Find<ListBox>("ConnectionsList");
        foreach (var item in Find<ContextMenu>("MoreMenu").Items.OfType<MenuItem>())
            Expect(Equals(item.Header, commands.Get((string)item.Tag).Title), $"the More menu says '{item.Header}' and Go to… '{commands.Get((string)item.Tag).Title}'");
        Expect(list.ContextMenu!.Items.OfType<MenuItem>().Any(item => Equals(item.Header, commands.Get("connection.addseveral").Title)), "the list's menu says Add several as Go to… does");

        // Home's rows: the star of a favourite is there at rest, in the place it has when the row is chosen, and beside the date.
        list.SelectedIndex = -1;
        HomeChecks.Idle(window);
        ListBoxItem Row(string name) => (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.Items.Cast<ConnectionProfile>().Single(profile => profile.Name == name));
        Button? Star(string name) => HomeChecks.Descendants<Button>(Row(name)).SingleOrDefault(button => button.Name == "HomeFavoriteButton");
        bool Shown(string name) => Star(name) is { IsVisible: true, Opacity: > 0 };
        double Left(string name) => Star(name)!.TranslatePoint(new Point(), window).X;
        Expect(Shown("Alpha"), "a favourite in Home's list has its star at rest");
        Expect(!Shown("Bravo"), "a connection that isn't a favourite has none at rest");
        var rest = Left("Alpha");
        list.SelectedItem = Row("Alpha").DataContext;
        HomeChecks.Idle(window);
        Expect(Shown("Alpha") && Math.Abs(Left("Alpha") - rest) < 1, $"the star stays where it is when its row is chosen ({rest:0} and {Left("Alpha"):0})");
        Expect(HomeChecks.Descendants<Button>(Row("Alpha")).Count(button => button.IsVisible) == 3, "a chosen row has its star, Connect and More");
        list.SelectedItems.Add(Row("Bravo").DataContext);
        HomeChecks.Idle(window);
        Expect(Shown("Alpha") && !Shown("Bravo") && !HomeChecks.Descendants<Button>(Row("Bravo")).Any(button => button.Name == "RowConnectButton" && button.IsVisible),
            "with several chosen, a star only tells which are favourites, and no row offers something for itself alone");

        // The same left edge for the names in both lists of the side pane.
        var section = HomeChecks.Descendants<RadioButton>(Find<FrameworkElement>("HomeSections")).First();
        var group = (ListBoxItem)Find<ListBox>("GroupsList").ItemContainerGenerator.ContainerFromIndex(0);
        double Edge(FrameworkElement element) => element.TranslatePoint(new Point(), window).X;
        Expect(Math.Abs(Edge(section) - Edge(group)) < 0.5, $"sections and groups start at one place ({Edge(section):0.0} and {Edge(group):0.0})");
        Report(failed);
    });

    /// <summary>A favourite's star has its own room beside the mark and the longest status, also with Windows' largest text.</summary>
    public static void StarHasRoom()
    {
        var failed = new List<string>();
        foreach (var size in new[] { 1, 1.5, TextScale.Largest })
        {
            LayoutAuditChecks.With("Light", size, () => HomeChecks.WithWindow((window, open) =>
            {
                var tab = open("Alpha");
                typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [tab,
                    new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.None, "Synthetic", null, tab.Identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516))]);
                var attempts = typeof(MainWindow).GetProperty(nameof(MainWindow.LastAttempts))!;
                var id = window.Profiles.Single(profile => profile.Name == "Alpha").Id;
                attempts.SetValue(window, new Dictionary<Guid, ConnectionAttempt> { [id] = new() { ProfileId = id, At = DateTimeOffset.Now, Outcome = ConnectionAttempt.Failed } });
                ((TabControl)window.FindName("WorkspaceTabs")).SelectedIndex = 0;
                window.Width = 1900;
                var list = (ListBox)window.FindName("ConnectionsList");
                list.Items.Refresh();
                list.SelectedIndex = -1;
                HomeChecks.Idle(window);
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(window.Profiles.Single(profile => profile.Id == id));
                Rect Place(FrameworkElement element) => element.TransformToAncestor(row).TransformBounds(new Rect(element.RenderSize));
                var star = HomeChecks.Descendants<Button>(row).Single(button => button.Name == "HomeFavoriteButton");
                var status = HomeChecks.Descendants<StackPanel>(row).Single(panel => panel.Name == "RowStatus");
                var words = string.Join(" ", HomeChecks.Descendants<TextBlock>(status).Where(text => text.IsVisible).Select(text => text.Text));
                if (!star.IsVisible || !words.Contains("Couldn't connect", StringComparison.Ordinal)) failed.Add($"at {size:0.##} the row has no star or status to measure ({star.IsVisible}, {words})");
                else if (Place(star).Right > Place(status).Left + 0.5) failed.Add($"at {size:0.##} the star ends at {Place(star).Right:0} and the status begins at {Place(status).Left:0}");
                // One row says "Show", the others "Connect": wide, and as narrow as the star is still shown.
                typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [tab,
                    new RdpSessionSnapshot(2, RdpSessionState.Connected, RdpEndReason.None, "Synthetic", null, tab.Identity)]);
                foreach (var width in new[] { 1900.0, size == 1 ? 900 : size == 1.5 ? 1150 : 1500 })
                {
                    window.Width = width;
                    HomeChecks.Idle(window);
                    var stars = HomeChecks.Descendants<Button>(list).Where(button => button is { Name: "HomeFavoriteButton", RenderSize.Width: > 0 }).Select(button => Math.Round(button.TranslatePoint(default, list).X)).Distinct().ToArray();
                    if (stars.Length == 0 || stars.Max() - stars.Min() > 1) failed.Add($"at {size:0.##} and {width} wide the stars don't line up ({string.Join(", ", stars)})");
                }
                foreach (var button in HomeChecks.Descendants<Button>(list).Where(button => button.Name == "RowConnectButton"))
                {
                    var name = AutomationProperties.GetName(button);
                    if (!name.StartsWith((string)button.Content, StringComparison.Ordinal)) failed.Add($"the button \"{button.Content}\" has another name for a screen reader, \"{name}\"");
                }
            }));
        }
        Report(failed);
    }

    /// <summary>The status bar follows a session's own line also after Home was opened, and a wait says when it ends.</summary>
    public static void Waiting() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var tab = open("Alpha");
        typeof(MainWindow).GetMethod("WireRecovery", NonPublicInstance)!.Invoke(window, [tab]);
        var status = (TextBlock)window.FindName("StatusText");
        var summary = (TextBlock)window.FindName("SessionSummaryText");
        window.ReachabilityProbe = new Probe(new(NameCheck.Resolved, PortCheck.TimedOut));
        typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [tab,
            new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.None, "Synthetic", null, tab.Identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516))]);
        HomeChecks.Idle(window);
        Expect(HomeChecks.Descendants<Button>(tab.View!).Any(button => button.IsVisible && Equals(button.Content, "Try again")), "the page of a failed session offers Try again");
        var menu = (ContextMenu)typeof(MainWindow).GetMethod("CreateSessionContextMenu", NonPublicInstance)!.Invoke(window, [tab])!;
        menu.PlacementTarget = window;
        menu.IsOpen = true;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
        var headers = menu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
        menu.IsOpen = false;
        Expect(headers.Contains("Try again") && !headers.Contains("Reconnect"), $"and its menu says it with the same words ({string.Join(", ", headers)})");

        // What a screen reader hears in the menu of a Quick Connect session doesn't have its address either.
        var temporary = new WorkspaceTab(SessionIdentity.ForQuickConnect(new("private.example.test", 3389, "")), null!);
        var names = ((ContextMenu)typeof(MainWindow).GetMethod("CreateSessionContextMenu", NonPublicInstance)!.Invoke(window, [temporary])!).Items.OfType<MenuItem>().Select(AutomationProperties.GetName).ToArray();
        Expect(names.Length > 5 && !names.Any(name => name.Contains("example.test", StringComparison.Ordinal)), $"the menu of a Quick Connect session keeps its address private ({string.Join(", ", names)})");

        tab.View!.WaitSwitch.IsChecked = true;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(200));
        Expect(status.Text == $"Alpha: {tab.View.StateTitle.Text}" && summary.Text.Contains("1 waiting", StringComparison.Ordinal), $"it waits, and the status bar says so ({status.Text}, {summary.Text})");
        Expect(tab.View.WaitingText.Text.Contains("Checked once so far.", StringComparison.Ordinal) && tab.View.WaitingText.Text.Contains("30 minutes", StringComparison.Ordinal), $"a wait says how long it has lasted and when it ends ({tab.View.WaitingText.Text})");
        // Home is open when the wait ends.
        ((TabControl)window.FindName("WorkspaceTabs")).SelectedIndex = 0;
        HomeChecks.Idle(window);
        tab.View.WaitSwitch.IsChecked = false;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(200));
        Expect(status.Text == $"Alpha: {tab.View.StateTitle.Text}" && summary.Text.Contains("1 failed", StringComparison.Ordinal), $"on Home, the end of the wait is in the status bar too ({status.Text}, {summary.Text}; the page: {tab.View.StateTitle.Text})");
        // A message about the same connection that isn't its session's own line stays.
        status.Text = "Alpha: The address was copied.";
        tab.View.WaitSwitch.IsChecked = true;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(200));
        tab.View.WaitSwitch.IsChecked = false;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
        Expect(status.Text == "Alpha: The address was copied.", $"another message about the connection stays ({status.Text})");
        Report(failed);
    });

    /// <summary>A template says what it sets, a dialog names its connections, and nothing is claimed that isn't so.</summary>
    public static void Dialogs()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        static string Words(DependencyObject root) => string.Join(" | ", HomeChecks.Descendants<TextBlock>(root).Where(text => text.IsVisible && text.Text.Length > 0).Select(text => text.Text));
        static string? Placeholder(Window dialog, string name) => UiAssist.GetPlaceholder((DependencyObject)dialog.FindName(name));
        static void Page(Window dialog, int index)
        {
            ((ListBox)dialog.FindName("PageList")).SelectedIndex = index;
            LayoutAuditWindows.Idle(dialog);
        }

        // A template's display settings are one choice: off, and the five below can't be used; on, and all five are set.
        ConnectionTemplate? saved = null;
        static Func<TemplateEditorDialog, ConnectionTemplate, bool> Keep(Action<ConnectionTemplate> store) => (_, template) => { store(template); return false; };
        string[] five = ["TemplateResolutionBox", "TemplateScaleBox", "TemplateFullScreenBox", "TemplateMonitorsBox", "TemplateWindowsKeysBox"];
        bool Usable(Window dialog) => five.All(name => ((UIElement)dialog.FindName(name)).IsEnabled);
        void Save(Window dialog)
        {
            saved = null;
            ((Button)dialog.FindName("TemplateSaveButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            LayoutAuditWindows.Idle(dialog);
        }
        With(new TemplateEditorDialog("New template", []) { Persist = Keep(template => saved = template) }, dialog =>
        {
            Expect(Words(dialog).Contains("Not set", StringComparison.Ordinal) && !Words(dialog).Contains("None", StringComparison.Ordinal), $"Template: an environment that isn't copied is called Not set ({Words(dialog)})");
            ((System.Windows.Controls.TextBox)dialog.FindName("TemplateNameBox")).Text = "Synthetic";
            Page(dialog, 1);
            if (dialog.FindName("TemplateSetsDisplay") is not CheckBox sets) { Expect(false, "Template, Display: a switch says whether the template sets these"); return; }
            Expect(sets.IsChecked == false && five.All(name => !((UIElement)dialog.FindName(name)).IsEnabled), "Template, Display: while it's off, the five can't be used");
            // A choice that can't be used looks so too, in a segmented control as in a list.
            var off = ((System.Windows.Media.SolidColorBrush)dialog.FindResource("DisabledText")).Color;
            var segments = HomeChecks.Descendants<ListBoxItem>((DependencyObject)dialog.FindName("DisplayPage")).ToArray();
            Expect(segments.Length == 5 && segments.All(item => (item.Foreground as System.Windows.Media.SolidColorBrush)?.Color == off), $"Template, Display: the {segments.Length} segments look as if they can be used");
            Save(dialog);
            Expect(saved is { Display: null, Environment: null }, "a template that sets neither saves neither");
            sets.IsChecked = true;
            LayoutAuditWindows.Idle(dialog);
            Expect(Usable(dialog), "Template, Display: when it's on, they can");
            Save(dialog);
            Expect(saved is null && ((TextBlock)dialog.FindName("TemplateErrorText")).Text.Contains("Change at least one", StringComparison.Ordinal),
                "on with only standard values can't be saved, because it would set nothing, and the page says so");
            ((ComboBox)dialog.FindName("TemplateScaleBox")).SelectedIndex = 2;
            Save(dialog);
            Expect(saved?.Display is not null, "with one value changed it can");
            sets.IsChecked = false;
            LayoutAuditWindows.Idle(dialog);
            Save(dialog);
            Expect(saved is { Display: null }, "off again leaves the display settings out, whatever the five say");
        });
        // The key of a display setting, from another page, while the template sets none of them: the box that turns them on.
        With(new TemplateEditorDialog("New template", []), dialog =>
        {
            var pages = (PageNavigator)typeof(TemplateEditorDialog).GetField("_pages", NonPublicInstance)!.GetValue(dialog)!;
            Expect(pages.HandleKey(System.Windows.Input.Key.E, System.Windows.Input.ModifierKeys.Alt) && ((ListBox)dialog.FindName("PageList")).SelectedIndex == 1 &&
                   ReferenceEquals(System.Windows.Input.FocusManager.GetFocusedElement(dialog), dialog.FindName("TemplateSetsDisplay")),
                $"Alt+E leads to the Display page and its first usable field, not to {System.Windows.Input.FocusManager.GetFocusedElement(dialog)?.GetType().Name ?? "nothing"}");
        });
        var full = new ConnectionTemplate(Guid.NewGuid(), "Synthetic", 3389, "Sydney") { Display = new ProfileDisplay { StartFullScreen = true }, Environment = "Production" };
        With(new TemplateEditorDialog("Edit template", [full], full) { Persist = Keep(template => saved = template) }, dialog =>
        {
            Expect(dialog.FindName("TemplateSetsDisplay") is CheckBox { IsChecked: true } && Usable(dialog), "a template that has display settings opens with them on");
            Save(dialog);
            Expect(saved == full, "and saving it unchanged keeps it as it was");
        });

        // The chosen connections are named, the first two and how many more, with all of them in the tooltip.
        ConnectionProfile[] four = [.. new[] { "Web 01", "Web 02", "Payments API", "SQL 01" }.Select(name => new ConnectionProfile { Name = name, Host = "host.example.test", Group = "Sydney/Production", Tags = ["web"] })];
        foreach (var dialog in new Window[] { new BulkEditDialog(four, ["Sydney"]), new MoveToGroupDialog(four, []) })
        {
            With(dialog, shown =>
            {
                Expect(Words(shown).Contains("4 connections: Web 01, Web 02 and 2 more.", StringComparison.Ordinal), $"{shown.Title} names its connections ({Words(shown)})");
                Expect(((FrameworkElement)shown.FindName("SelectionSummary")).ToolTip is string all && four.All(profile => all.Contains(profile.Name, StringComparison.Ordinal)), $"{shown.Title} has all their names in the tooltip");
            });
        }
        With(new ExportDialog(four, [.. four.Take(2)]), dialog =>
            Expect(((FrameworkElement)dialog.FindName("SelectedOption")).ToolTip is "Web 01 and Web 02", "Export has the names of the selected connections in the tooltip"));

        // A restore: every row says which connection it is, no two say the same sentence, and what stays is counted.
        ConnectionProfile[] now = [four[0], four[1], four[2]];
        var plan = ProfileChangePlan.Restore(now, [four[0], four[1], four[3]]);
        Expect(plan.Rows.All(row => row.Line?.Contains("host.example.test", StringComparison.Ordinal) == true && row.Line.Contains("Sydney / Production", StringComparison.Ordinal) && !row.Line.Contains("recovery point", StringComparison.Ordinal)),
            $"Restore's rows say address, group and tags ({string.Join(" | ", plan.Rows.Select(row => $"{row.Action}: {row.Line}"))})");
        Expect(plan.Summary == "1 to add · 0 to replace · 1 to remove · 2 to keep", $"and its summary counts what stays ({plan.Summary})");

        // Two spellings of one group read the same with room around the "/", so then they are shown as they are.
        var spaced = new ConnectionProfile { Name = "Web 03", Host = "host.example.test", Group = "Sydney / Production" };
        var move = ProfileChangePlan.MoveToGroup([spaced], [spaced.Id], "Sydney/Production").Rows.Single().Reason;
        Expect(move.Contains("Sydney / Production → Sydney/Production", StringComparison.Ordinal), $"Move to group says what changes ({move})");

        // One way to say that a username can stay empty.
        const string user = @"Optional, e.g. DOMAIN\user";
        With(new ProfileDialog(existingProfiles: []), dialog => Expect(Placeholder(dialog, "UsernameBox") == user, "New connection: the username is optional"));
        With(new QuickConnectDialog(), dialog => Expect(Placeholder(dialog, "QuickUsernameBox") == user, "Quick Connect: the username is optional"));
        With(new AddSeveralDialog([]), dialog => Expect(Placeholder(dialog, "UserBox") == user && !Words(dialog).Contains("(optional)", StringComparison.Ordinal), $"Add several: the username is optional in the same words ({Words(dialog)})"));
        With(new TemplateEditorDialog("New template", []), dialog => Expect(Placeholder(dialog, "TemplateUsernameBox") == user, "Template: the username is optional"));

        var folder = Directory.CreateTempSubdirectory("rdplex-third-review-");
        try
        {
            With(DialogTemplateChecks.Dialogs(folder.FullName).Single(item => item.Name == "Settings").Create(), dialog =>
            {
                Page(dialog, 0);
                Expect(!Words(dialog).Contains("twice", StringComparison.Ordinal), $"Settings promises no number of compact rows ({Words(dialog)})");
                Page(dialog, 2);
                Expect(!Words(dialog).Contains("Every shortcut", StringComparison.Ordinal), $"Settings doesn't say that the list has every shortcut ({Words(dialog)})");
            });
            With(SurfaceCaptures.Shortcuts(folder.FullName), dialog =>
            {
                Expect(Words(dialog).Contains("Ctrl+Alt+Break", StringComparison.Ordinal), "Keyboard shortcuts say how to leave full screen");
                Expect(Words(dialog).Contains("Open Go to…", StringComparison.Ordinal), "and which window Ctrl+Shift+P opens");
            });
        }
        finally { folder.Delete(recursive: true); }

        // A tag and its number stand in the middle of their row.
        With(new TagManagerDialog(four, (_, _) => false), dialog =>
        {
            var row = (ListBoxItem)((ListBox)dialog.FindName("ManagedTags")).ItemContainerGenerator.ContainerFromIndex(0);
            var off = HomeChecks.Descendants<TextBlock>(row).Select(text => text.TranslatePoint(new Point(0, text.DesiredSize.Height / 2), row).Y - row.ActualHeight / 2).ToArray();
            Expect(off.Length == 2 && off.All(distance => Math.Abs(distance) < 1), $"Manage tags: a row's texts are off its middle ({string.Join(", ", off.Select(distance => $"{distance:0.0}"))})");
        });

        // Nothing to copy, no button for it.
        var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Payments database", "payments-database-01.example.test", 3389, "", "");
        With(new SecurityDetailsDialog(new RdpSessionSnapshot(1, RdpSessionState.Connecting, RdpEndReason.None, "Synthetic", null, identity)), dialog =>
            Expect(!((UIElement)dialog.FindName("SecurityCopyButton")).IsVisible, "Connection security with nothing reported has no Copy details"));
        Report(failed);
    }

    /// <summary>The backup doesn't list something that RDPlex never has, and says once that it's done.</summary>
    public static void Backup() => HomeChecks.WithWindow((window, _) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        // Nothing is written: only what the window says afterwards counts.
        var dialog = new WorkspaceBackupDialog(window.CaptureWorkspaceBackup, _ => Path.Combine(Path.GetTempPath(), "Workspace.rdcmbackup"), (_, _, _, _, _, _, _) => { }) { Owner = window, ShowActivated = false };
        dialog.Show();
        try
        {
            for (var wait = 0; wait < 100 && ((UIElement)dialog.FindName("Review")).Visibility != Visibility.Visible; wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(50));
            var excluded = ((TextBlock)dialog.FindName("ExcludedData")).Text;
            Expect(!excluded.Contains("credentials", StringComparison.Ordinal) && excluded.EndsWith("RDPlex never stores passwords, so a backup has none.", StringComparison.Ordinal), $"passwords aren't something it leaves out, but something it never has ({excluded})");
            dialog.Dispatcher.BeginInvoke(() => ((Button)dialog.FindName("ChooseLocation")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            var heading = (TextBlock)dialog.FindName("BackupHeading");
            for (var wait = 0; wait < 100 && heading.Text != "Backup created"; wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(50));
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
            var status = ((TextBlock)dialog.FindName("BackupStatus")).Text;
            Expect(heading.Text == "Backup created" && status.Length > 0 && !status.Contains("created", StringComparison.OrdinalIgnoreCase), $"it says once that the backup is created ({heading.Text}, {status})");
        }
        finally { dialog.Close(); }
        Report(failed);
    });

    private static void With(Window dialog, Action<Window> look)
    {
        dialog.ShowActivated = dialog.ShowInTaskbar = false;
        dialog.Show();
        try
        {
            LayoutAuditWindows.Idle(dialog);
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(60));
            look(dialog);
        }
        finally { dialog.Close(); }
    }

    private static void Report(List<string> failed)
    {
        if (failed.Count > 0) throw new InvalidOperationException("Third review check failed: " + string.Join(". ", failed) + ".");
    }

    private sealed class Probe(ReachabilityResult result) : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) => Task.FromResult(result);
    }
}
