using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

internal static class SessionPaletteChecks
{
    private const string PrivateEndpoint = "palette-private-endpoint.example.invalid";
    private const string PrivateUser = "palette-private-user";
    private const BindingFlags InstanceMethods = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Desktop()
    {
        var monitors = MonitorLayout.GetMonitors().Where(monitor => monitor.Dpi.Value is 96 or 168)
            .DistinctBy(monitor => monitor.Dpi.Value).ToArray();
        if (monitors.Length == 0) monitors = MonitorLayout.GetMonitors().Take(1).ToArray();
        foreach (var monitor in monitors)
        {
            using var fixture = new Fixture(WindowPlacementSettings.CenteredOn(monitor, 1000, 680));
            using var contrast = monitor.Dpi.Value == 168 ? ApplyHighContrast() : null;
            var owner = fixture.Owner;
            var worker = fixture.Add("Worker production", RdpSessionState.Connected);
            var database = fixture.Add("Database production", RdpSessionState.AutoReconnecting);
            var manual = fixture.Add("DR application", RdpSessionState.Reconnecting);
            var failed = fixture.Add("API test", RdpSessionState.Failed, RdpFailureCategory.SignInFailed);
            fixture.Add("Web production", RdpSessionState.Connected);
            fixture.Add("Reporting test", RdpSessionState.Connected);
            fixture.Add("Development service", RdpSessionState.Connected);
            fixture.Add(PrivateEndpoint, RdpSessionState.Connected, temporaryNumber: 1);
            var tabs = Find<TabControl>(owner, "WorkspaceTabs");
            tabs.SelectedItem = worker.Container;
            Idle(owner);
            var beforeFiles = fixture.FileHashes();
            var bounds = HostBounds(worker);
            var palette = Open(owner);
            var query = Find<TextBox>(palette, "QueryBox");
            var results = Find<ListBox>(palette, "ResultsList");

            var normal = results.Items.OfType<PaletteItem>().Single(item => item.Title == "Private Quick Connect 1");
            Check(normal.Subtitle == "Tab 8" && normal.SearchSession is null && normal.SearchProfile is null &&
                normal.SearchFields.All(field => !ContainsPrivate(field)) && !ContainsPrivate(normal.AutomationName), "normal palette private fields");
            var candidates = (IReadOnlyList<PaletteItem>)Invoke(owner, "BuildPaletteItems")!;
            Check(CommandPaletteSearch.Filter(PrivateEndpoint, candidates).Count == 0 &&
                CommandPaletteSearch.Filter("host:" + PrivateEndpoint, candidates).Count == 0 &&
                CommandPaletteSearch.Filter(PrivateUser, candidates).Count == 0, "normal palette private search");

            Click(Find<Button>(palette, "SessionsModeButton"));
            Idle(palette);
            Check((int)Math.Round(VisualTreeHelper.GetDpi(palette).PixelsPerInchX) == monitor.Dpi.Value, "palette monitor DPI");
            var summary = Find<TextBlock>(palette, "SessionCountsText");
            var matches = Find<TextBlock>(palette, "SessionMatchesText");
            var filters = Find<ComboBox>(palette, "StateFilter");
            Check(summary.Text == "8 open · 5 connected · 2 reconnecting · 1 failed" &&
                new TextBlockAutomationPeer(matches).GetName().Contains("2 reconnecting", StringComparison.Ordinal), "opening summary and accessible counts");
            Filter(filters, "Reconnecting");
            Idle(palette);
            Check(Titles(results).SequenceEqual(["Database production", "DR application"]), "T2 shows both in tab order");
            Check(matches.Text == "Reconnecting · 2 sessions" &&
                new TextBlockAutomationPeer(matches).GetName() == "Reconnecting, 2 sessions", "T2 plurality announcement");
            var listPeer = new ListBoxAutomationPeer(results);
            var selection = (ISelectionProvider)listPeer.GetPattern(PatternInterface.Selection);
            Check(listPeer.GetAutomationControlType() == AutomationControlType.List && !selection.CanSelectMultiple &&
                new ListBoxItemAutomationPeer(results.Items[0], listPeer).GetAutomationControlType() == AutomationControlType.ListItem &&
                AutomationProperties.GetLiveSetting(matches) == AutomationLiveSetting.Polite, "standard single-selection roles and live region");
            Check(new ComboBoxAutomationPeer(filters).GetName() == "Filter by session state" &&
                new TextBoxAutomationPeer(query).GetName() == "Search open sessions", "named controls");
            SendKey(query, Key.Down);
            Idle(palette);
            var selected = results.SelectedItem;
            var databaseRow = Item(results, 0);
            Check(RowName(databaseRow).Contains("Auto-reconnecting", StringComparison.Ordinal) &&
                RowName(Item(results, 1)).Contains("Reconnecting", StringComparison.Ordinal) &&
                databaseRow.IsKeyboardFocused, "keyboard focus and precise separate announcements");
            Update(fixture.Owner, worker, RdpSessionState.AutoReconnecting);
            Idle(palette);
            Check(Titles(results).SequenceEqual(["Worker production", "Database production", "DR application"]) &&
                summary.Text == "8 open · 4 connected · 3 reconnecting · 1 failed" &&
                new TextBlockAutomationPeer(matches).GetName() == "Reconnecting, 3 sessions", "T6 state update and stable tab order");
            Check(ReferenceEquals(selected, results.SelectedItem) && databaseRow.IsKeyboardFocused &&
                query.Text.Length == 0 && ReferenceEquals(worker.Container, tabs.SelectedItem), "state update preserves selection and focus");

            Update(fixture.Owner, database, RdpSessionState.Reconnecting);
            Idle(palette);
            Check(databaseRow.IsKeyboardFocused &&
                new TextBlockAutomationPeer(matches).GetName().StartsWith("Database production, Reconnecting.", StringComparison.Ordinal),
                "focused live state change announced");
            Invoke(owner, "ApplySnapshot", worker, worker.Snapshot! with { Sequence = 1, State = RdpSessionState.Failed });
            Idle(palette);
            Check(summary.Text == "8 open · 4 connected · 3 reconnecting · 1 failed", "old snapshot discarded");

            Filter(filters, "Failed");
            Idle(palette);
            Check(Titles(results).SequenceEqual(["API test"]) && RowName(Item(results, 0)).Contains("Failed, Sign-in", StringComparison.Ordinal),
                "failure filter and sanitized classification");
            Check(results.SelectedIndex == -1 && query.IsKeyboardFocused, "filtered selection cleared to search");
            SendKey(query, Key.Enter);
            Check(palette.IsVisible && ReferenceEquals(worker.Container, tabs.SelectedItem), "Enter without deliberate selection");

            Filter(filters, "All");
            query.Text = "Private Quick Connect 1";
            Idle(palette);
            var temporary = Item(results, 0);
            Check(RowName(temporary).Contains("temporary session", StringComparison.Ordinal) &&
                !ContainsPrivate(RowName(temporary)) && temporary.ToolTip is null &&
                !ContainsPrivate(results.Items[0].ToString()!), "session row privacy in UIA, tooltip and diagnostics");
            foreach (var value in new[] { PrivateEndpoint, PrivateUser })
            {
                query.Text = value;
                Check(results.Items.Count == 0, "session search private canary");
            }

            query.Clear();
            manual.PendingClose = true;
            Invoke(owner, "UpdateSessionIndicators");
            Idle(palette);
            Check(summary.Text == "8 open · 4 connected · 2 reconnecting · 1 failed" &&
                RowName(Item(results, 2)).Contains("Closing", StringComparison.Ordinal), "closing included in Open only");
            Check(fixture.FileHashes().SequenceEqual(beforeFiles) && HostBounds(worker) == bounds &&
                ReferenceEquals(worker.Container, tabs.SelectedItem), "passive use leaves stores, host and selection unchanged");
            Filter(filters, "Failed");
            SendKey(query, Key.Down);
            SendKey(Item(results, 0), Key.Enter);
            Idle(owner);
            Check(!palette.IsVisible && ReferenceEquals(failed.Container, tabs.SelectedItem) &&
                failed.Container.IsKeyboardFocused, "Enter activates and focuses the exact tab");
            Console.WriteLine($"SESSIONS UI dpi={monitor.Dpi.Value} app-high-contrast={contrast is not null} plurality T2/T6 verified");
        }
        Check(monitors.Length > 0, "available requested DPI monitor");
    }

