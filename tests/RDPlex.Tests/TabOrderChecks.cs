using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B12: reorder session tabs with Ctrl+Shift+Page Up/Page Down, the tab menu or a drag within the strip. Synthetic tabs
/// aimed at a reserved loopback port that never answers; the hosted lab's b12 scenario moves a connected tab.
/// </summary>
internal static class TabOrderChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Desktop()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-b12-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save(new[] { "Alpha", "Bravo", "Charlie" }.Select(name =>
            new ConnectionProfile { Name = name, Host = "127.0.0.1", Port = port }).ToArray());
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            foreach (var profile in window.Profiles.OrderBy(item => item.Name).ToArray()) open.Invoke(window, [profile]);
            var strip = (TabControl)window.FindName("WorkspaceTabs");
            var status = (TextBlock)window.FindName("StatusText");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var left = commands.Get("session.moveleft");
            var right = commands.Get("session.moveright");
            Require(left.Shortcut == new Shortcut(Key.PageUp, ModifierKeys.Control | ModifierKeys.Shift) &&
                    right.Shortcut == new Shortcut(Key.PageDown, ModifierKeys.Control | ModifierKeys.Shift) &&
                    left.DisplayShortcut == "Ctrl+Shift+Page Up" && right.DisplayShortcut == "Ctrl+Shift+Page Down" &&
                    left.ShowInPalette && right.ShowInReference,
                $"Ctrl+Shift+Page Up and Page Down move the current tab, and Go to… and F1 list them ({left.DisplayShortcut}, {right.DisplayShortcut}).");

            var alpha = window.Tabs[0];
            strip.SelectedItem = alpha.Container;
            window.Activate();
            alpha.Container.Focus();
            Idle(window);
            // What keeps a live session: its control's window and the window that holds it stay the same, in the same
            // place. (Moving a TabItem broadcasts Unloaded and Loaded through its logical content; that alone is harmless.)
            var view = (FrameworkElement)alpha.Container.Content;
            var host = alpha.Host!;
            alpha.Session.EnsureHandle();
            var windows = Windows(alpha);
            var viewParent = System.Windows.Media.VisualTreeHelper.GetParent(view);
            var selections = 0;
            strip.SelectionChanged += (_, args) => { if (ReferenceEquals(args.OriginalSource, strip)) selections++; };
            Require(!left.CanExecute() && right.CanExecute(), "At the left end only Move right is available.");

            // The window's shortcut lookup (what a key press reaches) finds the move, in text fields too.
            var keys = ModifierKeys.Control | ModifierKeys.Shift;
            Require(commands.FindByShortcut(Key.PageUp, keys, inTextInput: false) is null &&
                    commands.FindByShortcut(Key.PageDown, keys, inTextInput: true) == right,
                "Ctrl+Shift+Page Down reaches Move right, and Ctrl+Shift+Page Up does nothing at the left end.");
            commands.FindByShortcut(Key.PageDown, keys, inTextInput: false)!.Execute();
            var announced = status.Text;
            Idle(window);
            Require(Order(window, strip) == "Bravo Alpha Charlie" && ReferenceEquals(strip.SelectedItem, alpha.Container) &&
                    selections == 0 && view.IsLoaded && host.IsLoaded &&
                    ReferenceEquals(System.Windows.Media.VisualTreeHelper.GetParent(view), viewParent) &&
                    Windows(alpha) == windows && windows.Control != IntPtr.Zero,
                $"Move right moves the tab, keeps it selected and keeps its session's windows where they were ({Order(window, strip)}, " +
                $"{selections} selection changes, windows {windows} then {Windows(alpha)}).");
            Require(alpha.Container.IsKeyboardFocused,
                $"Keyboard focus stays on the moved tab ({Keyboard.FocusedElement?.GetType().Name ?? "nothing"}).");
            Require(announced == "Moved Alpha to position 2 of 3.", $"The new position is announced ({announced}).");
            // Events from the session view still pass through its tab (for example a right-click for the tab menu).
            var reached = 0;
            alpha.Container.AddHandler(UIElement.MouseUpEvent, new MouseButtonEventHandler((_, _) => reached++), true);
            ((SessionView)view).StatusTextBlock.RaiseEvent(
                new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.MouseUpEvent });
            Require(reached == 1, "A mouse event in the session view still reaches its tab.");
            commands.Get("session.next").Execute();
            Idle(window);
            Require(ReferenceEquals(strip.SelectedItem, window.Tabs[2].Container) && window.Tabs[2].Identity.Name == "Charlie",
                "Ctrl+Tab follows the new order.");

            commands.Get("session.goto.1").Execute();
            Idle(window);
            Require(ReferenceEquals(strip.SelectedItem, window.Tabs[0].Container) && window.Tabs[0].Identity.Name == "Bravo",
                "Ctrl+1 follows the new order.");
            strip.SelectedItem = window.Tabs[2].Container;
            Idle(window);
            Require(left.CanExecute() && !right.CanExecute(), "At the right end only Move left is available.");

            // The tab's menu moves it too, and offers only what's possible.
            var menu = alpha.Container.ContextMenu;
            menu.PlacementTarget = alpha.Container;
            menu.IsOpen = true;
            Idle(window);
            var moveLeft = menu.Items.OfType<MenuItem>().Single(item => AccessText(item) == "Move tab left");
            var moveRight = menu.Items.OfType<MenuItem>().Single(item => AccessText(item) == "Move tab right");
            Require(moveLeft.IsEnabled && moveRight.IsEnabled && Equals(moveLeft.InputGestureText, "Ctrl+Shift+Page Up") &&
                    Equals(moveRight.InputGestureText, "Ctrl+Shift+Page Down"),
                "The tab menu has Move left and Move right with their shortcuts.");
            ((IInvokeProvider)new MenuItemAutomationPeer(moveLeft).GetPattern(PatternInterface.Invoke)!).Invoke();
            menu.IsOpen = false;
            Idle(window);
            Require(Order(window, strip) == "Alpha Bravo Charlie", $"Move left from the tab menu moves it ({Order(window, strip)}).");

            // A tab dropped on another tab's header takes its place; only a tab of this window is accepted.
            Require(Drag(window.Tabs[0], TabData(window.Tabs[2]), DragDrop.DragOverEvent) is { Handled: true, Effects: DragDropEffects.Move } &&
                    Drag(window.Tabs[0], TabData(window.Tabs[0]), DragDrop.DragOverEvent) is { Handled: true, Effects: DragDropEffects.None },
                "Dragging a tab over another tab offers a move; over itself it doesn't.");
            // The selected tab (Charlie) moves two places each way; the unselected tabs it passes keep their windows.
            var bravo = window.Tabs[1];
            bravo.Session.EnsureHandle();
            var bravoWindows = Windows(bravo);
            var selectionsBefore = selections;
            Drag(window.Tabs[0], TabData(window.Tabs[2]), DragDrop.DropEvent);
            Idle(window);
            Require(Order(window, strip) == "Charlie Alpha Bravo", $"A drop moves the tab where it's dropped ({Order(window, strip)}).");
            Drag(window.Tabs[2], TabData(window.Tabs[0]), DragDrop.DropEvent);
            Idle(window);
            Require(Order(window, strip) == "Alpha Bravo Charlie", $"A drop to the right moves it after the target ({Order(window, strip)}).");
            Require(selections == selectionsBefore && ReferenceEquals(strip.SelectedItem, window.Tabs[2].Container) &&
                    Windows(bravo) == bravoWindows && bravoWindows.Control != IntPtr.Zero,
                $"Drops keep the selection, and a passed tab keeps its windows ({selections - selectionsBefore} selection changes, " +
                $"windows {bravoWindows} then {Windows(bravo)}).");
            var stranger = new WorkspaceTab(new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Stranger", "127.0.0.1", port, "", "Lab"),
                window.Tabs[0].Session);
            Require(Drag(window.Tabs[1], TabData(stranger), DragDrop.DragOverEvent) is { Effects: DragDropEffects.None } &&
                    Order(window, strip) == "Alpha Bravo Charlie",
                "A tab that isn't open in this window can't be dropped.");
            // Files dragged onto a tab still reach the window's import, and a tab dragged elsewhere can't be dropped.
            var files = Drag(window.Tabs[1], new DataObject(DataFormats.FileDrop, new[] { Path.Combine(folder.FullName, "a.rdp") }),
                DragDrop.DragOverEvent);
            var elsewhere = Drag(status, TabData(window.Tabs[1]), DragDrop.DragOverEvent);
            Require(files is { Handled: true, Effects: DragDropEffects.Copy } && elsewhere is { Handled: true, Effects: DragDropEffects.None },
                $"Files over a tab offer the import ({files.Effects}); a tab over the status bar offers nothing ({elsewhere.Effects}).");
            // A press on the tab's Close button never starts a drag; a press on its name does.
            var closeButton = Descendants(window.Tabs[1].Container).OfType<Button>().Single();
            var dragStart = typeof(MainWindow).GetField("_tabDragStart", NonPublicInstance)!;
            Press(closeButton);
            var fromClose = dragStart.GetValue(window);
            Press(Descendants(window.Tabs[1].Container).OfType<TextBlock>().First(block => block.Text == "Bravo"));
            var fromName = dragStart.GetValue(window);
            window.Tabs[1].Container.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseLeaveEvent });
            Require(fromClose is null && fromName is not null && dragStart.GetValue(window) is null,
                $"Only a press on the tab's name can start a drag, and leaving the tab forgets it (Close {fromClose ?? "none"}, name {fromName ?? "none"}, after leaving {dragStart.GetValue(window) ?? "none"}).");

            // A Quick Connect tab is named by its private label, never its address.
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            Idle(window);
            var quick = window.Tabs[^1];
            left.Execute();
            var quickStatus = status.Text;
            var quickNames = quick.Container.ContextMenu.Items.OfType<MenuItem>()
                .Where(item => AccessText(item) is "Move tab left" or "Move tab right")
                .Select(item => System.Windows.Automation.AutomationProperties.GetName(item)).ToArray();
            Require(quickStatus == "Moved Private Quick Connect 1 to position 3 of 4." &&
                    quickNames.SequenceEqual(["Move Private Quick Connect 1 tab left", "Move Private Quick Connect 1 tab right"]),
                $"A Quick Connect tab's move uses its private label ({quickStatus}; {string.Join(", ", quickNames)}).");

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            foreach (var tab in window.Tabs.ToArray()) close.Invoke(window, [tab, false]);
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Phase 8: where keyboard focus lands after switching tabs. The keyboard routes leave it on the tab they select, not on
    /// the first button of its toolbar (WPF's choice), and leave focus outside the tabs alone; a click on a tab that isn't
    /// connected keeps it on the tab. The tf live scenario clicks a connected session's tab, which sends the keyboard into it.
    /// </summary>
    public static void FocusAfterSwitch()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-tab-focus-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save(new[] { "Alpha", "Bravo", "Charlie" }.Select(name =>
            new ConnectionProfile { Name = name, Host = "127.0.0.1", Port = port }).ToArray());
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            foreach (var profile in window.Profiles.OrderBy(item => item.Name).ToArray()) open.Invoke(window, [profile]);
            var strip = (TabControl)window.FindName("WorkspaceTabs");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var (alpha, bravo, charlie) = (window.Tabs[0], window.Tabs[1], window.Tabs[2]);
            string Focused() => Keyboard.FocusedElement is FrameworkElement element
                ? $"{element.GetType().Name} '{System.Windows.Automation.AutomationProperties.GetName(element)}'" : "nothing";

            strip.SelectedItem = alpha.Container;
            window.Activate();
            Idle(window);
            var view = (FrameworkElement)alpha.Container.Content;
            view.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            Idle(window);
            Require(view.IsKeyboardFocusWithin && !alpha.Container.IsKeyboardFocused, $"Focus starts in Alpha's toolbar ({Focused()}).");
            commands.Get("session.next").Execute();
            Idle(window);
            Require(ReferenceEquals(strip.SelectedItem, bravo.Container) && bravo.Container.IsKeyboardFocused,
                $"Ctrl+Tab from a tab's toolbar leaves focus on the tab it selects ({Focused()}).");
            commands.Get("session.previous").Execute();
            Idle(window);
            Require(ReferenceEquals(strip.SelectedItem, alpha.Container) && alpha.Container.IsKeyboardFocused,
                $"Ctrl+Shift+Tab leaves focus on the tab it selects ({Focused()}).");
            commands.Get("session.goto.3").Execute();
            Idle(window);
            Require(ReferenceEquals(strip.SelectedItem, charlie.Container) && charlie.Container.IsKeyboardFocused,
                $"Ctrl+3 leaves focus on the tab it selects ({Focused()}).");

            var search = (UIElement)window.FindName("SearchBox");
            search.Focus();
            Idle(window);
            commands.Get("session.next").Execute();
            Idle(window);
            Require(ReferenceEquals(strip.SelectedItem, alpha.Container) && search.IsKeyboardFocused,
                $"Ctrl+Tab with focus outside the tabs leaves it there ({Focused()}).");

            // A left click released on Bravo's tab (Bravo isn't connected), after WPF moved focus into its toolbar; one released
            // in its session view, which routes through the tab too, isn't a click on the tab.
            strip.SelectedItem = bravo.Container;
            Idle(window);
            var bravoView = (SessionView)bravo.Container.Content;
            void LeftUp(UIElement from) => from.RaiseEvent(
                new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseUpEvent });
            bravoView.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            Idle(window);
            Require(bravoView.IsKeyboardFocusWithin, $"Focus starts in Bravo's toolbar ({Focused()}).");
            LeftUp(bravoView.StatusTextBlock);
            Idle(window);
            Require(bravoView.IsKeyboardFocusWithin && !bravo.Container.IsKeyboardFocused,
                $"A click released in the session view leaves focus where it was ({Focused()}).");
            LeftUp(((Panel)bravo.Container.Header).Children.OfType<TabName>().Single());
            Idle(window);
            Require(bravo.Session.Snapshot.State != RdpSessionState.Connected && bravo.Container.IsKeyboardFocused,
                $"A click on a tab that isn't connected leaves focus on the tab ({bravo.Session.Snapshot.State}, {Focused()}).");

            // B12 drag of a tab that isn't selected: the press selects Charlie and WPF moves focus to its toolbar's first button;
            // the drag swallows the release a click ends with, so the end of the drag must put focus where a click would
            // (Charlie isn't connected: on its tab).
            bravoView.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            Idle(window);
            var charlieHeader = ((Panel)charlie.Container.Header).Children.OfType<TabName>().Single();
            foreach (var routed in new[] { UIElement.PreviewMouseDownEvent, UIElement.MouseDownEvent })
            {
                charlieHeader.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = routed });
            }
            Idle(window);
            var charlieView = (SessionView)charlie.Container.Content;
            Require(ReferenceEquals(strip.SelectedItem, charlie.Container) && charlieView.IsKeyboardFocusWithin,
                $"The press selects Charlie and WPF puts focus in its toolbar, as before a drag ({Focused()}).");
            var endDrag = typeof(MainWindow).GetMethod("EndTabDrag", NonPublicInstance);
            Require(endDrag is not null, "The tab drag has an end step that places focus.");
            endDrag!.Invoke(window, [charlie]);
            Idle(window);
            Require(charlie.Container.IsKeyboardFocused,
                $"After dragging a tab that wasn't selected, focus is where a click puts it, never its toolbar ({Focused()}).");

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            foreach (var tab in window.Tabs.ToArray()) close.Invoke(window, [tab, false]);
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static IEnumerable<string> SeparateTexts(object? node) => node switch
    {
        TextBlock text => [text.Text, AutomationProperties.GetName(text)],
        DependencyObject parent => LogicalTreeHelper.GetChildren(parent).Cast<object>().SelectMany(SeparateTexts)
            .Append(AutomationProperties.GetName(parent)),
        string value => [value],
        _ => []
    };

    /// <summary>A Quick Connect session's address is private: the status bar and the close question use its label.</summary>
    public static void QuickConnectPrivacy()
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-quick-privacy-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            // A documentation address (RFC 5737): nothing answers, so the attempt stays active while the check runs.
            const string address = "192.0.2.77";
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint(address, 3389, "")]);
            Idle(window);
            var tab = window.Tabs.Single();
            ((TabControl)window.FindName("WorkspaceTabs")).SelectedItem = tab.Container;
            typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [tab, tab.Session.Snapshot]);
            var status = ((TextBlock)window.FindName("StatusText")).Text;
            Require(status.Contains("Private Quick Connect", StringComparison.Ordinal) && !status.Contains(address, StringComparison.Ordinal),
                $"The status bar names a Quick Connect session by its private label ({status}).");
            Require(tab.Session.HasActiveSession, "The attempt is still active.");

            // Changing to its tab, a failure while another tab is shown and closing name it the same way.
            void Private(string what)
            {
                var text = ((TextBlock)window.FindName("StatusText")).Text;
                Require(text.Contains("Private Quick Connect", StringComparison.Ordinal) && !text.Contains(address, StringComparison.Ordinal),
                    $"{what} doesn't show its address ({text}).");
            }
            var workspace = (TabControl)window.FindName("WorkspaceTabs");
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint(address, 3390, "")]);
            Idle(window);
            var other = window.Tabs.Single(item => item != tab);
            workspace.SelectedItem = other.Container;
            Idle(window);
            workspace.SelectedItem = tab.Container;
            Idle(window);
            Private("Changing to its tab");
            typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window,
                [other, other.Session.Snapshot with { State = RdpSessionState.Failed, Message = $"{address} didn't answer." }]);
            Private("A failure in another tab");
            typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(window, [other, false]);
            Private("Closing it");
            var asked = "";
            DisplayPreferenceChecks.Modal<ChoiceDialog>(window,
                () => typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(window, [tab, true]),
                dialog =>
                {
                    asked = string.Join(" | ", SeparateTexts(dialog.Content));
                    dialog.Close();
                });
            Require(asked.Contains("Private Quick Connect", StringComparison.Ordinal) && !asked.Contains(address, StringComparison.Ordinal),
                $"The question before closing it doesn't show its address ({asked}).");
        }
        finally
        {
            foreach (var tab in window.Tabs.ToArray()) typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(window, [tab, false]);
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// B16: Move to new window and Move back to tabs (Go to and the tab menu) move a session's whole view, Production label
    /// and toolbar included, into a window of its own and back, with the same session and control. The window is named
    /// after the tab's label, the tab keeps its place with a placeholder, closing the window closes the tab (not connected
    /// here, so without asking) and its window, and closing RDPlex closes any window still open.
    /// </summary>
    public static void SeparateWindow()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-separate-window-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save(new[] { "Alpha", "Bravo", "Charlie" }.Select(name => new ConnectionProfile
            { Name = name, Host = "127.0.0.1", Port = port, Environment = name == "Alpha" ? "Production" : null }).ToArray());
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowActivated = false, ShowInTaskbar = false, ProductionPrompt = _ => true };
        window.Show();
        SessionWindow? left = null;
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!;
            foreach (var profile in window.Profiles.OrderBy(item => item.Name).ToArray()) open.Invoke(window, [profile]);
            var strip = (TabControl)window.FindName("WorkspaceTabs");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var (alpha, bravo, charlie) = (window.Tabs[0], window.Tabs[1], window.Tabs[2]);
            var view = alpha.View!;
            var control = alpha.Session;
            strip.SelectedItem = alpha.Container;
            Idle(window);
            Require(commands.Get("session.newwindow").CanExecute() && !commands.Get("session.backtotabs").CanExecute(),
                "In its tab, a session can move to a new window, not back to tabs.");

            commands.Get("session.newwindow").Execute();
            Idle(window);
            var separate = alpha.SeparateWindow;
            Require(separate is { IsVisible: true } && ReferenceEquals(Window.GetWindow(view), separate) && separate.Title == "Alpha - RDPlex",
                $"Go to's Move to new window shows the view in a window named after the tab ({separate?.Title}).");
            Idle(separate!);
            Require(!ReferenceEquals(alpha.Container.Content, view) && window.Tabs.IndexOf(alpha) == 0 && ReferenceEquals(alpha.Session, control) &&
                    view.EnvironmentBadge.IsVisible && view.ProductionStripe.IsVisible && view.MoveBackButton.IsVisible && view.MoreButton.IsVisible,
                "The tab keeps its place with a placeholder, the session is the same, and the window shows the Production label, " +
                "the toolbar and Move back to tabs.");
            Require(!commands.Get("session.newwindow").CanExecute() && commands.Get("session.backtotabs").CanExecute(),
                "In its own window, a session can move back to tabs.");
            var menu = alpha.Container.ContextMenu!;
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            var visible = menu.Items.OfType<MenuItem>().Where(item => item.Visibility == Visibility.Visible).Select(AccessText).ToList();
            Require(visible.Contains("Move back to tabs") && !visible.Contains("Move to new window"),
                $"The tab menu offers Move back to tabs ({string.Join(", ", visible)}).");

            menu.Items.OfType<MenuItem>().Single(item => AccessText(item) == "Move back to tabs")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Idle(window);
            Require(alpha.SeparateWindow is null && !separate!.IsVisible && ReferenceEquals(alpha.Container.Content, view) &&
                    ReferenceEquals(strip.SelectedItem, alpha.Container) && !view.MoveBackButton.IsVisible && ReferenceEquals(alpha.Session, control),
                "The tab menu's Move back to tabs puts the view back in its selected tab and closes the window.");

            strip.SelectedItem = bravo.Container;
            Idle(window);
            menu = bravo.Container.ContextMenu!;
            menu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent, menu));
            menu.Items.OfType<MenuItem>().Single(item => AccessText(item) == "Move to new window").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Idle(window);
            Require(bravo.SeparateWindow is { IsVisible: true }, "The tab menu's Move to new window works too.");
            var bravoWindow = bravo.SeparateWindow!;
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (bravo.Session.HasActiveSession && DateTime.UtcNow < deadline) Idle(window);
            Require(!bravo.Session.HasActiveSession, "Bravo's connection attempt ends (nothing listens on its port).");
            bravoWindow.Close();
            Idle(window);
            Idle(window);
            Require(!window.Tabs.Contains(bravo) && !bravoWindow.IsVisible && !strip.Items.Contains(bravo.Container),
                "Closing a session's own window closes its tab, as the tab's Close does.");

            strip.SelectedItem = charlie.Container;
            commands.Get("session.newwindow").Execute();
            Idle(window);
            left = charlie.SeparateWindow;

            // A Quick Connect session's window, title, placeholder and status never show its address.
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            Idle(window);
            var quick = window.Tabs.Last();
            strip.SelectedItem = quick.Container;
            Idle(window);
            commands.Get("session.newwindow").Execute();
            Idle(window);
            var quickWindow = quick.SeparateWindow;
            var shown = SeparateTexts(quick.Container.Content).Append(((TextBlock)window.FindName("StatusText")).Text).ToList();
            Require(quickWindow is { Title: "Private Quick Connect 1 - RDPlex" } && !AutomationProperties.GetName(quickWindow).Contains("127.0.0.1") &&
                    shown.Any(text => text.Contains("Private Quick Connect 1")) && !shown.Any(text => text.Contains("127.0.0.1")),
                $"A Quick Connect session's window and placeholder use its private label ({quickWindow?.Title}; {string.Join(" | ", shown)}).");
            // Nor do the names of what is on its page and in its toolbar; the three on the page say whose they are.
            var quickView = quick.View!;
            var names = HomeChecks.Descendants<System.Windows.Controls.Control>(quickView).Select(AutomationProperties.GetName).ToList();
            var page = new[] { quickView.PanelPrimaryButton, quickView.PanelCloseButton, quickView.PanelCancelButton }.Select(AutomationProperties.GetName).ToList();
            Require(page.All(name => name.Contains("Private Quick Connect 1")) && !names.Concat(page).Any(name => name.Contains("127.0.0.1")),
                $"The controls of a Quick Connect session use its private label ({string.Join(" | ", page.Concat(names.Where(name => name.Contains("127.0.0.1"))))}).");
            deadline = DateTime.UtcNow.AddSeconds(20);
            while (window.Tabs.Any(tab => tab.Session.HasActiveSession) && DateTime.UtcNow < deadline) Idle(window);
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Require(left is { IsVisible: false } && quickWindow is { IsVisible: false }, "Closing RDPlex closes the session windows still open.");
        }
        finally
        {
            window.Close();
            left?.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    // The tabs' names in Tabs order, which must also be the strip's order.
    private static string Order(MainWindow window, TabControl strip)
    {
        var tabs = string.Join(" ", window.Tabs.Select(tab => tab.Identity.Name));
        var items = string.Join(" ", strip.Items.OfType<TabItem>().Select(item => item.Tag).OfType<WorkspaceTab>().Select(tab => tab.Identity.Name));
        return tabs == items ? tabs : $"{tabs} (strip: {items})";
    }

    // The session control's window, its WinForms parent's window and the WPF host's window.
    private static (IntPtr Control, IntPtr Parent, IntPtr Host) Windows(WorkspaceTab tab) =>
        (tab.Session.IsHandleCreated ? tab.Session.Handle : IntPtr.Zero,
         tab.Session.Parent is { IsHandleCreated: true } parent ? parent.Handle : IntPtr.Zero,
         tab.Host?.Handle ?? IntPtr.Zero);

    private static DataObject TabData(WorkspaceTab tab) => new("RDCM.WorkspaceTab", tab);

    // A drag event raised on the tab's header (or another element), as WPF raises it during a real drag.
    private static DragEventArgs Drag(object target, IDataObject data, RoutedEvent routedEvent)
    {
        var element = target is WorkspaceTab tab ? tab.Container : (UIElement)target;
        var args = RdpImportChecks.DragArgs(element, data, routedEvent);
        element.RaiseEvent(args);
        return args;
    }

    // WPF raises PreviewMouseLeftButtonDown on each element as PreviewMouseDown tunnels down, so a press starts there.
    private static void Press(UIElement element) => element.RaiseEvent(
        new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static string AccessText(MenuItem item) => (item.Header as string ?? "").Replace("_", "", StringComparison.Ordinal);

    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Tab order check failed: {message}");
    }
}
