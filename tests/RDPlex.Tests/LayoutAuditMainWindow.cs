using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using RDCM;
using static LayoutAuditChecks;
using Application = System.Windows.Application;
using ListBox = System.Windows.Controls.ListBox;
using TabControl = System.Windows.Controls.TabControl;

/// <summary>
/// The layout audit for the windows that aren't dialogs: Home, the narrow list and a session beside it, the tabs, and a
/// session in its own window. Sessions are real tabs to this computer's own closed port, then given each state.
/// </summary>
internal static class LayoutAuditMainWindow
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Sizes() => Report(problems => With("Light", 1, () => Everything("", Enum.GetValues<Amount>(), Scales, problems)));

    public static void Appearances() => Report(problems =>
    {
        try
        {
            With("Dark", 1, () => Everything("Dark, ", [Amount.Typical], [96, 168], problems));
            TitleBarFrame.Disabled = true;
            With("HighContrast", 1, () => Everything("High Contrast and Windows' own title bar, ", [Amount.Typical], [96, 168], problems));
            TitleBarFrame.Disabled = false;
            With("Light", TextScale.Largest, () => Everything("Largest text, ", Enum.GetValues<Amount>(), [96, 144, 192], problems));
        }
        finally
        {
            TitleBarFrame.Disabled = false;
        }
    });

    private static void Report(Action<List<string>> audit)
    {
        var problems = new List<string>();
        try
        {
            audit(problems);
        }
        finally
        {
            MonitorLayout.Simulated = null;
        }
        LayoutAuditChecks.Report("layout problems in the main window and a session's own window", problems);
    }

    private static void Everything(string appearance, Amount[] amounts, int[] scales, List<string> problems)
    {
        foreach (var amount in amounts)
        {
            var found = new List<string>();
            var folder = Directory.CreateTempSubdirectory("rdplex-main-layout-");
            using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            MonitorLayout.Simulated = new(OneScreen(96), _ => { });
            var window = Create(folder.FullName, amount, ((IPEndPoint)reserved.LocalEndPoint!).Port);
            // Its own default size, on a runner's small screen too.
            var (width, height) = (window.Width, window.Height);
            try
            {
                window.Show();
                (window.Width, window.Height) = (width, height);
                LayoutAuditWindows.Idle(window);
                Check(Math.Abs(window.ActualWidth - width) <= 1 && Math.Abs(window.ActualHeight - height) <= 1, $"the main window has its default size, {width}x{height}, not {window.ActualWidth}x{window.ActualHeight}");
                States(window, amount, scales, found);
            }
            finally
            {
                foreach (var tab in window.Tabs.ToArray()) Invoke(window, "CloseTab", [typeof(WorkspaceTab), typeof(bool)], tab, false);
                window.Close();
                LayoutAuditWindows.Idle(window);
                folder.Delete(recursive: true);
            }
            problems.AddRange(found.Select(problem => appearance + problem));
        }
    }

    private const string LongAddress = "reporting-database-second-instance.disaster-recovery.melbourne.asia-pacific.corp.example.com";

    /// <summary>How many tabs very long content has: enough to fill the strip and more.</summary>
    private const int Opened = 12;

    private static MainWindow Create(string folder, Amount amount, int port)
    {
        var text = amount == Amount.Long;
        var longName = "Melbourne disaster recovery reporting database server, second instance (read only)";
        // The first ones are opened, so they need an address that refuses at once.
        ConnectionProfile[] profiles = amount == Amount.Empty ? [] : [.. Enumerable.Range(1, text ? 40 : 6).Select(index => new ConnectionProfile
        {
            Name = text ? $"{longName} {index}" : $"Web {index:00}",
            Host = text && index > Opened ? LongAddress : "127.0.0.1",
            Port = port,
            Username = text ? "CORPORATE-SERVICES\\administrator.reporting.database" : "LAB\\alex",
            Group = text ? $"Asia Pacific/Australia/New South Wales/Sydney/Data centre two/Production/Database servers/{index:00}" : index < 4 ? "Sydney/Production" : "Sydney/Test",
            Environment = text || index < 4 ? "Production" : index == 5 ? "Development" : null,
            WakeOnLan = text || index == 1 ? new ProfileWakeOnLan { MacAddress = "00-00-5E-00-53-01" } : null
        })];
        var store = new ProfileStore(Path.Combine(folder, "connections.json"));
        store.Save(profiles);
        SavedView[] views = amount == Amount.Empty ? [] : [new(Guid.NewGuid(), text ? longName[..76] : "Production", "env:production", ConnectionListMode.All)];
        new SavedViewStore(Path.Combine(folder, "savedviews.json")).Save(views);
        var settings = new AppSettingsStore(Path.Combine(folder, "settings.json"));
        settings.Save(new AppSettings
        {
            Appearance = Appearance,
            FavoriteProfileIds = [.. profiles.Take(4).Select(profile => profile.Id)],
            RecentConnections = [.. profiles.Take(2).Select(profile => new RecentConnection { ProfileId = profile.Id, LastConnected = DateTimeOffset.Now })],
            LastAttempts = [.. profiles.Take(3).Select((profile, index) => new ConnectionAttempt { ProfileId = profile.Id, At = DateTimeOffset.Now.AddDays(-index), Outcome = index == 2 ? ConnectionAttempt.Failed : ConnectionAttempt.Connected })],
            PinnedViews = [.. views.Select(view => view.Id)]
        });
        var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, ProductionPrompt = _ => true };
        LayoutAuditWindows.AllowAnySize(window);
        return window;
    }

    /// <summary>What hides an element, for a check that fails on a computer nobody can look at.</summary>
    private static string Hidden(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null; node = System.Windows.Media.VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: not Visibility.Visible } hidden) return $"{hidden.GetType().Name} '{(hidden as FrameworkElement)?.Name}' is {hidden.Visibility}";
            if (node is Window) return "nothing up to its window is hidden";
        }
        return "it isn't in a window";
    }

    /// <summary>What opens from a chosen row, each a window of its own: every tooltip, and the menu of its … button.</summary>
    private static void FromChosenRow(MainWindow window, ListBox list, string where, List<string> found)
    {
        var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem);
        foreach (var element in HomeChecks.Descendants<FrameworkElement>(row).Where(element => element is { IsVisible: true, ToolTip: not null }).ToArray())
        {
            // WPF makes this window itself when the pointer rests on the element.
            var tip = new System.Windows.Controls.ToolTip { Content = element.ToolTip, DataContext = element.DataContext, PlacementTarget = element, IsOpen = true };
            LayoutAuditWindows.Idle(window);
            Check(tip.IsVisible, $"the tooltip of {element.GetType().Name} '{element.Name}' opens");
            found.AddRange(LayoutAudit.Problems(tip).Select(problem => $"{where}, tooltip of {element.GetType().Name} '{element.Name}': {problem}"));
            tip.IsOpen = false;
            tip.Content = null;
        }
        if (HomeChecks.Descendants<Button>(row).FirstOrDefault(button => button is { Name: "RowMoreButton", IsVisible: true }) is { } more) FromMenu(window, more, list.ContextMenu!, $"{where}, the row's menu", found);
    }

    /// <summary>A menu as its button opens it, and with the keyboard on its last command.</summary>
    private static void FromMenu(MainWindow window, Button more, ContextMenu menu, string where, List<string> found)
    {
        // The real mouse pointer may rest where the menu opens, and would highlight what is under it in the keyboard's place.
        menu.IsHitTestVisible = false;
        more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        LayoutAuditWindows.Idle(window);
        Check(menu is { IsOpen: true, IsVisible: true }, $"{where} opens");
        found.AddRange(LayoutAudit.Problems(menu).Select(problem => $"{where}: {problem}"));
        // The item that is pointed at has to stand out from the others, so the menu keeps the window's colours.
        foreach (var role in new[] { "PopupBackground", "PanelHover", "PrimaryText" })
            Check(((System.Windows.Media.SolidColorBrush)menu.FindResource(role)).Color == ((System.Windows.Media.SolidColorBrush)Application.Current.Resources[role]).Color,
                $"{where} keeps the window's {role}");
        // A menu taller than the screen scrolls to the command the keyboard reaches: Up in a menu that has just opened goes to the last one.
        var last = menu.Items.OfType<MenuItem>().Last(item => item is { IsVisible: true, IsEnabled: true });
        // On a busy computer the menu can open a moment before it gets the keyboard; until then no command is highlighted.
        for (var attempt = 0; attempt < 10 && menu.IsOpen && !menu.Items.OfType<MenuItem>().Any(item => item.IsHighlighted); attempt++)
        {
            if (attempt > 0)
            {
                LiveLabChecks.Pump(TimeSpan.FromMilliseconds(200));
                // Another program can take the foreground while the menu opens, and then no key reaches it. Opened again, it does.
                menu.IsOpen = false;
                window.Activate();
                LayoutAuditWindows.Idle(window);
                more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                LayoutAuditWindows.Idle(window);
            }
            menu.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(menu)!, 0, System.Windows.Input.Key.Up)
                { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
            LayoutAuditWindows.Idle(window);
        }
        Check(last.IsHighlighted, $"the Up key goes to the menu's last command (menu open: {menu.IsOpen}, highlighted: {menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsHighlighted)?.Header ?? "nothing"})");
        found.AddRange(LayoutAudit.Problems(menu).Where(problem => problem.StartsWith("High Contrast", StringComparison.Ordinal)).Select(problem => $"{where}, on its last command: {problem}"));
        var end = last.TranslatePoint(new System.Windows.Point(0, last.ActualHeight), menu).Y;
        Check(end > 0 && end <= menu.ActualHeight, $"the menu's last command comes into view ({end:0} of {menu.ActualHeight:0})");
        menu.IsOpen = false;
        menu.IsHitTestVisible = true;
        LayoutAuditWindows.Idle(window);
    }

    private static void States(MainWindow window, Amount amount, int[] scales, List<string> found)
    {
        void Look(string state, bool form = false) => Audit(window, $"Main window, {state}", amount, scales, found, form);
        if (amount == Amount.Empty)
        {
            Look("no connections", form: true);
            return;
        }
        var list = (ListBox)window.FindName("ConnectionsList");
        // Selecting a row when all are selected leaves them all selected, so the others are taken out first.
        void Choose(ConnectionProfile profile)
        {
            list.UnselectAll();
            list.SelectedItem = profile;
            list.ScrollIntoView(profile);
            LayoutAuditWindows.Idle(window);
            Check(list.SelectedItems.Count == 1 && ((FrameworkElement)window.FindName("ViewTools")).IsVisible, "one row is chosen, and the list's own tools are measured");
        }
        var second = (ConnectionProfile)list.Items[1]!;
        Choose(second);
        Look("Home");
        // Go to… is as wide as its text needs, or as this window leaves it.
        var usual = window.Width;
        foreach (var width in new[] { usual, window.MinWidth })
        {
            window.Width = width;
            LayoutAuditWindows.Idle(window);
            foreach (var query in new[] { "", "e" })
            {
                Invoke(window, "ShowCommandPalette", [typeof(string), typeof(bool)], query, false);
                var palette = window.OwnedWindows.OfType<CommandPalette>().Single();
                try { Audit(palette, $"Go to, \"{query}\", over a window {width:0} wide", amount, scales, found); }
                finally { palette.Close(); }
            }
        }
        window.Width = usual;
        LayoutAuditWindows.Idle(window);
        FromChosenRow(window, list, $"Main window, Home ({amount} content)", found);
        // Its last command, Back up workspace, has a second line.
        FromMenu(window, (Button)window.FindName("MoreButton"), (ContextMenu)window.FindName("MoreMenu"), $"Main window, Home's … menu ({amount} content)", found);
        list.SelectAll();
        Look("Home with several selected");
        Choose(second);
        var compact = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("CompactListToggle");
        compact.IsChecked = true;
        Look("Home with compact rows");
        compact.IsChecked = false;
        ((System.Windows.Controls.TextBox)window.FindName("SearchBox")).Text = "nothing has this name";
        Look("Home without results");
        ((System.Windows.Controls.TextBox)window.FindName("SearchBox")).Text = "";

        // One tab, or enough of them to fill the strip and more.
        var tabs = (TabControl)window.FindName("WorkspaceTabs");
        for (var count = 0; count < (amount == Amount.Long ? Opened : 1); count++)
            Invoke(window, "OpenTab", [typeof(ConnectionProfile)], window.Profiles[count]);
        Check(window.Tabs.All(item => item.Identity.Host == "127.0.0.1"), "only addresses that refuse at once are opened");
        var tab = window.Tabs[^1];
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (window.Tabs.Any(item => item.Session.HasActiveSession) && DateTime.UtcNow < deadline) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
        Check(window.Tabs.All(item => !item.Session.HasActiveSession), "the synthetic sessions have ended");
        // Home again: a favourite whose session failed has its star, its mark and its longest status in one row.
        var session = tabs.SelectedItem;
        tabs.SelectedIndex = 0;
        Choose(window.Profiles[^1]);
        list.ScrollIntoView(window.Profiles[0]);
        LayoutAuditWindows.Idle(window);
        var failed = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(list.Items.IndexOf(window.Profiles[0]));
        // A pointer that rests on the row, as a hosted runner's can, would put the row's buttons in its status's place.
        var pointed = failed.IsMouseOver;
        list.IsHitTestVisible = false;
        LayoutAuditWindows.Idle(window);
        var mark = HomeChecks.Descendants<SessionMark>(failed).FirstOrDefault(item => item.IsVisible);
        var star = HomeChecks.Descendants<System.Windows.Controls.Button>(failed).Single(button => button.Name == "HomeFavoriteButton");
        Check(mark is not null && star.Tag is true && (star.IsVisible || TextScale.IsLarge),
            "a favourite's row has its star (with large text only once the window is wide enough) and the mark of its failed session " +
            $"(mark: {mark?.State ?? "none"}, star: {star.Tag} {star.Visibility}, pointer on it: {pointed}, then {failed.IsMouseOver}, keyboard in it: {failed.IsKeyboardFocusWithin})");
        Look("Home with a failed session");
        // As with the pointer on each tab: its close button shows, also in the narrowest one.
        var headers = HomeChecks.Descendants<TabHeaderPanel>(tabs).Where(header => header.IsVisible).ToArray();
        Check(headers.Length > 0, "the session tabs are measured with their close buttons");
        foreach (var header in headers) (header.IsCloseShown, header.Children[3].Opacity) = (true, 1);
        Look("Home with the pointer on the tabs");
        foreach (var header in headers)
        {
            header.ClearValue(TabHeaderPanel.IsCloseShownProperty);
            header.Children[3].ClearValue(UIElement.OpacityProperty);
        }
        // Go to… with the open sessions only: a longer name than its row has room for is in its tooltip.
        Invoke(window, "ShowCommandPalette", [typeof(string), typeof(bool)], "", false);
        var sessions = window.OwnedWindows.OfType<CommandPalette>().Single();
        try
        {
            sessions.ShowSessions();
            Audit(sessions, "Go to, open sessions", amount, scales, found);
            var titles = HomeChecks.Descendants<ListBoxItem>(sessions).Where(row => row is { IsVisible: true, DataContext: SessionPaletteRow }).ToArray();
            Check(titles.Length > 0 && titles.All(row => HomeChecks.Descendants<TextBlock>(row).Any(text => text.ToolTip is string tip && tip.StartsWith(((SessionPaletteRow)row.DataContext).Title, StringComparison.Ordinal))),
                "every open session in Go to… has its whole name in a tooltip");
        }
        finally { sessions.Close(); }
        list.IsHitTestVisible = true;
        tabs.SelectedItem = session;
        LayoutAuditWindows.Idle(window);
        // The list beside the session has a chosen row with an environment, as after connecting from it.
        var chosen = window.Profiles.First(profile => profile.Environment is not null);
        Choose(chosen);
        Check(list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is ListBoxItem { IsSelected: true, IsVisible: true }, "the list beside the session shows its chosen row");
        FromChosenRow(window, list, $"Main window, the list beside a session ({amount} content)", found);
        Check(ReferenceEquals(tabs.SelectedItem, session), "the session is still the chosen tab");
        list.SelectAll();
        Look("a session beside several selected connections");
        Choose(chosen);
        var identity = amount == Amount.Long ? tab.Identity with { Host = LongAddress } : tab.Identity;

        void Set(RdpSessionState state, RdpFailureCategory? failure = null, string? detail = null) => Invoke(window, "ApplySnapshot", [typeof(WorkspaceTab), typeof(RdpSessionSnapshot)], tab,
            new RdpSessionSnapshot(tab.Snapshot!.Sequence + 1, state, RdpEndReason.ConnectFailed, $"{state}", detail, identity, failure is { } category ? new RdpFailureInfo(category, 516) : null));
        Set(RdpSessionState.Failed, RdpFailureCategory.Unreachable, "Remote Desktop can't connect to the remote computer for one of these reasons.");
        Look("a failed session", form: true);
        tab.Recovery.Checked = new(NameCheck.NotFound, PortCheck.NotChecked);
        tab.Recovery.Results = ConnectionRecovery.Describe(tab.Recovery.Checked, tab.Identity.Port);
        tab.View!.ReportedDetail.IsExpanded = true;
        Invoke(window, "ShowRecovery", [typeof(WorkspaceTab), typeof(bool)], tab, false);
        Look("a failed session after a check");
        tab.View.ReportedDetail.IsExpanded = false;
        Set(RdpSessionState.Connecting);
        Look("connecting", form: true);
        Set(RdpSessionState.Disconnected);
        Look("a disconnected session", form: true);
        compact.IsChecked = true;
        Look("a disconnected session beside compact rows");
        compact.IsChecked = false;

        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
        Set(RdpSessionState.Failed, RdpFailureCategory.TimedOut, "Remote Desktop can't connect to the remote computer for one of these reasons.");
        // The connection has a MAC address, so this panel has everything it can have.
        Check(tab.View!.WakeButton.IsVisible, $"the failed session offers Wake and reconnect ({Hidden(tab.View.WakeButton)}; the {tab.Snapshot?.State} tab {(ReferenceEquals(tabs.SelectedItem, tab.Container) ? "is" : "isn't")} selected, " +
            $"waiting: {tab.Recovery.Wait is not null}, saved: {window.Profiles.FirstOrDefault(profile => profile.Id == tab.Identity.ProfileId)?.WakeOnLan is not null}, own window: {tab.SeparateWindow is not null})");
        Check(System.Windows.Automation.AutomationProperties.GetName(tab.View.AppControlsButton).StartsWith((string)tab.View.AppControlsButton.Content, StringComparison.Ordinal),
            "the name of Release keyboard starts with the words on it, for voice control");
        Look("a failed session with every action", form: true);
        commands.Get("session.newwindow").Execute();
        LayoutAuditWindows.Idle(window);
        Look("a session in its own window", form: true);
        var separate = tab.SeparateWindow!;
        LayoutAuditWindows.AllowAnySize(separate);
        // Or as high as the work area, when this PC's own scale leaves less.
        var room = Math.Min(640, OneScreen(96)[0].WorkArea.Height / System.Windows.Media.VisualTreeHelper.GetDpi(separate).DpiScaleY - 1);
        Check(TextScale.Factor > 1 || (separate.Width >= 760 && separate.Height >= room), $"a session's window opens large enough for its panel, not {separate.Width}x{separate.Height}");
        Audit(separate, "Session window, failed", amount, scales, found);
        // The fullest toolbar: connected, its identity not verified, and its connection changed since.
        tab.View.Apply(new RdpSessionSnapshot(tab.Snapshot!.Sequence + 1, RdpSessionState.Connected, RdpEndReason.None, "Connected · 2560 x 1440 · 150%", null, identity,
            ServerAuthentication: new ServerAuthenticationStatus(ServerAuthenticationMode.WarnIfUnverified, ServerAuthenticationMode.Off, ServerAuthenticationSource.MachinePolicy)));
        tab.View.HostContainer.Visibility = Visibility.Hidden;
        tab.View.ProfileChangedChip.Visibility = Visibility.Visible;
        Audit(separate, "Session window, connected", amount, scales, found);
        // It would close when another window is used, such as by whoever is at this PC.
        tab.View.DisplayPopup.StaysOpen = true;
        tab.View.DisplayButton.IsChecked = true;
        LayoutAuditWindows.Idle(separate);
        Check(tab.View.DisplayPopup.IsOpen, "the display popup is open while it's measured");
        Audit(separate, "Session window, connected, display popup", amount, scales, found);
        Check(tab.View.DisplayPopup.IsOpen, "the display popup was open while it was measured");
        tab.View.DisplayButton.IsChecked = false;
        tab.View.DisplayPopup.StaysOpen = false;
        commands.Get("session.backtotabs").Execute();
        LayoutAuditWindows.Idle(window);
        tabs.SelectedItem = tab.Container;
        Look("a connected session");
    }

    private static void Invoke(MainWindow window, string method, Type[] types, params object?[] arguments) =>
        typeof(MainWindow).GetMethod(method, NonPublicInstance, types)!.Invoke(window, arguments);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"Layout audit check failed: {scenario}.");
    }
}