    public static void ActivationAndRecycling()
    {
        using var fixture = new Fixture(null);
        var owner = fixture.Owner;
        var selected = fixture.Add("Duplicate", RdpSessionState.Connected);
        var identityTarget = fixture.Add("Duplicate", RdpSessionState.Failed);
        var tabs = Find<TabControl>(owner, "WorkspaceTabs");
        tabs.SelectedItem = selected.Container;
        var stableId = identityTarget.Identity.SessionId;
        var model = new RdpSessionModel(identityTarget.Identity);
        model.ReplaceIdentityWhenInactive(identityTarget.Identity with { SessionId = Guid.NewGuid(), Name = "Updated captured name" });
        Check(model.Identity.SessionId == stableId, "refreshing captured identity preserves the logical ID");
        var palette = Open(owner);
        var results = Find<ListBox>(palette, "ResultsList");
        Click(Find<Button>(palette, "SessionsModeButton"));
        Idle(palette);
        Check(RowName(Item(results, 0)).EndsWith("tab 1", StringComparison.Ordinal) &&
            RowName(Item(results, 1)).EndsWith("tab 2", StringComparison.Ordinal), "duplicates distinguishable by tab");
        var regular = (IReadOnlyList<PaletteItem>)Invoke(owner, "BuildPaletteItems")!;
        var oldAction = regular.Where(row => row.Title == "Duplicate").Last();

        var profile = new ConnectionProfile { Id = identityTarget.Identity.ProfileId!.Value, Name = "Original saved name", Host = "palette-saved.example.invalid" };
        owner.Profiles.Add(profile);
        profile.Name = "Edited saved name";
        owner.Profiles.Remove(profile);
        Check(Titles(results).Last() == "Duplicate", "profile edits and deletion preserve captured active name");
        Invoke(owner, "ApplySnapshot", identityTarget, identityTarget.Snapshot! with { Sequence = 2, Identity = model.Identity });
        Idle(palette);
        Check(Titles(results).Last() == "Updated captured name", "accepted reconnect identity updates the same row");
        var query = Find<TextBox>(palette, "QueryBox");
        SendKey(query, Key.Down);
        SendKey(Item(results, 0), Key.Down);
        Idle(palette);
        Check(results.SelectedIndex == 1, "keyboard selects second matching tab");
        SendKey(Item(results, 1), Key.Enter);

        // Simulate removal after choosing a result but before the deferred action runs.
        fixture.Remove(identityTarget);
        Idle(owner);
        oldAction.Execute();
        Check(ReferenceEquals(selected.Container, tabs.SelectedItem), "stale captured ID cannot jump to a neighbour");
        var other = fixture.Add("Duplicate", RdpSessionState.Connected);
        oldAction.Execute();
        Check(ReferenceEquals(selected.Container, tabs.SelectedItem), "reusing a name does not retarget the old command");
        palette = Open(owner);
        results = Find<ListBox>(palette, "ResultsList");
        Click(Find<Button>(palette, "SessionsModeButton"));
        Idle(palette);
        query = Find<TextBox>(palette, "QueryBox");
        SendKey(query, Key.Down);
        SendKey(Item(results, 0), Key.Down);
        Idle(palette);
        results.SelectedIndex = 0;
        Check(Item(results, 1).IsKeyboardFocused, "programmatic selection can differ from keyboard focus");
        SendKey(Item(results, 1), Key.Enter);
        Idle(owner);
        Check(ReferenceEquals(other.Container, tabs.SelectedItem), "duplicate name activation uses the chosen ID");

        for (var i = 3; i <= 500; i++)
        {
            fixture.Add($"Session {i:D3}", RdpSessionState.Connected);
        }
        palette = Open(owner);
        results = Find<ListBox>(palette, "ResultsList");
        Click(Find<Button>(palette, "SessionsModeButton"));
        Idle(palette);
        Check(results.Items.Count == 500, "Sessions is not truncated at the normal suggestion cap");
        results.SelectedIndex = 499;
        results.ScrollIntoView(results.SelectedItem);
        Idle(palette);
        var visible = Enumerable.Range(0, 500).Count(i => results.ItemContainerGenerator.ContainerFromIndex(i) is not null);
        Check(visible > 0 && visible < 100 && results.SelectedIndex == 499 &&
            RowName(Item(results, 499)).StartsWith("Session 500, Connected", StringComparison.Ordinal), "500 rows recycle with stable focus and UIA name");
        Find<TextBox>(palette, "QueryBox").Text = "Session 003";
        Idle(palette);
        Check(results.Items.Count == 1 && results.SelectedIndex == -1 &&
            RowName(Item(results, 0)).StartsWith("Session 003, Connected", StringComparison.Ordinal), "recycled selection and name are cleared by filtering");
        palette.Close();
    }

