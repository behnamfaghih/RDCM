using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// A4: connect to every selected connection or to a whole group at once, asking first above ten new tabs. Synthetic
/// profiles in a temporary folder, aimed at a reserved loopback port that never answers.
/// </summary>
internal static class BulkConnectChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Pure()
    {
        Require(!ProfileSelection.NeedsBulkConfirmation(ProfileSelection.BulkConnectLimit) &&
                ProfileSelection.NeedsBulkConfirmation(ProfileSelection.BulkConnectLimit + 1) &&
                ProfileSelection.BulkConnectLimit == 10,
            "Ten new tabs open without asking; eleven ask first.");
        var summaries = new[]
        {
            ProfileSelection.BulkConnectSummary("2 selected connections", opened: 2, alreadyOpen: 0, notConnected: 0),
            ProfileSelection.BulkConnectSummary("the Lab group", opened: 1, alreadyOpen: 2, notConnected: 1),
            ProfileSelection.BulkConnectSummary("2 selected connections", opened: 0, alreadyOpen: 2, notConnected: 0)
        };
        Require(summaries.SequenceEqual([
                "Opened 2 tabs for 2 selected connections.",
                "Opened 1 tab for the Lab group, 2 already open, 1 not connected.",
                "No new tabs for 2 selected connections, 2 already open."]),
            $"The status bar says what happened ({string.Join(" | ", summaries)}).");
    }

    public static void Desktop()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-a4-desktop-");
        ConnectionProfile Profile(string name, string group, string? environment = null) =>
            new() { Name = name, Host = "127.0.0.1", Port = port, Group = group, Environment = environment };
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([
            // RDCM sorts connections by group and name as it loads them, so this order on disk doesn't matter; the
            // Aardvark case below is the one where the list's order and Profiles differ.
            Profile("Lab one", "Lab"), Profile("Web 2", "Lab/Web"), Profile("Web 1", "Lab/Web"),
            Profile("Prod DB", "Lab/Db", "Production"),
            .. Enumerable.Range(1, 12).Select(index => Profile($"Bulk {index:00}", "Bulk"))]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false };
        window.Show();
        window.ShowConnections(home: false);
        var asked = new List<int>();
        var declined = new List<string>();
        window.ProductionPrompt = profile => { declined.Add(profile.Name); return false; };
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var status = (TextBlock)window.FindName("StatusText");
            var tabs = (TabControl)window.FindName("WorkspaceTabs");
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            ConnectionProfile Named(string name) => window.Profiles.Single(profile => profile.Name == name);
            WorkspaceTab? TabOf(string name) => window.Tabs.SingleOrDefault(tab => tab.Identity.ProfileId == Named(name).Id);
            void Select(params string[] names)
            {
                list.SelectedItems.Clear();
                foreach (var name in names) list.SelectedItems.Add(Named(name));
                Idle(window);
            }

            // Two selected: Enter still connects nothing and names the shortcut that does.
            Select("Web 1", "Web 2");
            list.ScrollIntoView(Named("Web 1")); // the list virtualises: at 175 % the row can start off screen
            Idle(window);
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(Named("Web 1"));
            row.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(row)!, Environment.TickCount, Key.Enter)
                { RoutedEvent = Keyboard.KeyDownEvent });
            Idle(window);
            Require(window.Tabs.Count == 0 && status.Text.StartsWith("2 connections are selected.", StringComparison.Ordinal) &&
                    status.Text.Contains("Ctrl+Shift+Enter", StringComparison.Ordinal),
                $"Enter with two selected opens nothing and names Ctrl+Shift+Enter ({status.Text}).");

            var command = registry.Get("connection.connectselected");
            Require(command is { MultiSelection: MultiSelectionBehaviour.AllSelected, ShowInPalette: true } &&
                    command.DisplayShortcut == "Ctrl+Shift+Enter" && command.CanExecute() &&
                    ReferenceEquals(registry.FindByShortcut(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift, inTextInput: false), command),
                $"Connect to selected connections is a command on Ctrl+Shift+Enter ({command.DisplayShortcut}).");
            var menuItem = (MenuItem)window.FindName("ConnectSelectedMenuItem");
            Require(menuItem.IsEnabled && AutomationProperties.GetName(menuItem) == "Connect to all 2 selected connections" &&
                    Equals(menuItem.Header, "Connect to all 2 selected") &&
                    menuItem.InputGestureText == "Ctrl+Shift+Enter",
                $"The list's menu offers it for the selection ({AutomationProperties.GetName(menuItem)}).");

            // The shown session's own line follows, on a busy computer before this one is read.
            var said = new List<string>();
            var changes = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            void Hear(object? sender, EventArgs e) => said.Add(status.Text);
            changes.AddValueChanged(status, Hear);
            command.Execute();
            Idle(window);
            Require(window.Tabs.Count == 2 && TabOf("Web 1") is { } web1 && ReferenceEquals(tabs.SelectedItem, web1.Container) &&
                    said.Contains("Opened 2 tabs for 2 selected connections."),
                $"Both open, the first in the list is shown ({window.Tabs.Count} tabs; {status.Text}).");
            Require(TabOf("Web 2") is { Snapshot.State: not RdpSessionState.Created } web2,
                $"The tab that isn't shown starts its connection too ({TabOf("Web 2")?.Snapshot?.State}).");
            said.Clear();
            command.Execute();
            Idle(window);
            Require(window.Tabs.Count == 2 && said.Contains("No new tabs for 2 selected connections, 2 already open."),
                $"Open connections aren't opened again ({string.Join(" | ", said)}).");

            // One selected: the menu item for several is unavailable.
            Select("Web 1");
            Require(!menuItem.IsEnabled, "With one selected, Connect (Enter) is the way, not the item for several.");

            // A group header's menu: the group's connections, subgroups included, each Production one still asked about.
            // From the keyboard: Shift+F10 or the Menu key on the focused header opens it below the header.
            var header = GroupHeader(list, "Lab");
            header.Focus();
            Idle(window);
            Require(header.IsKeyboardFocused && RaiseContextMenu(header, keyboard: true) &&
                    header.ContextMenu is { IsOpen: true, Placement: PlacementMode.Bottom } groupMenu &&
                    groupMenu.Items.OfType<MenuItem>().Single() is { Header: "Connect to all in group" } connectGroup &&
                    AutomationProperties.GetName(connectGroup) == "Connect to all 4 connections in the Lab group",
                $"The focused Lab header's menu connects to its 4 connections ({AutomationProperties.GetName(header.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault() ?? new MenuItem())}).");
            header.ContextMenu!.IsOpen = false;
            Idle(window);

            // By mouse, with focus in another session's tab.
            var web1Tab = TabOf("Web 1")!;
            tabs.SelectedItem = web1Tab.Container;
            web1Tab.Container.Focus();
            Idle(window);
            window.BulkConnectPrompt = count => { asked.Add(count); return true; };
            Require(RaiseContextMenu(header, keyboard: false) && header.ContextMenu is { IsOpen: true, Placement: PlacementMode.MousePoint },
                "A right-click on the header opens the group menu at the pointer.");
            var item = header.ContextMenu!.Items.OfType<MenuItem>().Single();
            said.Clear();
            ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
            Idle(window);
            Require(asked.Count == 0 && declined.SequenceEqual(new[] { "Prod DB" }) && window.Tabs.Count == 3 &&
                    TabOf("Lab one") is { } labOne && ReferenceEquals(tabs.SelectedItem, labOne.Container) && TabOf("Prod DB") is null &&
                    said.Contains("Opened 1 tab for the Lab group, 2 already open, 1 not connected.") && header.ContextMenu!.IsOpen == false,
                $"The group opens what isn't open, asks about Production, and shows its first ({string.Join(" | ", said)}; asked {asked.Count}; " +
                $"shown {window.Tabs.FirstOrDefault(tab => ReferenceEquals(tabs.SelectedItem, tab.Container))?.Identity.Name}).");
            Require(!RaiseContextMenu(row, keyboard: false),
                "A connection row keeps the connection menu: the group menu is only on headers.");

            // More than ten new tabs asks once; cancel opens nothing. Already open ones don't count.
            window.BulkConnectPrompt = count => { asked.Add(count); return false; };
            Select([.. Enumerable.Range(1, 11).Select(index => $"Bulk {index:00}"), "Web 1"]);
            said.Clear();
            command.Execute();
            Idle(window);
            Require(asked.SequenceEqual(new[] { 11 }) && window.Tabs.Count == 3 && said.Contains("Didn't connect to 12 selected connections."),
                $"Eleven new tabs ask once, cancelling opens none ({string.Join(",", asked)}; {string.Join(" | ", said)}).");

            // A connection added while RDCM runs is last in Profiles but listed in its group: the list's order wins.
            window.Profiles.Add(Profile("Aardvark", "Bulk"));
            Idle(window);
            Select("Web 1", "Aardvark");
            said.Clear();
            command.Execute();
            Idle(window);
            changes.RemoveValueChanged(status, Hear);
            Require(TabOf("Aardvark") is { } aardvark && ReferenceEquals(tabs.SelectedItem, aardvark.Container) &&
                    said.Contains("Opened 1 tab for 2 selected connections, 1 already open."),
                $"The top selected row in the list is shown first ({string.Join(" | ", said)}).");

            // The confirmation itself: Cancel is the default, so Enter or Esc never opens the tabs.
            var dialog = MainWindow.CreateBulkConnectDialog(11, "12 selected connections");
            dialog.ShowActivated = false;
            dialog.Show();
            try
            {
                Idle(dialog);
                var buttons = Descendants<Button>(dialog).ToList();
                Require(dialog.Title == "Open 11 tabs?" &&
                        buttons.Single(button => button.IsDefault) is { IsCancel: true, Content: "Cancel" } &&
                        buttons.Any(button => Equals(button.Content, "Open 11 tabs") &&
                            AutomationProperties.GetName(button) == "Open 11 new tabs") &&
                        AccessibilityAuditChecks.Audit(dialog) is { Length: 0 },
                    $"The confirmation names the count and defaults to Cancel ({dialog.Title}).");
            }
            finally
            {
                dialog.Close();
            }

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            foreach (var open in window.Tabs.ToArray()) close.Invoke(window, [open, false]);
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
        Demo();
    }

    /// <summary>The demo shows one simulated session window for the whole set, not one modal window after another.</summary>
    private static void Demo()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a4-demo-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([new ConnectionProfile { Name = "Demo one", Host = "demo-one.example.test" },
            new ConnectionProfile { Name = "Demo two", Host = "demo-two.example.test" }]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false, IsDemo = true };
        window.Show();
        var previews = 0;
        var closer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.ApplicationIdle, (_, _) =>
        {
            foreach (var owned in window.OwnedWindows.Cast<Window>().ToList())
            {
                previews++;
                owned.Close();
            }
        }, window.Dispatcher);
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            list.SelectAll();
            Idle(window);
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            registry.Get("connection.connectselected").Execute();
            Idle(window);
            Require(previews == 1 && window.Tabs.Count == 0, $"The demo shows one simulated session for two connections ({previews}).");
        }
        finally
        {
            closer.Stop();
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Raises ContextMenuOpening as a right-click or Shift+F10 would; true when RDCM handled it.</summary>
    private static bool RaiseContextMenu(FrameworkElement target, bool keyboard)
    {
        var constructor = typeof(ContextMenuEventArgs).GetConstructors(NonPublicInstance)
            .Single(candidate => candidate.GetParameters().Length == 4);
        var args = (ContextMenuEventArgs)constructor.Invoke([target, true, keyboard ? -1.0 : 4.0, keyboard ? -1.0 : 4.0]);
        target.RaiseEvent(args);
        Idle(target);
        return args.Handled;
    }

    private static ToggleButton GroupHeader(ListBox list, string name) =>
        Descendants<ToggleButton>(list).Single(toggle =>
            toggle.TemplatedParent is Expander { DataContext: CollectionViewGroup { Name: string group } } && group == name);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Bulk connect check failed: {message}");
    }
}
