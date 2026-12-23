using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RDCM;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// 2.8: fewer steps for everyday jobs. The name that follows the computer (I1), Enter in the search box (I2), the last
/// backup's date (I3), the environment filter (I6), Clear selection (I12) and the tab keys (O22). Synthetic data only.
/// </summary>
internal static class FewerStepsChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void RunAll(Action<string, Action> run)
    {
        run("search I6: env: finds an environment by its name or the start of it and env:none those without one; anything else stays ordinary text, so views saved by earlier versions still open", EnvironmentQuery);
        run("settings I3: the last backup's date is saved only once there is one, and says today, yesterday or the date", LastBackupSetting);
    }

    public static void RunDesktop(Action<string, Action> run)
    {
        run("New connection I1: the name follows the computer until a name is typed, clearing it turns that back on, and a saved connection is never renamed", NameFollowsComputer);
        run("Search box I2: Enter connects to the only connection left, otherwise goes to the list, never connects to a row that can't be seen, and still asks before Production", EnterInSearch);
        run("Filters I6: an environment chosen in Add filters narrows the list, Go to… and open sessions", EnvironmentFilter);
        run("Workspace backup I3: the menu and the window say when the last backup was made, and only a finished backup counts", LastBackup);
        run("Selection I12: Clear selection beside the number clears it, on Home and beside a session", ClearSelection);
        run("Tab keys O22: Ctrl+9 goes to the last tab and Ctrl+F4 closes one, and neither acts on keys typed in a remote desktop", TabKeys);
        run("Session names: a session that reconnects after its connection was renamed has the new name in its tab, its page, its menu and its own window", RenamedSession);
        run("Settings O1: Ctrl+Alt+arrow keys leave a session only when turned on, which is saved at once and applies to new tabs only", ArrowKeysLeave);
    }

    private static void RenamedSession()
    {
        // Bound but not listening, so the connection is refused at once.
        using var reserved = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        reserved.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        HomeChecks.WithWindow((window, _) =>
        {
            void Invoke(string method, Type[] types, params object[] arguments) =>
                typeof(MainWindow).GetMethod(method, NonPublicInstance, types)!.Invoke(window, arguments);
            Invoke("OpenTab", [typeof(ConnectionProfile)], window.Profiles.Single(profile => profile.Name == "Alpha"));
            var tab = window.Tabs.Single();
            try
            {
                Until(window, () => tab.Snapshot is { State: RdpSessionState.Failed or RdpSessionState.Disconnected } && !tab.Session.HasActiveSession);
                void Rename(string name) => Invoke("ApplySnapshot", [typeof(WorkspaceTab), typeof(RdpSessionSnapshot)], tab,
                    tab.Snapshot! with { Sequence = tab.Snapshot!.Sequence + 1, Identity = tab.Identity with { Name = name } });
                void NowIs(string name, string before, string where)
                {
                    HomeChecks.Idle(window);
                    var said = Said(tab).ToArray();
                    var old = said.Where(text => text.Contains(before, StringComparison.Ordinal)).Distinct().ToArray();
                    Check(old.Length == 0, $"{where}, nothing says “{before}” any more ({string.Join(" | ", old)})");
                    Check(said.Count(text => text.Contains(name, StringComparison.Ordinal)) >= 15, $"{where}, the parts are named ({said.Count(text => text.Contains(name, StringComparison.Ordinal))})");
                }
                Rename("Echo");
                NowIs("Echo", "Alpha", "in its tab");
                ((CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!).Get("session.newwindow").Execute();
                HomeChecks.Idle(window);
                Check(tab.SeparateWindow is not null, "the session is in its own window");
                Rename("Foxtrot");
                NowIs("Foxtrot", "Echo", "in its own window");
            }
            finally
            {
                Invoke("CloseTab", [typeof(WorkspaceTab), typeof(bool)], tab, false);
                HomeChecks.Idle(window);
            }
        }, "127.0.0.1", ((System.Net.IPEndPoint)reserved.LocalEndPoint!).Port);
    }

    private static void ArrowKeysLeave()
    {
        using var reserved = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        reserved.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        HomeChecks.WithWindow((window, _) =>
        {
            var store = (AppSettingsStore)typeof(MainWindow).GetField("_settingsStore", NonPublicInstance)!.GetValue(window)!;
            var path = store.FilePath;
            bool InFile() => File.ReadAllText(path).Contains("ArrowKeysLeaveSession", StringComparison.Ordinal);
            void Set(bool leave) => typeof(MainWindow).GetMethod("SetArrowKeysLeaveSession", NonPublicInstance)!.Invoke(window, [leave]);
            Check(!InFile(), "a file without the choice is as before");
            WorkspaceTab Open(string name)
            {
                typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
                    .Invoke(window, [window.Profiles.Single(profile => profile.Name == name)]);
                return window.Tabs[^1];
            }
            try
            {
                var alpha = Open("Alpha");
                Check(!alpha.Session.ArrowKeysLeaveSession, "off, the keys go to the remote computer");
                Set(true);
                Check(InFile() && new AppSettingsStore(path).Load().ArrowKeysLeaveSession, "turned on, it's saved at once");
                var bravo = Open("Bravo");
                Check(bravo.Session.ArrowKeysLeaveSession && !alpha.Session.ArrowKeysLeaveSession, "a new tab has it, the open one keeps what it had");
                Set(false);
                Check(!InFile() && bravo.Session.ArrowKeysLeaveSession && !Open("Charlie").Session.ArrowKeysLeaveSession, "turned off, it's gone from the file and from new tabs");
            }
            finally
            {
                foreach (var tab in window.Tabs.ToArray())
                    typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance, [typeof(WorkspaceTab), typeof(bool)])!.Invoke(window, [tab, false]);
                HomeChecks.Idle(window);
            }
        }, "127.0.0.1", ((System.Net.IPEndPoint)reserved.LocalEndPoint!).Port);

        var changes = new List<bool>();
        foreach (var set in new Action<bool>?[] { null, changes.Add })
        {
            var dialog = new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }, setArrowKeysLeave: set) { ShowActivated = false, ShowInTaskbar = false };
            try
            {
                dialog.Show();
                var option = (CheckBox)dialog.FindName("ArrowKeysLeaveBox");
                var always = EmbeddedRdpControl.ArrowKeysAlwaysLeave;
                Check(option.IsChecked == always && option.IsEnabled == (set is not null && !always) && changes.Count == 0, "Settings shows it off, and only where it can be saved; older Windows has no choice, and shows it on");
                if (set is null || always) continue;
                Check(new System.Windows.Automation.Peers.CheckBoxAutomationPeer(option).GetName() == "Leave a session with Ctrl+Alt+arrow keys" &&
                      AutomationProperties.GetHelpText(option).Contains("The remote computer no longer gets", StringComparison.Ordinal) &&
                      AutomationProperties.GetHelpText(option).Contains("new tabs", StringComparison.Ordinal), "it says what it costs and when it applies");
                option.IsChecked = true;
                option.IsChecked = false;
                Check(changes.SequenceEqual([true, false]), "each change is applied at once");
            }
            finally { dialog.Close(); }
        }
    }

    /// <summary>Everything a tab, its page, its menu and its own window say, on screen and to a screen reader.</summary>
    private static IEnumerable<string> Said(WorkspaceTab tab)
    {
        var seen = new HashSet<DependencyObject>();
        var open = new Stack<DependencyObject>(new DependencyObject?[] { tab.Container, tab.Container.Header as DependencyObject, tab.Container.Content as DependencyObject, tab.Container.ContextMenu, tab.View, tab.SeparateWindow }.OfType<DependencyObject>());
        while (open.TryPop(out var part))
        {
            if (!seen.Add(part)) continue;
            foreach (var child in LogicalTreeHelper.GetChildren(part).OfType<DependencyObject>()) open.Push(child);
            if (part is Visual) for (var index = 0; index < VisualTreeHelper.GetChildrenCount(part); index++) open.Push(VisualTreeHelper.GetChild(part, index));
            foreach (var text in new[] { AutomationProperties.GetName(part), AutomationProperties.GetHelpText(part), (part as FrameworkElement)?.ToolTip as string, (part as TextBlock)?.Text, (part as Window)?.Title })
                if (!string.IsNullOrEmpty(text)) yield return text;
        }
    }

    private static void EnvironmentQuery()
    {
        ConnectionProfile Labelled(string? environment) => new() { Name = "Server", Host = "server.example.test", Environment = environment };
        string Found(string search) => string.Join(",", new[] { "Production", "Staging", "Test", "Development", null }
            .Where(environment => ConnectionSearch.Matches(SearchQuery.Parse(search), Labelled(environment))).Select(environment => environment ?? "none"));
        foreach (var (search, expected) in new[]
                 {
                     ("env:production", "Production"), ("ENV:Prod", "Production"), ("env:p", "Production"), ("env:\"staging\"", "Staging"),
                     ("env:test", "Test"), ("env:dev", "Development"), ("env:none", "none"), ("env:prod server", "Production"),
                     ("env:prod other", ""), ("env:prod env:test", ""), ("environment", ""), ("server", "Production,Staging,Test,Development,none")
                 })
            Check(Found(search) == expected, $"“{search}” finds {expected} (found {Found(search)})");
        Check(SearchQuery.Parse("env:prod") is { HasFilters: true, Error: null, Terms.Count: 0 }, "env: is a filter, not a word to look for");
        // Up to 2.7 env: was ordinary text, so a saved view may hold any of these.
        foreach (var (search, term) in new[] { ("env:uat", "env:uat"), ("env:", "env:"), ("Env:\"blue green\"", "Env:blue green"), ("env:\"\"", "env:") })
            Check(SearchQuery.Parse(search) is { Error: null, HasFilters: false } text && text.Terms.SequenceEqual([term]) && text.Hint is { } hint &&
                  hint.Contains("production", StringComparison.Ordinal) && hint.Contains("none", StringComparison.Ordinal), $"“{search}” is text, with a hint at what env: takes ({SearchQuery.Parse(search).Hint})");
        Check(SearchQuery.Parse("env:prod").Hint is null && SearchQuery.Parse("web").Hint is null, "no hint where none is needed");
        ConnectionProfile Tagged(string tag) => new() { Name = "Server", Host = "server.example.test", Tags = [tag] };
        Check(ConnectionSearch.Matches(SearchQuery.Parse("env:uat"), Tagged("env:uat")) && ConnectionSearch.Matches(SearchQuery.Parse("env:production"), Tagged("env:production")) &&
              ConnectionSearch.Matches(SearchQuery.Parse("env:prod"), Tagged("env:production")) && ConnectionSearch.Matches(SearchQuery.Parse("env:prod"), Tagged("env:prod-eu")) && !ConnectionSearch.Matches(SearchQuery.Parse("env:test"), Tagged("env:production")) &&
              !ConnectionSearch.Matches(SearchQuery.Parse("env:prod"), Tagged("env:")), "a tag written that way is still found");

        var folder = Directory.CreateTempSubdirectory("rdplex-env-view-");
        try
        {
            // The words are put in afterwards, as 2.7 saved them: this version has to read them, or every saved view would be gone.
            var path = Path.Combine(folder.FullName, "savedviews.json");
            new SavedViewStore(path).Save([new(Guid.NewGuid(), "Acceptance", "first-text", ConnectionListMode.All), new(Guid.NewGuid(), "Half typed", "second-text", ConnectionListMode.All)]);
            File.WriteAllText(path, File.ReadAllText(path).Replace("first-text", "env:uat", StringComparison.Ordinal).Replace("second-text", "env:", StringComparison.Ordinal));
            Check(new SavedViewStore(path).Load().Select(view => view.Search).SequenceEqual(["env:uat", "env:"]), "a file with such views still opens");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void LastBackupSetting()
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-last-backup-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            new AppSettingsStore(path).Save(new AppSettings());
            Check(!File.ReadAllText(path).Contains("LastBackup", StringComparison.Ordinal), "without a backup the settings file is as before");
            var at = new DateTimeOffset(2026, 12, 23, 14, 5, 0, TimeSpan.FromHours(11));
            var store = new AppSettingsStore(path);
            var settings = store.Load();
            settings.LastBackupAt = at;
            store.Save(settings);
            Check(new AppSettingsStore(path).Load().LastBackupAt == at, "the date comes back");
        }
        finally { folder.Delete(recursive: true); }
        var now = new DateTime(2026, 12, 23, 18, 0, 0);
        DateTimeOffset Local(DateTime time) => new(time);
        Check(LastBackupText.For(null, now) == "No backup recorded on this PC", LastBackupText.For(null, now));
        Check(LastBackupText.For(Local(now.AddHours(-2)), now) == $"Last backup: Today, {now.AddHours(-2):t}", LastBackupText.For(Local(now.AddHours(-2)), now));
        Check(LastBackupText.For(Local(now.AddDays(-1)), now) == "Last backup: Yesterday", LastBackupText.For(Local(now.AddDays(-1)), now));
        Check(LastBackupText.For(Local(now.AddDays(-40)), now) == $"Last backup: {now.AddDays(-40):d}", LastBackupText.For(Local(now.AddDays(-40)), now));
    }

    private static void NameFollowsComputer()
    {
        var saved = new ConnectionProfile { Name = "Build server", Host = "build.example.test" };
        var dialog = new ProfileDialog(existingProfiles: [saved]);
        var (host, name) = (Find<TextBox>(dialog, "HostBox"), Find<TextBox>(dialog, "NameBox"));
        host.Text = "web";
        host.Text = " web01.example.test ";
        Check(name.Text == "web01.example.test" && Find<TextBlock>(dialog, "HeadingText").Text == "web01.example.test", $"the name follows the computer ({name.Text})");
        name.Text = "Web 01";
        host.Text = "web02.example.test";
        Check(name.Text == "Web 01", "a typed name stays");
        name.Text = "";
        Check(name.Text == "", "an emptied name stays empty while it's being typed");
        host.Text = "web03.example.test";
        Check(name.Text == "web03.example.test", "clearing the name turns it back on");
        name.Text = " ";
        name.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
        Check(name.Text == "web03.example.test", "leaving the name empty fills it in again");
        host.Text = "";
        Check(name.Text == "", "without a computer there is no name to follow");
        host.Text = "db.example.test";
        Check(name.Text == "db.example.test", "and with one there is again");

        // Tab from the computer to the name: what is typed there takes the filled name's place.
        name.RaiseEvent(new RoutedEventArgs(UIElement.GotFocusEvent));
        Check(name.SelectedText == "db.example.test", $"a filled name is selected when the box gets the keyboard ({name.SelectedText})");
        name.SelectedText = "Database";
        Check(name.Text == "Database", $"typing replaces it ({name.Text})");
        name.Select(0, 0);
        name.RaiseEvent(new RoutedEventArgs(UIElement.GotFocusEvent));
        Check(name.SelectedText == "", "a typed name is left alone");
        ClickedName();

        foreach (var (label, editor) in new[]
                 {
                     ("a saved connection", new ProfileDialog(saved, [saved])),
                     ("a duplicate", new ProfileDialog(saved, [saved], duplicate: true)),
                     ("a Quick Connect session", ProfileDialog.ForQuickConnectSession(new SessionIdentity(Guid.NewGuid(), null, "Private", "quick.example.test", 3389, "", ""), []))
                 })
        {
            var before = Find<TextBox>(editor, "NameBox").Text;
            Find<TextBox>(editor, "HostBox").Text = "other.example.test";
            Check(before.Length > 0 && Find<TextBox>(editor, "NameBox").Text == before, $"{label} is never renamed");
            Find<TextBox>(editor, "NameBox").Text = "";
            Find<TextBox>(editor, "HostBox").Text = "another.example.test";
            Find<TextBox>(editor, "NameBox").RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Check(Find<TextBox>(editor, "NameBox").Text == "", $"{label} isn't given a name either");
        }
    }

    /// <summary>The first click into a filled name selects it, as Tab does; the click itself would only place the cursor.</summary>
    private static void ClickedName()
    {
        var dialog = new ProfileDialog(existingProfiles: []) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            dialog.Show();
            dialog.Activate();
            HomeChecks.Idle(dialog);
            var (host, name) = (Find<TextBox>(dialog, "HostBox"), Find<TextBox>(dialog, "NameBox"));
            host.Text = "db.example.test";
            host.Focus();
            bool Press()
            {
                var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                name.RaiseEvent(press);
                return press.Handled;
            }
            Check(Press() && name.IsKeyboardFocusWithin && name.SelectedText == "db.example.test", $"the first click selects a filled name ({name.SelectedText})");
            Check(!Press(), "the next click places the cursor as usual");
        }
        finally
        {
            // As it was opened, so that closing it doesn't ask about changes.
            Find<TextBox>(dialog, "HostBox").Text = "";
            Find<TextBox>(dialog, "NameBox").Text = "";
            dialog.Close();
        }
    }

    private static void EnterInSearch() => HomeChecks.WithWindow((window, open) =>
    {
        var asked = new List<string>();
        window.ProductionPrompt = profile => { asked.Add(profile.Name); return false; };
        window.ShortcutModifiers = () => ModifierKeys.None;
        var (search, list) = (Find<TextBox>(window, "SearchBox"), Find<ListBox>(window, "ConnectionsList"));
        var status = Find<TextBlock>(window, "StatusText");
        object? Focused() => FocusManager.GetFocusedElement(window);
        void Type(string text)
        {
            list.UnselectAll();
            search.Focus();
            search.Text = text;
            HomeChecks.Idle(window);
        }

        // On Home every row is by name, with no groups.
        Type("");
        Press(search, Key.Enter);
        HomeChecks.Idle(window);
        Check(asked.Count == 0 && Focused() is ListBoxItem { DataContext: ConnectionProfile { Name: "Alpha" } }, $"with nothing typed Enter goes to the list ({Focused()})");
        Type("a");
        Press(search, Key.Enter);
        HomeChecks.Idle(window);
        Check(asked.Count == 0 && Focused() is ListBoxItem { IsSelected: true, DataContext: ConnectionProfile { Name: "Alpha" } }, $"with several left Enter goes to the first ({Focused()})");
        Type("nothing-like-this");
        Press(search, Key.Enter);
        Check(asked.Count == 0 && ReferenceEquals(Focused(), search), "with none left Enter stays in the search box");
        Type("group:\"unfinished");
        Press(search, Key.Enter);
        Check(asked.Count == 0, "a search that can't be read connects to nothing");
        Type("charl");
        window.ShortcutModifiers = () => ModifierKeys.Shift;
        Press(search, Key.Enter);
        window.ShortcutModifiers = () => ModifierKeys.None;
        Check(asked.Count == 0, "only Enter alone connects");
        Press(search, Key.Enter, repeat: true);
        Check(asked.Count == 0, "Enter held down from somewhere else never connects");
        Press(search, Key.Enter);
        Check(asked.SequenceEqual(["Charlie"]) && ((ConnectionProfile)list.SelectedItem).Name == "Charlie" && window.Tabs.Count == 0,
            $"with one left Enter connects to it, and Production asks first ({string.Join(", ", asked)})");
        asked.Clear();
        Type("a");
        Press(search, Key.Enter);
        HomeChecks.Idle(window);
        var row = (ListBoxItem)Focused()!;
        if (!Press(row, Key.Enter, repeat: true)) Press(row, Key.Enter, repeat: true, preview: false);
        Check(asked.Count == 0, "Enter still held down doesn't connect to the row it went to");
        Press(row, Key.Enter, preview: false);
        Check(asked.SequenceEqual(["Alpha"]), "a new Enter there does");
        asked.Clear();

        // Beside a session the rows are in groups, and Melbourne is collapsed.
        var tab = open("Alpha");
        Type("delta");
        Check(list.Items.Count == 1, "one connection is left");
        Press(search, Key.Enter);
        HomeChecks.Idle(window);
        Check(asked.Count == 0 && Focused() is ToggleButton { TemplatedParent: Expander } && list.SelectedItem is null,
            $"in a collapsed group Enter goes to the group and connects to nothing ({string.Join(", ", asked)}; {Focused()})");
        var header = (ToggleButton)Focused()!;
        if (!Press(header, Key.Enter, repeat: true)) Press(header, Key.Enter, repeat: true, preview: false);
        HomeChecks.Idle(window);
        Check(header.IsChecked != true, "Enter still held down doesn't open the group it went to");
        Check(status.Text.Contains("collapsed", StringComparison.Ordinal) && status.Text.Contains("Melbourne", StringComparison.Ordinal), $"and the status bar says why ({status.Text})");
        Type("");
        Press(search, Key.Down);
        HomeChecks.Idle(window);
        Check(Focused() is ListBoxItem { IsSelected: true, DataContext: ConnectionProfile { Name: not "Delta" } }, $"Down goes to the first row that can be seen too ({Focused()})");
        HomeChecks.Descendants<Expander>(list).First(group => AutomationProperties.GetName(group).Contains("Melbourne", StringComparison.Ordinal)).IsExpanded = true;
        Type("delta");
        Press(search, Key.Enter);
        Check(asked.SequenceEqual(["Delta"]), $"once the group is open Enter connects ({string.Join(", ", asked)})");
        asked.Clear();

        // One that is there but below the edge of a low list comes into view first; a new Enter connects.
        Type("delta");
        var delta = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.Items[0]);
        list.MaxHeight = delta.TranslatePoint(new System.Windows.Point(0, 2), list).Y;
        HomeChecks.Idle(window);
        Press(search, Key.Enter);
        HomeChecks.Idle(window);
        Check(asked.Count == 0 && Focused() is ListBoxItem { DataContext: ConnectionProfile { Name: "Delta" } }, $"Enter goes to a row that was out of sight and doesn't connect yet ({string.Join(", ", asked)}; {Focused()})");
        Press((UIElement)Focused()!, Key.Enter, preview: false);
        Check(asked.SequenceEqual(["Delta"]), "a new Enter there does");
        asked.Clear();
        list.ClearValue(FrameworkElement.MaxHeightProperty);

        // A row that has no room in the window can't be seen either.
        Type("delta");
        list.MaxHeight = 0;
        HomeChecks.Idle(window);
        Press(search, Key.Enter);
        Check(asked.Count == 0, "a list without room for the row connects to nothing");
        list.ClearValue(FrameworkElement.MaxHeightProperty);
        Check(ReferenceEquals(tab.Container, Find<TabControl>(window, "WorkspaceTabs").SelectedItem), "the session stayed where it was");
    }, prepare: (profiles, settings) =>
    {
        foreach (var profile in profiles) profile.Environment = ProfileEnvironment.Production;
        settings.CollapsedGroups = ["Melbourne"];
    });

    private static void EnvironmentFilter() => HomeChecks.WithWindow((window, open) =>
    {
        var (search, list) = (Find<TextBox>(window, "SearchBox"), Find<ListBox>(window, "ConnectionsList"));
        var filters = Find<Button>(window, "ConnectionFiltersButton");
        GroupTreeChecks.Drive(window, () => filters.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), dialog =>
        {
            var environment = Find<ComboBox>(dialog, "FilterEnvironmentBox");
            Check(AutomationProperties.GetName(environment) == "Environment filter" && environment.SelectedIndex == 0 &&
                  environment.Items.Cast<string>().SequenceEqual(["Any environment", .. ProfileEnvironment.All, "No environment"]),
                $"the choices are every environment, any and none ({string.Join(", ", environment.Items.Cast<object>())})");
            environment.SelectedItem = "Staging";
            GroupTreeChecks.Click(dialog, "ApplyFiltersButton");
        });
        HomeChecks.Idle(window);
        Check(search.Text == "env:staging" && list.Items.Cast<ConnectionProfile>().Select(profile => profile.Name).SequenceEqual(["Bravo"]), $"the filter narrows the list ({search.Text})");
        search.Text = "";
        GroupTreeChecks.Drive(window, () => filters.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), dialog =>
        {
            Find<ComboBox>(dialog, "FilterEnvironmentBox").SelectedItem = "No environment";
            GroupTreeChecks.Click(dialog, "ApplyFiltersButton");
        });
        HomeChecks.Idle(window);
        Check(search.Text == "env:none" && list.Items.Count == 2, $"No environment finds those without one ({search.Text}, {list.Items.Count})");
        search.Text = "";

        PaletteItem Item(string environment, bool session) => new(session ? PaletteItemKind.Session : PaletteItemKind.Connection, environment, null, "", "", null, () => { }, [environment], false)
        {
            SearchProfile = session ? null : new ConnectionProfile { Name = environment, Host = "a.example.test", Environment = environment },
            SearchSession = session ? new SessionIdentity(Guid.NewGuid(), null, environment, "a.example.test", 3389, "", "") { Environment = environment } : null
        };
        PaletteItem[] items = [Item("Production", true), Item("Production", false), Item("Test", true), Item("Test", false)];
        Check(CommandPaletteSearch.Filter("env:prod", items).Select(item => (item.Kind, item.Title)).Order().SequenceEqual(
            [(PaletteItemKind.Session, "Production"), (PaletteItemKind.Connection, "Production")]), "Go to… filters open sessions by their own environment, and connections by theirs");
        var palette = new CommandPalette([], 0);
        Find<TextBox>(palette, "QueryBox").Text = "env:uat";
        Check(Find<TextBlock>(palette, "NoResultsText").Text.Contains("production", StringComparison.Ordinal), "with nothing found, Go to… says what env: takes too");
    }, prepare: (profiles, _) => (profiles[0].Environment, profiles[1].Environment) = ("Production", "Staging"));

    private static void LastBackup() => HomeChecks.WithWindow((window, _) =>
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-backup-date-");
        try
        {
            var menu = (ContextMenu)window.FindName("MoreMenu");
            var item = (MenuItem)window.FindName("WorkspaceBackupMenuItem");
            string Shown() => UiAssist.GetDetail(item) ?? "";
            var settings = (AppSettings)typeof(MainWindow).GetField("_settings", NonPublicInstance)!.GetValue(window)!;
            void OpenMenu() => typeof(MainWindow).GetMethod("UpdateCommandMenu", NonPublicInstance)!.Invoke(window, [menu]);
            OpenMenu();
            Check(Shown() == "No backup recorded on this PC" && AutomationProperties.GetName(item) == "Back up workspace" && AutomationProperties.GetHelpText(item) == Shown(),
                $"without a backup the menu says so ({Shown()})");

            string Status(WorkspaceBackupDialog dialog) => Find<TextBlock>(dialog, "BackupStatus").Text;
            WorkspaceBackupDialog Run(string? file, bool fails = false)
            {
                window.ShowWorkspaceBackup(capture => new WorkspaceBackupDialog(capture, _ => file,
                    fails ? (_, _, _, _, _, _, _) => throw new WorkspaceBackupException(BackupProblem.Write, "There is no room.") : null));
                var dialog = window.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
                var choose = Find<Button>(dialog, "ChooseLocation");
                Until(window, () => choose.IsVisible);
                return dialog;
            }
            void Choose(WorkspaceBackupDialog dialog, Func<bool> done)
            {
                // Through UI Automation, so that the click runs from the dispatcher as a real one does and goes on there.
                ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(dialog, "ChooseLocation"))).Invoke();
                Until(window, done);
                dialog.Close();
                HomeChecks.Idle(window);
            }

            var failing = Run(Path.Combine(folder.FullName, "no.rdcmbackup"), fails: true);
            Check(Status(failing).EndsWith("No backup recorded on this PC.", StringComparison.Ordinal), $"the window says so too ({Status(failing)})");
            Choose(failing, () => Status(failing) == "There is no room.");
            var cancelled = Run(null);
            cancelled.Close();
            HomeChecks.Idle(window);
            Check(settings.LastBackupAt is null, "a backup that failed or was cancelled doesn't count");

            var before = DateTimeOffset.Now;
            var good = Run(Path.Combine(folder.FullName, "good.rdcmbackup"));
            Choose(good, () => Find<TextBlock>(good, "BackupHeading").Text == "Backup created");
            Check(settings.LastBackupAt is { } at && at >= before && at <= DateTimeOffset.Now, $"a finished backup is recorded ({settings.LastBackupAt})");
            var store = (AppSettingsStore)typeof(MainWindow).GetField("_settingsStore", NonPublicInstance)!.GetValue(window)!;
            Check(new AppSettingsStore(store.FilePath).Load().LastBackupAt == settings.LastBackupAt, "and saved at once");
            OpenMenu();
            Check(Shown().StartsWith("Last backup: ", StringComparison.Ordinal) && AutomationProperties.GetHelpText(item) == Shown(), $"the menu says when ({Shown()})");
            var again = Run(null);
            Check(Status(again).Contains("Last backup: ", StringComparison.Ordinal), $"and so does the window ({Status(again)})");
            again.Close();
            HomeChecks.Idle(window);
        }
        finally { folder.Delete(recursive: true); }
    });

    private static void ClearSelection() => HomeChecks.WithWindow((window, open) =>
    {
        var list = Find<ListBox>(window, "ConnectionsList");
        var clear = Find<Button>(window, "ClearSelectionButton");
        var (count, filters) = (Find<TextBlock>(window, "SelectionCountText"), Find<Button>(window, "ConnectionFiltersButton"));
        foreach (var beside in new[] { false, true })
        {
            if (beside) open("Alpha");
            var where = beside ? "beside a session" : "on Home";
            list.SelectedIndex = 0;
            HomeChecks.Idle(window);
            Check(!clear.IsVisible, $"one chosen connection needs no Clear selection {where}");
            list.SelectedItems.Add(list.Items[1]);
            list.SelectedItems.Add(list.Items[2]);
            HomeChecks.Idle(window);
            Check(clear.IsVisible && count.IsVisible && count.Text == "3 selected" && AutomationProperties.GetName(clear) == "Clear selection" && clear.ToolTip is string,
                $"with three chosen it stands beside their number {where}");
            clear.Focus();
            clear.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            HomeChecks.Idle(window);
            Check(list.SelectedItems.Count == 0 && !clear.IsVisible && !count.IsVisible && filters.IsVisible, $"it clears them and the list's tools are back {where}");
            Check(ReferenceEquals(FocusManager.GetFocusedElement(window), Find<TextBox>(window, "SearchBox")), $"the keyboard goes to the search box {where} ({FocusManager.GetFocusedElement(window)})");
        }
    });

    private static void TabKeys() => HomeChecks.WithWindow((window, open) =>
    {
        var tabs = Find<TabControl>(window, "WorkspaceTabs");
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
        Check(commands.FindByShortcut(Key.D9, ModifierKeys.Control, inTextInput: false) is null, "without a session Ctrl+9 has nowhere to go");
        var opened = Enumerable.Range(0, 11).Select(_ => open("Bravo")).ToArray();
        window.ShortcutModifiers = () => ModifierKeys.Control;
        foreach (var key in new[] { Key.D9, Key.NumPad9 })
        {
            tabs.SelectedItem = opened[0].Container;
            Press(opened[0].Container, key);
            HomeChecks.Idle(window);
            Check(ReferenceEquals(tabs.SelectedItem, opened[^1].Container), $"{key} goes to the last of {opened.Length} tabs");
        }
        Press(opened[^1].Container, Key.D8);
        Check(ReferenceEquals(tabs.SelectedItem, opened[7].Container), "Ctrl+8 is still the eighth");

        var close = commands.Commands.Single(command => command.Shortcut is { Key: Key.F4, Modifiers: ModifierKeys.Control });
        Check(close.CanExecute() && !close.ShowInPalette && close.DisplayShortcut == "Ctrl+W or Ctrl+F4", $"the shortcut list has both keys for closing a tab ({close.DisplayShortcut})");
        Check(commands.Commands.Count(command => command.ShowInReference && command.DisplayShortcut?.Contains("Ctrl+W", StringComparison.Ordinal) == true) == 1 &&
              commands.Commands.Single(command => command.ShowInReference && command.DisplayShortcut == "Ctrl+1…9").ReferenceTitle!.EndsWith("or the last", StringComparison.Ordinal),
            "in one line, and says what Ctrl+9 does");
        var before = window.Tabs.Count;
        Press(opened[7].Container, Key.F4);
        HomeChecks.Idle(window);
        Check(window.Tabs.Count == before - 1 && !window.Tabs.Contains(opened[7]), "Ctrl+F4 closes the current tab");

        // The session area holds the remote desktop's window: a key WPF reports from there is the remote computer's.
        var current = window.Tabs.First(tab => ReferenceEquals(tab.Container, tabs.SelectedItem));
        var host = new System.Windows.Forms.Integration.WindowsFormsHost { Child = new System.Windows.Forms.Panel() };
        current.Container.Content = host;
        HomeChecks.Idle(window);
        (before, var selected) = (window.Tabs.Count, tabs.SelectedItem);
        foreach (var key in new[] { Key.F4, Key.D9 }) Press(host, key, source: window);
        HomeChecks.Idle(window);
        Check(window.Tabs.Count == before && ReferenceEquals(tabs.SelectedItem, selected), "neither key acts on a remote desktop's own keys");
    });

    /// <summary>Raises one key event, and says whether something handled it.</summary>
    private static bool Press(UIElement element, Key key, bool repeat = false, bool preview = true, Visual? source = null)
    {
        var press = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(source ?? element)!, 0, key)
            { RoutedEvent = preview ? UIElement.PreviewKeyDownEvent : UIElement.KeyDownEvent };
        if (repeat) typeof(KeyEventArgs).GetMethod("SetRepeat", NonPublicInstance)!.Invoke(press, [true]);
        element.RaiseEvent(press);
        return press.Handled;
    }

    private static void Until(Window window, Func<bool> reached)
    {
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); !reached();)
        {
            Check(waited.Elapsed < TimeSpan.FromSeconds(20), "the window got no further");
            HomeChecks.Idle(window);
            Thread.Sleep(10);
        }
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"Fewer steps check failed: {name} is missing.");

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"Fewer steps check failed: {scenario}.");
    }
}