    private static void Update(MainWindow owner, WorkspaceTab tab, RdpSessionState state) =>
        Invoke(owner, "ApplySnapshot", tab, tab.Snapshot! with { Sequence = tab.Snapshot.Sequence + 1, State = state });

    private static CommandPalette Open(MainWindow owner)
    {
        Click(Find<Button>(owner, "CommandPaletteButton"));
        var palette = owner.OwnedWindows.OfType<CommandPalette>().Single();
        Idle(palette);
        return palette;
    }

    private static void Filter(ComboBox filters, string state) =>
        filters.SelectedItem = filters.Items.Cast<object>().Single(item => item.ToString() == state);

    private static string[] Titles(ListBox results) => results.Items.Cast<object>().Select(row =>
        (string)row.GetType().GetProperty("Title")!.GetValue(row)!).ToArray();

    private static ListBoxItem Item(ListBox list, int index) =>
        (ListBoxItem?)list.ItemContainerGenerator.ContainerFromIndex(index) ?? throw new InvalidOperationException($"Row {index} was not realized.");

    private static string RowName(ListBoxItem item) => UIElementAutomationPeer.CreatePeerForElement(item)?.GetName() ?? "";

    private static bool ContainsPrivate(string value) =>
        value.Contains(PrivateEndpoint, StringComparison.OrdinalIgnoreCase) || value.Contains(PrivateUser, StringComparison.OrdinalIgnoreCase);

