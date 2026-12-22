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
using Size = System.Windows.Size;

/// <summary>What the second independent review of the interface's pictures found, each kept right by a check. Fictional data only.</summary>
internal static class SecondReviewChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>The status bar says what the session's page says, and a session that waits for its computer isn't counted as failed.</summary>
    public static void StatusBar() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var tab = open("Alpha");
        typeof(MainWindow).GetMethod("WireRecovery", NonPublicInstance)!.Invoke(window, [tab]);
        var status = (TextBlock)window.FindName("StatusText");
        var summary = (TextBlock)window.FindName("SessionSummaryText");
        window.ReachabilityProbe = new Probe(new(NameCheck.NotFound, PortCheck.NotChecked));
        typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [tab,
            new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.None, "Synthetic", null, tab.Identity, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516))]);
        HomeChecks.Idle(window);
        void ExpectSame(string when) => Expect(status.Text == $"Alpha: {tab.View!.StateTitle.Text}", $"{when} the page says '{tab.View!.StateTitle.Text}' and the status bar '{status.Text}'");
        ExpectSame("after a failure");
        Expect(summary.Text.Contains("1 failed", StringComparison.Ordinal), $"a failed session is counted as failed ({summary.Text})");
        window.Dispatcher.BeginInvoke(() => tab.View!.CheckConnectionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
        for (var wait = 0; wait < 50 && tab.Recovery.Checked is null; wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(50));
        ExpectSame("after a check that didn't find the name");
        window.ReachabilityProbe = new Probe(new(NameCheck.Resolved, PortCheck.TimedOut));
        tab.View!.WaitSwitch.IsChecked = true;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(200));
        ExpectSame("while it waits");
        PaletteSession Listed() => ((IReadOnlyList<PaletteSession>)typeof(MainWindow).GetMethod("ReadPaletteSessions", NonPublicInstance)!.Invoke(window, [])!).Single(session => session.Id == tab.Identity.SessionId);
        Expect(Listed() is { Group: SessionPaletteFilter.Waiting, StateLabel: "Waiting" }, $"Go to… lists it as waiting too ({Listed().StateLabel})");
        status.Text = "Something else was saved.";
        typeof(MainWindow).GetMethod("ShowRecovery", NonPublicInstance)!.Invoke(window, [tab, false]);
        Expect(status.Text == "Something else was saved.", $"a wait leaves another message alone ({status.Text})");
        window.Dispatcher.Invoke(() => typeof(MainWindow).GetMethod("ShowSessionStatus", NonPublicInstance)!.Invoke(window, [tab]));
        Expect(summary.Text.Contains("1 waiting", StringComparison.Ordinal) && !summary.Text.Contains("failed", StringComparison.Ordinal), $"and it's counted as waiting ({summary.Text})");
        tab.View.WaitSwitch.IsChecked = false;
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
        ExpectSame("after the wait was stopped");
        Expect(summary.Text.Contains("1 failed", StringComparison.Ordinal), $"and then it's counted as failed again ({summary.Text})");
        Expect(Listed().Group == SessionPaletteFilter.Failed, "and Go to… lists it as failed again");

        // Also without a reported reason, and for a Quick Connect session, whose address stays out of the status bar.
        tab = open("Bravo");
        foreach (var (identity, name) in new[] { (tab.Identity, "Bravo"), (SessionIdentity.ForQuickConnect(new("private.example.test", 3389, "")), "Private Quick Connect") })
        {
            foreach (var failure in new[] { null, new RdpFailureInfo(RdpFailureCategory.Unreachable, 516) })
            {
                typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [tab,
                    new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.ConnectFailed, "Connection not established", null, identity, failure)]);
                HomeChecks.Idle(window);
                Expect(status.Text.StartsWith(name, StringComparison.Ordinal) && status.Text.EndsWith($": {tab.View!.StateTitle.Text}", StringComparison.Ordinal) &&
                       !status.Text.Contains("example.test", StringComparison.Ordinal),
                    $"{name}, {failure?.Category.ToString() ?? "no reason reported"}: the page says '{tab.View!.StateTitle.Text}' and the status bar '{status.Text}'");
            }
        }
        Report(failed);
    });

    /// <summary>Go to… shows a connection's details whole or not at all, and its environment; a few pinned views need no scroll bar.</summary>
    public static void Lists() => HomeChecks.WithWindow((window, open) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var alpha = window.Profiles.Single(profile => profile.Name == "Alpha");
        alpha.Environment = "Production";
        alpha.Username = "CORPORATE-SERVICES\\administrator.payments";
        window.Profiles.Single(profile => profile.Name == "Bravo").Name = "A payments application server with a name that takes all the room there is";
        typeof(MainWindow).GetMethod("ShowCommandPalette", NonPublicInstance, [typeof(string), typeof(bool)])!.Invoke(window, ["example.test", false]);
        var palette = window.OwnedWindows.OfType<CommandPalette>().Single();
        LayoutAuditWindows.Idle(palette);
        var results = (ListBox)palette.FindName("ResultsList");
        var rows = results.Items.Cast<PaletteItem>().Select((item, index) => (Item: item, Row: (ListBoxItem)results.ItemContainerGenerator.ContainerFromIndex(index)))
            .Where(row => row.Item.Kind == PaletteItemKind.Connection && row.Row is not null).ToArray();
        Expect(rows.Length == 4, $"Go to… finds the four connections ({rows.Length})");
        foreach (var (item, row) in rows)
        {
            foreach (var text in HomeChecks.Descendants<TextBlock>(row).Where(text => text.IsVisible && text.Opacity > 0 && text.Text.Length > 0 && text.Text.Trim() != item.Title))
            {
                var whole = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight };
                whole.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Expect(text.RenderSize.Width >= whole.DesiredSize.Width - 1, $"Go to…, {item.Title}: '{text.Text}' is cut ({text.RenderSize.Width:0} of {whole.DesiredSize.Width:0})");
            }
        }
        Expect(HomeChecks.Descendants<TextBlock>(rows.Single(row => row.Item.Title == "Delta").Row).Any(text => text.IsVisible && text.Text.StartsWith("delta.example.test", StringComparison.Ordinal)),
            "Go to… shows an address that has room");
        var production = rows.Single(row => row.Item.Title == "Alpha").Row;
        Expect(HomeChecks.Descendants<TextBlock>(production).Any(text => text.IsVisible && text.Text == "Production"), "Go to… says that a connection is Production before Enter opens it");
        Expect(AutomationProperties.GetName(production).Contains("Production environment", StringComparison.Ordinal), $"and it's read out ({AutomationProperties.GetName(production)})");
        palette.Close();

        // Beside a session: three pinned views show whole, and of more than three a part of the fourth shows that there are more.
        open("Charlie");
        var pins = (ItemsControl)window.FindName("PinnedViewsList");
        var scroller = (ScrollViewer)window.FindName("PinnedViewsScroller");
        foreach (var (count, scrolls) in new[] { (1, false), (3, false), (4, true) })
        {
            pins.ItemsSource = Enumerable.Range(1, count).Select(index => new SavedView(Guid.NewGuid(), $"View {index}", "sql", ConnectionListMode.All)).ToArray();
            pins.Visibility = Visibility.Visible;
            HomeChecks.Idle(window);
            Expect(scroller.ScrollableHeight > 0 == scrolls, $"{count} pinned views {(scrolls ? "scroll" : "fit")} (they need {scroller.ExtentHeight:0} of {scroller.ViewportHeight:0})");
        }
        Report(failed);
    });

    /// <summary>What a dialog has to tell is there, and in words that can be taken one way only.</summary>
    public static void Dialogs()
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        static string Words(DependencyObject root) => string.Join(" | ", HomeChecks.Descendants<TextBlock>(root).Where(text => text.IsVisible && text.Text.Length > 0).Select(text => text.Text));
        static string? Placeholder(Window dialog, string name) => UiAssist.GetPlaceholder((DependencyObject)dialog.FindName(name));

        // Security names the connection it's about, and what isn't known yet isn't a list of "Unknown".
        var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Payments database", "payments-database-01.example.test", 3389, "", "");
        With(new SecurityDetailsDialog(SecurityChecks.Usual(identity)), dialog =>
        {
            Expect(Words(dialog).Contains(identity.Name, StringComparison.Ordinal) && Words(dialog).Contains(identity.Host, StringComparison.Ordinal), $"Connection security names its connection ({Words(dialog)})");
            Expect(!Words(dialog).Contains("asked for Default", StringComparison.Ordinal), "Connection security has no 'asked for Default'");
        });
        With(new SecurityDetailsDialog(new RdpSessionSnapshot(1, RdpSessionState.Connecting, RdpEndReason.None, "Synthetic", null, identity)), dialog =>
            Expect(!Words(dialog).Contains("Unknown", StringComparison.Ordinal) && Words(dialog).Contains("when the session is connected", StringComparison.Ordinal), $"with nothing reported, Connection security says so once ({Words(dialog)})"));
        With(new SecurityDetailsDialog(SecurityChecks.Usual(SessionIdentity.ForQuickConnect(new("private.example.test", 3389, "")))), dialog =>
            Expect(!Words(dialog).Contains("private.example.test", StringComparison.Ordinal), "a Quick Connect session's address stays off the page, as in its tab"));

        // What couldn't be read is said, and not left out for shortness.
        foreach (var (policy, said) in new[]
        {
            (new PolicyDword(PolicyReadState.Unreadable), "couldn't be read"), (new PolicyDword(PolicyReadState.Invalid), "a value RDPlex doesn't know"),
            (new PolicyDword(PolicyReadState.Configured, (int)ServerAuthenticationMode.Required), "A Windows policy says to connect only with proof")
        })
        {
            var auth = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, (int)ServerAuthentication.RequestedMode, policy);
            var row = SecurityDetails.For(SecurityChecks.Usual(identity) with { ServerAuthentication = auth }).First();
            Expect(row.Explanation.Contains("Remote Desktop's setting is to ask when there's no proof", StringComparison.Ordinal), $"Connection security, policy {policy.State}: Remote Desktop's own setting is said too ({row.Description})");
            Expect(row.Value == "Unknown." && row.Explanation.Contains(said, StringComparison.Ordinal), $"Connection security, policy {policy.State}: it says so ({row.Description})");
        }

        var unread = SecurityDetails.For(SecurityChecks.Usual(identity) with { ServerAuthentication = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, null, (int?)null) }).First();
        Expect(unread.Explanation.Contains("No Windows policy is set.", StringComparison.Ordinal) && unread.Explanation.Contains("Remote Desktop's setting couldn't be read.", StringComparison.Ordinal),
            $"Connection security, setting not read: it says so ({unread.Description})");

        // An empty field says what empty means.
        With(new SearchFiltersDialog(["Sydney"], ["sql"]), dialog =>
        {
            Expect(Placeholder(dialog, "FilterGroupBox") == "Any group" && Placeholder(dialog, "FilterTagBox") == "Any tag", "Filters: an empty group or tag says that any will do");
            Expect(Words(dialog).Contains("Any group", StringComparison.Ordinal), $"and it shows ({Words(dialog)})");
        });
        ConnectionProfile[] two = [new() { Name = "Web 01", Host = "web-01.example.test", Group = "Sydney" }, new() { Name = "Web 02", Host = "web-02.example.test", Group = "Sydney" }];
        With(new MoveToGroupDialog(two, []), dialog => Expect(Words(dialog).Contains("Choose or type a group", StringComparison.Ordinal), $"Move to group: the empty field says what to do ({Words(dialog)})"));
        With(new BulkEditDialog(two, ["Sydney"]), dialog => Expect(Words(dialog).Contains("Keep current", StringComparison.Ordinal), $"Edit selected connections: the empty group says that it stays ({Words(dialog)})"));

        // What a template does with the Display and Devices pages is said by the page itself, as it is now.
        With(new TemplateEditorDialog("New template", []), dialog =>
        {
            var pages = (ListBox)dialog.FindName("PageList");
            pages.SelectedIndex = 1;
            LayoutAuditWindows.Idle(dialog);
            var before = Words(dialog);
            ((ComboBox)dialog.FindName("TemplateScaleBox")).SelectedIndex = 2;
            LayoutAuditWindows.Idle(dialog);
            Expect(before.Contains("Connections keep their own display settings", StringComparison.Ordinal) && !Words(dialog).Contains("Connections keep their own display settings", StringComparison.Ordinal) &&
                   Words(dialog).Contains("sets all five", StringComparison.Ordinal), $"Template, Display: the page says what it does now ({before} -> {Words(dialog)})");
            pages.SelectedIndex = 2;
            LayoutAuditWindows.Idle(dialog);
            var choices = ((Selector)dialog.FindName("TemplateClipboardBox")).Items.Cast<object>().Select(item => item.ToString()).ToArray();
            Expect(choices.SequenceEqual(["Not set", "Allow", "Block"]), $"Template, Devices: what isn't copied is called that ({string.Join(", ", choices)})");
        });

        // A restore says the name that is there now and the one that comes back.
        var id = Guid.NewGuid();
        ConnectionProfile now = new() { Id = id, Name = "File server", Host = "files.example.test", Group = "Sydney" }, then = new() { Id = id, Name = "File server (old)", Host = "files.example.test", Group = "Sydney" };
        var restore = ProfileChangePlan.Restore([now], [then]).Rows.Single(row => row.Action == "Replace");
        Expect(restore.Reason.Contains("name from “File server” to “File server (old)”", StringComparison.Ordinal), $"Restore says which name goes and which comes ({restore.Reason})");

        var folder = Directory.CreateTempSubdirectory("rdplex-second-review-");
        try
        {
            var template = new ConnectionTemplate(Guid.NewGuid(), "Web tier", 3389, "Sydney");
            With(new TemplateManagerDialog(new TemplateStore(Path.Combine(folder.FullName, "templates.json")), [template], ["SQL 01"]), dialog =>
                Expect(Words(dialog).Contains("SQL 01", StringComparison.Ordinal), $"Templates name the connection that Apply changes ({Words(dialog)})"));
            With(DialogTemplateChecks.Dialogs(folder.FullName).Single(item => item.Name == "Settings").Create(), dialog =>
            {
                ((ListBox)dialog.FindName("PageList")).SelectedIndex = 2;
                LayoutAuditWindows.Idle(dialog);
                var version = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
                Expect(Words(dialog).Contains(version, StringComparison.Ordinal), $"Settings says which version this is ({Words(dialog)})");
            });
        }
        finally { folder.Delete(recursive: true); }
        Report(failed);
    }

    /// <summary>The backup says that notes stay out while they do, and where the file went.</summary>
    public static void Backup() => HomeChecks.WithWindow((window, _) =>
    {
        var failed = new List<string>();
        void Expect(bool okay, string what) { if (!okay) failed.Add(what); }
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
        var folder = Path.Combine(Path.GetTempPath(), "Fictional backups");
        // Nothing is written: only what the window says afterwards counts.
        var dialog = new WorkspaceBackupDialog(window.CaptureWorkspaceBackup, _ => Path.Combine(folder, "Workspace of today.rdcmbackup"), (_, _, _, _, _, _, _) => { }) { Owner = window, ShowActivated = false };
        dialog.Show();
        try
        {
            for (var wait = 0; wait < 100 && ((UIElement)dialog.FindName("Review")).Visibility != Visibility.Visible; wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(50));
            var excluded = (TextBlock)dialog.FindName("ExcludedData");
            var notes = (CheckBox)dialog.FindName("IncludeNotes");
            Expect(excluded.Text.StartsWith("Notes, ", StringComparison.Ordinal) && AutomationProperties.GetName(excluded).Contains("Notes, ", StringComparison.Ordinal), $"without notes, they are named as not included ({excluded.Text})");
            notes.IsChecked = true;
            Expect(!excluded.Text.Contains("otes", StringComparison.Ordinal) && !AutomationProperties.GetName(excluded).Contains("otes", StringComparison.Ordinal), $"with notes, they aren't ({excluded.Text})");
            Expect($"{dialog.Title}…" == commands.Get("workspace.backup").Title && (window.FindName("WorkspaceBackupMenuItem") as MenuItem)?.Header as string == commands.Get("workspace.backup").Title,
                $"the backup has one name ({dialog.Title}, {commands.Get("workspace.backup").Title}, {(window.FindName("WorkspaceBackupMenuItem") as MenuItem)?.Header})");
            dialog.Dispatcher.BeginInvoke(() => ((Button)dialog.FindName("ChooseLocation")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            for (var wait = 0; wait < 100 && !((TextBlock)dialog.FindName("BackupStatus")).Text.Contains("created", StringComparison.Ordinal); wait++) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(50));
            var words = string.Join(" | ", HomeChecks.Descendants<TextBlock>(dialog).Where(text => text.IsVisible && text.Text.Length > 0).Select(text => text.Text)) + " | " + ((System.Windows.Controls.TextBox)dialog.FindName("SavedPlace")).Text;
            Expect(((UIElement)dialog.FindName("SavedPlace")).IsVisible && words.Contains("Workspace of today.rdcmbackup", StringComparison.Ordinal) && words.Contains(folder, StringComparison.Ordinal), $"a finished backup says its file and folder ({words})");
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
        if (failed.Count > 0) throw new InvalidOperationException("Second review check failed: " + string.Join(". ", failed) + ".");
    }

    private sealed class Probe(ReachabilityResult result) : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) => Task.FromResult(result);
    }
}
