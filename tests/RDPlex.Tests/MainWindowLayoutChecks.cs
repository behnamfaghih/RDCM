using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

/// <summary>
/// S11 (C2, C7, B19): the command bar and its menus, sidebar section counts, the status action and the tab overflow
/// list. Synthetic profiles and tabs only; no Remote Desktop control or host is involved.
/// </summary>
internal static class MainWindowLayoutChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const double Tolerance = 0.01;
    private const string PrivateEndpoint = "overflow-private-endpoint.example.invalid";

    // C2: names from before the regrouping are kept, so assistive technology finds the same commands.
    private static readonly (string Element, string Name)[] KeptNames =
    [
        ("NewButton", "Create new connection"),
        ("CommandPaletteButton", "Go to…"),
        ("ListRemoveMenuItem", "Remove selected connection"),
        ("ImportMenuItem", "Import connections"),
        ("ExportMenuItem", "Export connections"),
        ("RestoreProfilesMenuItem", "Restore connections"),
        ("WorkspaceBackupMenuItem", "Back up workspace")
    ];

    // The More menu: everything that adds, looks after or moves connections. What acts on one connection is on its row.
    private static readonly (string Header, string Command)[] MoreItems =
    [
        ("Add several connections…", "connection.addseveral"),
        ("Quick Connect…", "connection.quick"),
        ("Manage connection templates…", "connection.templates"),
        ("Manage tags…", "view.tags"),
        ("Check workspace…", "view.workspaceCheck"),
        ("Import connections…", "connection.import"),
        ("Export connections…", "connection.export"),
        ("Restore connections…", "connection.restore"),
        ("Back up workspace…", "workspace.backup")
    ];

    public static void CommandBar()
    {
        foreach (var monitor in MonitorLayout.GetMonitors().DistinctBy(monitor => monitor.Dpi))
        {
            using var fixture = new Fixture(WindowPlacementSettings.CenteredOn(monitor, 900, 590), "Light");
            var owner = fixture.Owner;
            var context = $"on a {monitor.Dpi.Value} DPI monitor";
            Check((int)Math.Round(VisualTreeHelper.GetDpi(owner).PixelsPerInchX) == monitor.Dpi.Value, $"window DPI {context}");
            var create = Find<Button>(owner, "NewButton");
            var header = (Panel)VisualTreeHelper.GetParent(create);
            var shown = header.Children.OfType<Button>().Where(button => button.IsVisible).ToArray();
            Check(shown.Select(button => button.Name).SequenceEqual(["MoreButton", "NewButton"]) &&
                  Find<Button>(owner, "CommandPaletteButton").IsVisible && Find<Button>(owner, "SettingsButton").IsVisible,
                $"at 900 DIP Home's header has More and New connection, with Go to… and Settings in their own places {context}: {string.Join(", ", shown.Select(b => b.Name))}");
            var accent = owner.FindResource("AccentButton");
            Check(ReferenceEquals(create.Style, accent) && Descendants<Button>(owner).Count(button => button.IsVisible && ReferenceEquals(button.Style, accent)) == 1,
                $"New connection is Home's only filled button {context}");

            foreach (var (element, name) in KeptNames)
            {
                var target = (FrameworkElement)owner.FindName(element);
                Check(AutomationProperties.GetName(target) == name, $"{element} keeps its accessible name '{name}'");
            }
            var morePeer = new ButtonAutomationPeer(Find<Button>(owner, "MoreButton"));
            Check(morePeer.GetName().Length > 0 && morePeer.GetHelpText().Contains("menu", StringComparison.OrdinalIgnoreCase), "More is named and says it opens a menu");
            // S13 (C5): Settings opens the Settings dialog (checked in DialogTemplateChecks.Settings), not a menu.
            var settingsButton = Find<Button>(owner, "SettingsButton");
            Check(new ButtonAutomationPeer(settingsButton).GetName() == "Settings" && settingsButton.ContextMenu is null &&
                  AutomationProperties.GetAcceleratorKey(settingsButton) == "Ctrl+,",
                "SettingsButton keeps its name, shows Ctrl+, and opens the Settings dialog rather than a menu");

            var registry = Registry(owner);
            var items = Find<Button>(owner, "MoreButton").ContextMenu!.Items.OfType<MenuItem>().ToArray();
            Check(items.Select(item => ((string)item.Header, (string)item.Tag)).SequenceEqual(MoreItems),
                $"More holds what it should, in order: {string.Join(", ", items.Select(item => item.Header))}");
            var palette = ((IReadOnlyList<PaletteItem>)Invoke(owner, "BuildPaletteItems")!)
                .Where(item => item.Kind == PaletteItemKind.Command).Select(item => item.Title).ToHashSet();
            foreach (var item in items)
            {
                var command = registry.Get((string)item.Tag);
                Check(command.ShowInPalette && palette.Contains(command.Title) && AutomationProperties.GetName(item).Length > 0,
                    $"More's '{item.Header}' runs a registry command that keeps its Go to… entry and is named");
            }
            Check(registry.FindByShortcut(Key.F1, ModifierKeys.None, false)?.Id == "help.shortcuts" &&
                  registry.FindByShortcut(Key.P, ModifierKeys.Control | ModifierKeys.Shift, false)?.Id == "view.palette",
                "F1 and Ctrl+Shift+P keep their routes");

            // Menus open below their button, take availability from the registry, and show its shortcuts.
            var more = Find<Button>(owner, "MoreButton");
            var moreMenu = more.ContextMenu!;
            Click(more);
            Check(moreMenu.IsOpen && ReferenceEquals(moreMenu.PlacementTarget, more) && moreMenu.Placement == PlacementMode.Bottom,
                "More opens its menu below the button");
            moreMenu.IsOpen = false;
            Idle(owner);

            // One connection's commands: on its row while the row is selected, and in the menu that its … button and a right-click open.
            var list = Find<ListBox>(owner, "ConnectionsList");
            var profile = owner.Profiles.Single();
            Check(!registry.Get("connection.remove").CanExecute(), "Remove needs a selection");
            list.SelectedItem = profile;
            Idle(owner);
            Check(ReferenceEquals(list.SelectedItem, profile), $"the synthetic profile is selected {context}");
            Check(registry.Get("connection.remove").CanExecute() && registry.Get("connection.favorite").CanExecute(),
                $"a selection makes the registry's Remove and favourite commands available {context}");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(profile);
            var rowButtons = Descendants<Button>(row).Where(button => button.IsVisible).ToArray();
            Check(rowButtons.Select(button => button.Name).SequenceEqual(["HomeFavoriteButton", "RowConnectButton", "RowMoreButton"]),
                $"the selected row shows favourite, Connect and more {context}: {string.Join(", ", rowButtons.Select(button => button.Name))}");
            Check(rowButtons.All(button => new ButtonAutomationPeer(button).GetName().Contains(profile.Name, StringComparison.Ordinal)),
                $"the row's buttons name their connection {context}: {string.Join(", ", rowButtons.Select(button => new ButtonAutomationPeer(button).GetName()))}");
            var rowMenu = list.ContextMenu!;
            Click(rowButtons[2]);
            Idle(owner);
            var (remove, favourite) = (Find<MenuItem>(owner, "ListRemoveMenuItem"), Find<MenuItem>(owner, "FavoriteMenuItem"));
            var under = new Rect(rowButtons[2].TranslatePoint(default, list), rowButtons[2].RenderSize);
            Check(rowMenu.IsOpen && ReferenceEquals(rowMenu.PlacementTarget, list) && rowMenu.PlacementRectangle == under &&
                  rowMenu.Placement == System.Windows.Controls.Primitives.PlacementMode.Bottom && remove.IsEnabled && remove.InputGestureText == "Del",
                $"the row's … opens the connection's menu below it, with Remove and its shortcut {context}");
            Check(favourite.IsEnabled && favourite.Header as string == "Add to favourites", $"the menu names the favourite action {context}: '{favourite.Header}'");
            rowMenu.IsOpen = false;
            Idle(owner);
            Check(rowMenu.Placement == System.Windows.Controls.Primitives.PlacementMode.MousePoint && rowMenu.PlacementRectangle.IsEmpty,
                $"a right-click afterwards opens the menu at the pointer again {context}");
            // S13 (C5): the former Settings menu's System, Light, Dark, compact list and Keyboard shortcuts keep their
            // registry commands and Go to… entries. Go to… hides only the appearance already in use, as before.
            foreach (var id in new[] { "view.appearance.system", "view.appearance.light", "view.appearance.dark" })
            {
                var appearance = registry.Get(id);
                Check(appearance.ShowInPalette && palette.Contains(appearance.Title) == appearance.CanExecute(),
                    $"Go to… lists {appearance.Title} unless it's the current appearance {context}");
            }
            Check(new[] { "view.appearance.system", "view.appearance.light", "view.appearance.dark" }
                    .Count(id => palette.Contains(registry.Get(id).Title)) == 2, $"Go to… offers the two other appearances {context}");
            foreach (var id in new[] { "help.shortcuts", "view.compact", "view.settings" })
            {
                var command = registry.Get(id);
                Check(command.ShowInPalette && palette.Contains(command.Title), $"Go to… still lists {command.Title} {context}");
            }
            Check(registry.Get("help.shortcuts").DisplayShortcut == "F1" && registry.Get("view.settings").DisplayShortcut == "Ctrl+,",
                $"Keyboard shortcuts keeps F1 and Settings… shows Ctrl+, {context}");
        }
    }

    public static void SectionCounts()
    {
        var profiles = new[] { Profile("Alpha"), Profile("Bravo"), Profile("Charlie") };
        using var fixture = new Fixture(null, "Light", profiles, settings =>
        {
            settings.SidebarWidth = 240;
            settings.FavoriteProfileIds = [profiles[0].Id];
            settings.RecentConnections =
            [
                new RecentConnection { ProfileId = profiles[0].Id, LastConnected = DateTimeOffset.UnixEpoch },
                new RecentConnection { ProfileId = profiles[1].Id, LastConnected = DateTimeOffset.UnixEpoch }
            ];
        });
        var owner = fixture.Owner;
        Idle(owner);
        RequireCounts(owner, 3, 1, 2, "initial");
        var all = Find<RadioButton>(owner, "ShowAllButton");
        Check(AutomationProperties.GetName(all) == "All connections" &&
              AutomationProperties.GetHelpText(all) == "3 connections" &&
              AutomationProperties.GetHelpText(Find<RadioButton>(owner, "ShowFavoritesButton")) == "1 connection",
            "sections keep their names and announce their counts");

        Invoke(owner, "ToggleFavorite", owner.Profiles.Single(profile => profile.Name == "Bravo"));
        RequireCounts(owner, 3, 2, 2, "after adding a favourite");
        Find<TextBox>(owner, "SearchBox").Text = "Alpha";
        Idle(owner);
        RequireCounts(owner, 3, 2, 2, "a search narrows the list, not the section sizes");

        // Beside a session, at the narrowest pane, the three sections share the row and none runs out of it or is cut.
        fixture.AddTab("Alpha", RdpSessionState.Connected, null);
        Find<TabControl>(owner, "WorkspaceTabs").SelectedIndex = 1;
        Idle(owner);
        var sections = Find<Panel>(owner, "ConnectionSections");
        var previousRight = 0.0;
        // A third of the row isn't a whole number of pixels at every scale, so WPF may round two edges one pixel past each other.
        var pixel = 1 / VisualTreeHelper.GetDpi(owner).DpiScaleX + Tolerance;
        foreach (var section in new[] { "ShowAllButton", "ShowFavoritesButton", "ShowRecentButton" })
        {
            var bounds = Bounds(Find<RadioButton>(owner, section), sections);
            Check(bounds.Width > 0 && bounds.Left >= previousRight - pixel && bounds.Right <= sections.ActualWidth + Tolerance,
                $"{section} fits its row in a 240 DIP pane");
            previousRight = bounds.Right;
        }
    }

    public static void TabOverflow()
    {
        foreach (var monitor in MonitorLayout.GetMonitors().DistinctBy(monitor => monitor.Dpi))
        {
            using var fixture = new Fixture(WindowPlacementSettings.CenteredOn(monitor, 900, 590), "Light");
            var owner = fixture.Owner;
            var context = $"on a {monitor.Dpi.Value} DPI monitor";
            var registry = Registry(owner);
            Check(registry.Get("session.list").ShowInPalette && !registry.Get("session.list").CanExecute(),
                "the session list command is in Go to… and needs an open tab");
            // The overflow button's routed command follows session.list: with no tabs it's unavailable and opens nothing.
            Check(!WorkspaceTabCommands.ShowAllSessions.CanExecute(null, owner),
                $"the overflow command is unavailable with no tabs, like session.list {context}");
            WorkspaceTabCommands.ShowAllSessions.Execute(null, owner);
            Idle(owner);
            Check(!owner.OwnedWindows.OfType<CommandPalette>().Any(palette => palette.IsVisible),
                $"the overflow command opens no list with no tabs {context}");

            var added = new List<WorkspaceTab>();
            for (var i = 1; i <= 16; i++)
            {
                var state = i switch
                {
                    3 or 9 => RdpSessionState.Failed,
                    5 or 11 => RdpSessionState.Reconnecting,
                    7 or 13 => RdpSessionState.Connecting,
                    _ => RdpSessionState.Connected
                };
                RdpFailureCategory? failure = state == RdpSessionState.Failed ? RdpFailureCategory.SignInFailed : null;
                var name = i == 15 ? "Payroll database" : $"Server {i:D2}";
                added.Add(fixture.AddTab(name, state, failure, temporaryNumber: i == 16 ? 1 : 0));
            }
            var tabs = Find<TabControl>(owner, "WorkspaceTabs");
            tabs.SelectedItem = added[0].Container;
            Idle(owner);

            var button = (Button)tabs.Template.FindName("TabOverflowButton", tabs);
            var scroller = (ScrollViewer)tabs.Template.FindName("TabScroller", tabs);
            var host = (FrameworkElement)tabs.Template.FindName("PART_SelectedContentHost", tabs);
            Check(scroller.ExtentWidth > scroller.ViewportWidth + 1, $"16 tabs overflow the strip at 900 DIP {context}");
            var buttonBounds = Bounds(button, tabs);
            Check(button.IsVisible && button.IsEnabled && button.Focusable && button.IsTabStop,
                $"the overflow button is visible, enabled and keyboard reachable {context} (visible {button.IsVisible}, enabled {button.IsEnabled}, stop {button.IsTabStop}, scrollable {scroller.ScrollableWidth}, tabs {tabs.ActualWidth}, at {buttonBounds})");
            Check(WorkspaceTabCommands.ShowAllSessions.CanExecute(null, owner) && registry.Get("session.list").CanExecute(),
                $"with tabs open the overflow command and session.list are both available {context}");
            Check(buttonBounds.Right <= tabs.ActualWidth + Tolerance && Bounds(scroller, tabs).Right <= buttonBounds.Left + Tolerance &&
                  buttonBounds.Bottom <= Bounds(host, tabs).Top + Tolerance,
                $"the overflow button ends the strip and never covers the tabs or the session (TD-09) {context}");
            Check(new ButtonAutomationPeer(button).GetName() == "All open sessions, 16 tabs" && Equals(button.Content, 16),
                $"the overflow button shows and announces the tab count {context}");

            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            Idle(owner);
            var palette = owner.OwnedWindows.OfType<CommandPalette>().Single();
            Idle(palette);
            try
            {
                Check(new WindowInteropHelper(palette).Handle != new WindowInteropHelper(owner).Handle &&
                      (int)Math.Round(VisualTreeHelper.GetDpi(palette).PixelsPerInchX) == monitor.Dpi.Value,
                    $"the list is its own window, above any session, at the owner's DPI {context}");
                var results = Find<ListBox>(palette, "ResultsList");
                var query = Find<TextBox>(palette, "QueryBox");
                var filters = Find<ComboBox>(palette, "StateFilter");
                Check(Find<TextBlock>(palette, "SessionCountsText").Text == "16 open · 10 connected · 2 reconnecting · 2 failed",
                    "the list counts every tab by state");
                var titles = Titles(results);
                Check(titles.Length == 16 && titles[14] == "Payroll database" && titles[15] == "Private Quick Connect 1",
                    "the list shows every tab, in tab order");
                Check(!titles.Any(title => title.Contains(PrivateEndpoint, StringComparison.OrdinalIgnoreCase)),
                    "a temporary tab is listed by its private label");

                query.Text = "payroll";
                Idle(palette);
                Check(Titles(results).SequenceEqual(["Payroll database"]), "typing filters by name");
                query.Text = "failed";
                Idle(palette);
                Check(Titles(results).SequenceEqual(["Server 03", "Server 09"]), "typing filters by state");
                query.Clear();
                filters.SelectedItem = SessionPaletteFilter.Reconnecting;
                Idle(palette);
                Check(Titles(results).SequenceEqual(["Server 05", "Server 11"]), "the state filter narrows the list");
                filters.SelectedItem = SessionPaletteFilter.All;
                query.Text = "payroll";
                Idle(palette);
                SendKey(query, Key.Down);
                Idle(palette);
                SendKey((ListBoxItem)results.ItemContainerGenerator.ContainerFromIndex(0), Key.Enter);
                Idle(owner);
                Check(!palette.IsVisible && ReferenceEquals(tabs.SelectedItem, added[14].Container),
                    $"Enter opens the chosen tab, even one scrolled out of sight {context}");
            }
            finally
            {
                if (palette.IsVisible) palette.Close();
            }
        }
    }

    public static void StatusAction()
    {
        using var fixture = new Fixture(null, "Light");
        var owner = fixture.Owner;
        var first = fixture.AddTab("Alpha", RdpSessionState.Connected, null);
        var background = fixture.AddTab("Bravo", RdpSessionState.Connected, null);
        var temporary = fixture.AddTab(PrivateEndpoint, RdpSessionState.Connected, null, temporaryNumber: 1);
        var tabs = Find<TabControl>(owner, "WorkspaceTabs");
        tabs.SelectedItem = first.Container;
        Idle(owner);
        var status = Find<TextBlock>(owner, "StatusText");
        var action = Find<Button>(owner, "StatusActionButton");
        Check(!action.IsVisible, "no action without a message that carries one");

        Invoke(owner, "ShowBackgroundSessionStatus", background, "Synthetic failure");
        Idle(owner);
        Check(action.IsVisible && action.Content as string == "Show tab" &&
              new ButtonAutomationPeer(action).GetName() == "Show tab: Bravo" &&
              status.Text == "Bravo (background tab): Synthetic failure",
            "a background failure carries one named action");
        ((IInvokeProvider)new ButtonAutomationPeer(action).GetPattern(PatternInterface.Invoke)!).Invoke();
        Idle(owner);
        Check(ReferenceEquals(tabs.SelectedItem, background.Container) && !action.IsVisible,
            "the action opens that tab and is then gone");

        Invoke(owner, "ShowBackgroundSessionStatus", temporary, "Synthetic failure");
        Idle(owner);
        Check(!new ButtonAutomationPeer(action).GetName().Contains(PrivateEndpoint, StringComparison.OrdinalIgnoreCase) &&
              new ButtonAutomationPeer(action).GetName() == "Show tab: Private Quick Connect 1",
            "a temporary tab's action uses its private label");
        // The temporary tab's Identity.Name is its endpoint; none of the visible, tooltip or announced text may carry it.
        var statusPeer = UIElementAutomationPeer.CreatePeerForElement(status);
        var exposed = new[]
        {
            status.Text,
            status.ToolTip as string ?? "",
            statusPeer.GetName(),
            action.Content as string ?? "",
            action.ToolTip as string ?? "",
            new ButtonAutomationPeer(action).GetName()
        };
        Check(status.Text == "Private Quick Connect 1 (background tab): Synthetic failure" &&
              status.ToolTip as string == status.Text && statusPeer.GetName() == status.Text,
            $"a temporary tab's status message, tooltip and live region use its private label: {status.Text}");
        Check(!exposed.Any(text => text.Contains(PrivateEndpoint, StringComparison.OrdinalIgnoreCase)),
            "no status text, tooltip or accessible name exposes a temporary tab's endpoint");
        status.Text = "Another message";
        Idle(owner);
        Check(!action.IsVisible, "a newer message removes the old action");
        Check(ReferenceEquals(tabs.SelectedItem, background.Container), "a removed action never runs");
    }

    private static void RequireCounts(MainWindow owner, int all, int favourites, int recent, string scenario)
    {
        Idle(owner);
        var actual = new[] { "ShowAllButton", "ShowFavoritesButton", "ShowRecentButton" }
            .Select(name => Find<RadioButton>(owner, name)).Select(section => $"{section.Content}, {AutomationProperties.GetHelpText(section)}").ToArray();
        string Counted(string label, int count) => $"{label}, {count} connection{(count == 1 ? "" : "s")}";
        Check(actual.SequenceEqual([Counted("All connections", all), Counted("Favourites", favourites), Counted("Recent", recent)]) &&
              new[] { "ShowAllButton", "ShowFavoritesButton", "ShowRecentButton" }.Select(name => UiAssist.GetDetail(Find<RadioButton>(owner, name))).SequenceEqual([$"{all}", $"{favourites}", $"{recent}"]),
            $"section counts {scenario}: {string.Join(", ", actual)}");
    }

    // Host names can't contain spaces; an invalid synthetic profile would be skipped on load, leaving the list empty.
    private static ConnectionProfile Profile(string name) =>
        new() { Name = name, Host = $"{name.ToLowerInvariant().Replace(' ', '-')}.example.invalid", Group = "Synthetic" };

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;

    private static string[] Titles(ListBox results) => results.Items.Cast<object>().Select(row =>
        (string)row.GetType().GetProperty("Title")!.GetValue(row)!).ToArray();

    private static Rect Bounds(FrameworkElement element, Visual relativeTo) =>
        new(element.TranslatePoint(new Point(), (UIElement)relativeTo), new System.Windows.Size(element.ActualWidth, element.ActualHeight));

    private static void SendKey(FrameworkElement element, Key key)
    {
        var input = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, Environment.TickCount, key)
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
        target.GetType().GetMethod(method, NonPublicInstance)!.Invoke(target, arguments);
    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException(scenario);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("rdcm-s11-");
        private readonly TabControl _tabs;
        public MainWindow Owner { get; }

        public Fixture(WindowPlacementSettings? placement, string appearance, ConnectionProfile[]? profiles = null,
            Action<AppSettings>? configure = null)
        {
            var store = new ProfileStore(Path.Combine(_directory.FullName, "connections.json"));
            var saved = profiles ?? new[] { Profile("Synthetic workstation") };
            Check(saved.All(profile => ProfileValidation.Validate(profile, []) is null),
                "every synthetic S11 profile is valid, so the window loads it");
            store.Save(saved);
            var preferences = new AppSettingsStore(Path.Combine(_directory.FullName, "settings.json"));
            var settings = new AppSettings { MainWindow = placement, Appearance = appearance };
            configure?.Invoke(settings);
            preferences.Save(settings);
            Owner = new MainWindow(store, preferences) { ShowActivated = false, ShowInTaskbar = false };
            _tabs = Find<TabControl>(Owner, "WorkspaceTabs");
            Owner.Show();
            Idle(Owner);
            Check(Owner.Profiles.Count == saved.Length, $"the window loads all {saved.Length} synthetic profiles: {Owner.Profiles.Count}");
        }

        public WorkspaceTab AddTab(string name, RdpSessionState state, RdpFailureCategory? failure, int temporaryNumber = 0)
        {
            var identity = new SessionIdentity(Guid.NewGuid(), temporaryNumber == 0 ? Guid.NewGuid() : null, name,
                temporaryNumber == 0 ? "overflow-saved.example.invalid" : PrivateEndpoint, 3389, "", "");
            var tab = new WorkspaceTab(identity, null!)
            {
                Container = new TabItem { Header = temporaryNumber == 0 ? name : $"Private Quick Connect {temporaryNumber}", Content = new Border() },
                Snapshot = new(1, state, RdpEndReason.None, "Synthetic state", null, identity,
                    failure.HasValue ? new(failure.Value) : null)
            };
            typeof(WorkspaceTab).GetProperty("PrivateSessionNumber", NonPublicInstance)!.SetValue(tab, temporaryNumber);
            tab.Container.Tag = tab;
            Owner.Tabs.Add(tab);
            _tabs.Items.Add(tab.Container);
            Invoke(Owner, "UpdateWorkspace");
            return tab;
        }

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