    private static (Point, Size) HostBounds(WorkspaceTab tab)
    {
        var host = (FrameworkElement)tab.Container.Content;
        return (host.PointToScreen(new Point()), host.RenderSize);
    }

    private static void SendKey(FrameworkElement element, Key key)
    {
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(input);
        if (!input.Handled)
        {
            input.RoutedEvent = Keyboard.KeyDownEvent;
            element.RaiseEvent(input);
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"Missing {name}.");
    private static object? Invoke(object target, string method, params object?[] arguments) =>
        target.GetType().GetMethod(method, InstanceMethods)!.Invoke(target, arguments);
    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException(scenario);
    }

    private static IDisposable ApplyHighContrast()
    {
        var palette = (IReadOnlyDictionary<string, Color>)typeof(ThemeManager).GetMethod("HighContrastPalette",
            BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!;
        foreach (var (key, color) in palette) Application.Current.Resources[key] = new SolidColorBrush(color);
        return new RestoreTheme();
    }

    private sealed class RestoreTheme : IDisposable
    {
        public void Dispose() => ThemeManager.Apply("System");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("rdcm-palette-");
        private readonly TabControl _tabs;
        public MainWindow Owner { get; }

        public Fixture(WindowPlacementSettings? placement)
        {
            var store = new ProfileStore(Path.Combine(_directory.FullName, "connections.json"));
            var preferences = new AppSettingsStore(Path.Combine(_directory.FullName, "settings.json"));
            preferences.Save(new() { MainWindow = placement, Appearance = "Light" });
            Owner = new MainWindow(store, preferences) { ShowInTaskbar = false };
            _tabs = Find<TabControl>(Owner, "WorkspaceTabs");
            Owner.Show();
        }

        public WorkspaceTab Add(string name, RdpSessionState state, RdpFailureCategory? failure = null, int temporaryNumber = 0)
        {
            var identity = new SessionIdentity(Guid.NewGuid(), temporaryNumber == 0 ? Guid.NewGuid() : null,
                name, temporaryNumber == 0 ? "palette-saved.example.invalid" : PrivateEndpoint,
                3389, temporaryNumber == 0 ? "" : PrivateUser, "");
            var tab = new WorkspaceTab(identity, null!)
            {
                Container = new TabItem { Header = name, Content = new Border() },
                Snapshot = new(1, state, RdpEndReason.None, "Synthetic palette state", null, identity,
                    failure.HasValue ? new(failure.Value) : null)
            };
            typeof(WorkspaceTab).GetProperty("PrivateSessionNumber", InstanceMethods)!.SetValue(tab, temporaryNumber);
            tab.Container.Tag = tab;
            Owner.Tabs.Add(tab);
            _tabs.Items.Add(tab.Container);
            Invoke(Owner, "UpdateWorkspace");
            return tab;
        }

        public void Remove(WorkspaceTab tab)
        {
            Owner.Tabs.Remove(tab);
            _tabs.Items.Remove(tab.Container);
            Invoke(Owner, "UpdateWorkspace");
        }

        public string[] FileHashes() => Directory.GetFiles(_directory.FullName).Order(StringComparer.Ordinal).Select(file =>
            Path.GetFileName(file) + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))).ToArray();

        public void Dispose()
        {
            foreach (var palette in Owner.OwnedWindows.OfType<CommandPalette>().ToArray()) palette.Close();
            Owner.Tabs.Clear();
            _tabs.Items.Clear();
            Owner.Close();
            _directory.Delete(recursive: true);
        }
    }
}
