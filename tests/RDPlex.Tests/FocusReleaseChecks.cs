using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B4 keyboard focus release (TD-06), checked with scripted fakes and synthetic tabs only. Nothing here connects, sends
/// keys to Windows, reads user data or creates a Remote Desktop control. The control's real direction values and the
/// Narrator announcement still need a real session.
/// </summary>
internal static class FocusReleaseChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void RunAll(Action<string, Action> run)
    {
        run("focus release: the sink forwards OnFocusReleased (DISPID 23, one int) without the connection lifecycle and contains any failure",
            Sink);
        run("focus release: -1 goes to the connection list, +1 to the session tab, any other value safely to the session tab",
            Directions);
        run("focus release: only the selected tab's current, connected, windowed control moves focus, with RDPlex active and nothing modal",
            Conditions);
        run("focus release: the session tab's screen reader name follows its identity and current status",
            EnvironmentLabelChecks.DesktopResult(TabAutomationName));
    }

    internal static void TabAutomationName()
    {
        var identity = new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Alpha", "alpha.example.invalid", 3390, "", "");
        var tab = new WorkspaceTab(identity, null!) { Container = new TabItem() };
        var expected = $"Alpha session tab, {identity.Address}, Connecting...";
        Require(WorkspaceTab.AutomationName(identity, tab.Status) == expected, "The tab name lists the session name, address and status.");
        tab.Status = "Connected";
        Require(AutomationProperties.GetName(tab.Container) == $"Alpha session tab, {identity.Address}, Connected",
            "A status change updates the tab's screen reader name.");
        tab.UpdateIdentity(identity with { Name = "Beta" });
        Require(AutomationProperties.GetName(tab.Container) == $"Beta session tab, {identity.Address}, Connected",
            "An identity change keeps the current status in the tab's screen reader name.");
        tab.UpdateIdentity(identity with { Name = "Beta", Environment = "Production" });
        Require(AutomationProperties.GetName(tab.Container) == $"Beta session tab, Production environment, {identity.Address}, Connected",
            "Adding a Production label updates the accessible name without losing the current status.");
        tab.Status = "Disconnected";
        Require(AutomationProperties.GetName(tab.Container) == $"Beta session tab, Production environment, {identity.Address}, Disconnected",
            "A status change retains the Production label.");
    }

    private static void Sink()
    {
        var directions = new List<int>();
        var sink = new RdpClientEventSink(_ => throw new InvalidOperationException("Not dispatched to the controller."), _ => true,
            focusReleased: directions.Add);
        sink.OnFocusReleased(-1);
        sink.OnFocusReleased(1);
        sink.OnFocusReleased(0);
        Require(directions.SequenceEqual([-1, 1, 0]), "The sink forwards every direction value as received.");
        new RdpClientEventSink(_ => { }, _ => true).OnFocusReleased(1);

        // Nothing may cross back into COM: a failing receiver, even an out-of-memory one, is contained at the sink.
        foreach (var failure in new Exception[]
                 {
                     new InvalidOperationException("simulated"), new COMException("simulated"), new OutOfMemoryException("simulated")
                 })
        {
            new RdpClientEventSink(_ => { }, _ => true, focusReleased: _ => throw failure).OnFocusReleased(1);
        }

        var method = typeof(IMsTscAxEvents).GetMethod(nameof(IMsTscAxEvents.OnFocusReleased))!;
        Require(method.GetCustomAttribute<DispIdAttribute>()?.Value == 23 && method.ReturnType == typeof(void) &&
                method.GetParameters() is [{ ParameterType: var type }] && type == typeof(int),
            "OnFocusReleased matches the installed type library: DISPID 23 with one int.");
    }

    private static void Directions()
    {
        Require(SessionFocusRelease.TargetFor(-1) == FocusReleaseTarget.ConnectionList && SessionFocusRelease.IsKnownDirection(-1),
            "-1 (provisionally Ctrl+Alt+Left) goes to the connection list.");
        Require(SessionFocusRelease.TargetFor(1) == FocusReleaseTarget.SessionTab && SessionFocusRelease.IsKnownDirection(1),
            "+1 (provisionally Ctrl+Alt+Right) goes to the session tab.");
        foreach (var value in new[] { 0, 2, -2, int.MinValue, int.MaxValue })
        {
            Require(SessionFocusRelease.TargetFor(value) == FocusReleaseTarget.SessionTab && !SessionFocusRelease.IsKnownDirection(value),
                $"An unexpected direction ({value}) goes to the session tab and is reported as not recognised.");
        }
        Require(SessionFocusRelease.LeftKeys == "Ctrl+Alt+Left" && SessionFocusRelease.RightKeys == "Ctrl+Alt+Right", "The documented keys.");
    }

    private static void Conditions()
    {
        var source = new FakeSource(Identity("Conditions")) { ControlGeneration = 2 };
        string? Reason(int generation = 2, IFocusReleaseSource? from = null, bool open = true, bool selected = true, bool closing = false,
            bool active = true, bool modal = false) =>
            SessionFocusRelease.IgnoreReason(generation, from ?? source, open, selected, closing, active, modal);

        Require(Reason() is null, "The selected tab's current, connected, windowed control moves focus.");
        Require(Reason(generation: 1) is not null && Reason(generation: 3) is not null, "Another generation's event is ignored.");
        Require(Reason(open: false) is not null, "A closed tab's late event is ignored.");
        Require(Reason(selected: false) is not null, "A hidden tab never takes focus.");
        Require(Reason(closing: true) is not null, "A closing tab or window never takes focus.");
        Require(Reason(active: false) is not null, "An inactive RDPlex never takes focus.");
        Require(Reason(modal: true) is not null, "An open RDPlex dialog keeps focus.");
        foreach (var state in Enum.GetValues<RdpSessionState>().Where(state => state != RdpSessionState.Connected))
        {
            source.State = state;
            Require(Reason() is not null, $"A session that is {state} keeps focus where it is.");
        }
        source.State = RdpSessionState.Connected;
        source.NativeDialogOpen = true;
        Require(Reason() is not null, "The control's sign-in dialog keeps focus.");
        source.NativeDialogOpen = false;
        source.FullScreen = true;
        Require(Reason() is not null, "Full screen is left with Ctrl+Alt+Break, not by focus release.");
        source.FullScreen = false;
        source.Disposed = true;
        Require(Reason() is not null, "A disposed control's late event is ignored.");
        source.Disposed = false;
        Require(SessionFocusRelease.IgnoreReason(2, null, true, true, false, true, false) is not null, "A tab without a control is ignored.");
        Require(Reason() is null, "The same conditions move focus again.");
    }

    /// <summary>
    /// The delivery step in a real MainWindow with synthetic tabs (the SessionPaletteChecks pattern): both directions, the
    /// collapsed and empty sidebar, hidden and closing tabs, replacement, reconnect, dialogs, an inactive window, the F1
    /// reference, and the existing session input paths. Stores live in a temporary folder.
    /// </summary>
    public static void Desktop()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-focusrelease-");
        var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
        store.Save([Profile("Focus profile 01"), Profile("Focus profile 02")]);
        var preferences = new AppSettingsStore(Path.Combine(directory.FullName, "settings.json"));
        preferences.Save(new() { Appearance = "Light" });
        var owner = new MainWindow(store, preferences) { ShowInTaskbar = false };
        var tabs = (TabControl)owner.FindName("WorkspaceTabs");
        var list = (ListBox)owner.FindName("ConnectionsList");
        var search = (TextBox)owner.FindName("SearchBox");
        var sidebar = (FrameworkElement)owner.FindName("ProfileSidebar");
        Window? other = null;
        try
        {
            owner.Show();
            var (first, firstSource) = AddTab(owner, tabs, "Focus A");
            var (second, secondSource) = AddTab(owner, tabs, "Focus B");
            tabs.SelectedItem = first.Container;
            owner.Activate();
            Idle(owner);
            Require(owner.IsActive && list.Items.Count == 2, "The test window is active with two connections (leave the desktop alone).");

            // Right: the session's tab, announced by its name.
            Start(search);
            Release(owner, first, 1, 1);
            Require(first.Container.IsKeyboardFocused && Announced(first.Container) == "Focus A session tab",
                "Ctrl+Alt+Right focuses the session tab, which Narrator reads by its name.");

            // Left: the selected connection row, or the first row when none is selected.
            list.SelectedItem = null;
            Release(owner, first, 1, -1);
            Require(ReferenceEquals(list.SelectedItem, list.Items[0]) && FocusedRowHolds(list.Items[0]),
                "Ctrl+Alt+Left focuses the first connection when none is selected.");
            list.SelectedItem = list.Items[1];
            Start(first.Container);
            Release(owner, first, 1, -1);
            Require(FocusedRowHolds(list.Items[1]) &&
                    Announced((UIElement)Keyboard.FocusedElement) == ((ConnectionProfile)list.Items[1]).Name,
                "Ctrl+Alt+Left focuses the selected connection, which Narrator reads by its name.");

            // A collapsed sidebar opens; an empty list falls back to the search box.
            Invoke(owner, "SetSidebarCollapsed", true);
            Idle(owner);
            Require(sidebar.Visibility != Visibility.Visible, "The sidebar is collapsed.");
            Start(first.Container);
            Release(owner, first, 1, -1);
            Require(sidebar.Visibility == Visibility.Visible && FocusedRowHolds(list.Items[1]), "A collapsed sidebar opens on the selected connection.");
            search.Text = "zz-no-such-focus-connection";
            Idle(owner);
            Require(list.Items.Count == 0, "The search leaves no connection.");
            Start(first.Container);
            Release(owner, first, 1, -1);
            Require(search.IsKeyboardFocused, "With no connection listed, Ctrl+Alt+Left goes to the search box.");
            search.Text = "";
            Idle(owner);

            // Unexpected direction values go to the session tab.
            Start(search);
            Release(owner, first, 1, 0);
            Require(first.Container.IsKeyboardFocused, "An unexpected direction value goes to the session tab.");

            // Nothing moves focus for a hidden tab, a released or replaced control, or while not connected and windowed.
            void Unchanged(WorkspaceTab tab, int generation, int direction, string message)
            {
                Start(search);
                var selected = tabs.SelectedItem;
                Release(owner, tab, generation, direction);
                Require(search.IsKeyboardFocused && ReferenceEquals(tabs.SelectedItem, selected), message);
            }

            Unchanged(second, 1, 1, "A hidden tab's release never selects or focuses it.");
            firstSource.ControlGeneration = 2;
            Unchanged(first, 1, 1, "A released generation's late event is ignored after replacement.");
            Release(owner, first, 2, 1);
            Require(first.Container.IsKeyboardFocused, "The replacement control's release works.");
            firstSource.State = RdpSessionState.Connecting;
            Unchanged(first, 2, 1, "A release delivered while reconnecting is ignored.");
            firstSource.State = RdpSessionState.Connected;
            firstSource.ControlGeneration = 3;
            Unchanged(first, 2, -1, "A release from before the reconnect is ignored.");
            Start(search);
            Release(owner, first, 3, 1);
            Require(first.Container.IsKeyboardFocused, "After the reconnect, the session's release works.");

            firstSource.NativeDialogOpen = true;
            Unchanged(first, 3, 1, "The control's sign-in dialog keeps focus.");
            firstSource.NativeDialogOpen = false;
            firstSource.FullScreen = true;
            Unchanged(first, 3, 1, "A full-screen session doesn't move RDPlex's focus.");
            firstSource.FullScreen = false;
            first.PendingClose = true;
            Unchanged(first, 3, 1, "A tab waiting to close is ignored.");
            first.PendingClose = false;
            var closing = typeof(MainWindow).GetField("_closeAfterNativeDialogs", NonPublicInstance)!;
            closing.SetValue(owner, true);
            Unchanged(first, 3, 1, "RDPlex closing is ignored.");
            closing.SetValue(owner, false);
            ComponentDispatcher.PushModal();
            try
            {
                Unchanged(first, 3, 1, "An open RDPlex dialog keeps focus.");
            }
            finally
            {
                ComponentDispatcher.PopModal();
            }

            Start(search);
            other = new Window { Width = 220, Height = 120, ShowInTaskbar = false, Title = "Focus release check" };
            other.Show();
            other.Activate();
            Idle(other);
            if (!owner.IsActive)
            {
                Release(owner, first, 3, 1);
                Require(ReferenceEquals(FocusManager.GetFocusedElement(owner), search) && other.IsActive,
                    "An inactive RDPlex never takes focus.");
            }
            other.Close();
            other = null;
            owner.Activate();
            Idle(owner);

            // Deferred delivery: what changes between the notification and the dispatcher's delivery decides.
            Start(search);
            Release(owner, first, 3, 1, () => firstSource.ControlGeneration = 4);
            Require(search.IsKeyboardFocused, "A control replaced between the notification and its delivery moves nothing.");
            Release(owner, first, 4, -1, () => first.PendingClose = true);
            Require(search.IsKeyboardFocused, "A tab closing between the notification and its delivery moves nothing.");
            first.PendingClose = false;
            Release(owner, first, 4, 1, () => firstSource.State = RdpSessionState.Connecting);
            Require(search.IsKeyboardFocused, "A session reconnecting between the notification and its delivery moves nothing.");
            firstSource.State = RdpSessionState.Connected;
            Release(owner, first, 4, 1);
            Require(first.Container.IsKeyboardFocused, "Without a change in between, the scheduled delivery moves focus.");

            owner.Tabs.Remove(second);
            tabs.Items.Remove(second.Container);
            Invoke(owner, "UpdateWorkspace");
            Start(search);
            Release(owner, second, 1, 1);
            Require(search.IsKeyboardFocused && secondSource.ControlGeneration == 1, "A closed tab's late event is ignored.");

            // The keys are listed in F1 for reference only: RDCM routes neither, and the existing paths stay.
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
            Require(!registry.Commands.Any(command => command.Shortcut is { } shortcut && shortcut.Key is Key.Left or Key.Right &&
                    shortcut.Modifiers.HasFlag(ModifierKeys.Control) && shortcut.Modifiers.HasFlag(ModifierKeys.Alt)),
                "RDPlex never routes Ctrl+Alt+Left or Ctrl+Alt+Right itself.");
            var reference = registry.Commands.Where(command => command.ShortcutText is SessionFocusRelease.LeftKeys or SessionFocusRelease.RightKeys)
                .ToArray();
            Require(reference.Length == 2 && reference.All(command => command.Shortcut is null && !command.ShowInPalette &&
                    command.ShowInReference && command.Category == registry.Get("session.close").Category),
                "Both keys are reference-only entries with the session commands.");
            var dialog = new ShortcutReferenceDialog(registry.Commands);
            var texts = Descendants(dialog.Content as DependencyObject).OfType<TextBlock>().ToArray();
            dialog.Close();
            var names = texts.Select(text => AutomationProperties.GetName(text)).ToArray();
            Require(names.Contains("From a windowed remote desktop, move focus to the connection list: Ctrl+Alt+Left") &&
                    names.Contains("From a windowed remote desktop, move focus to the session tab: Ctrl+Alt+Right"),
                "F1 lists both keys for windowed sessions, each read as one phrase.");
            Require(texts.Any(text => text.Text.Contains("Ctrl+Alt+Left and Ctrl+Alt+Right", StringComparison.Ordinal) &&
                    text.Text.Contains("windowed", StringComparison.Ordinal) &&
                    text.Text.Contains("Release keyboard", StringComparison.Ordinal) &&
                    text.Text.Contains("in the session's toolbar", StringComparison.Ordinal)),
                "F1 explains where to find the Release keyboard fallback if the windowed shortcuts do not work.");
            var menu = (ContextMenu)Invoke(owner, "CreateSessionContextMenu", first)!;
            Require(menu.Items.OfType<MenuItem>().First().Header as string == "Focus remote desktop",
                "The tab menu still starts with Focus remote desktop.");
            var view = new SessionView();
            Require(view.FindName("AppControlsButton") is Button { ToolTip: string tip } &&
                    tip.StartsWith("Release keyboard", StringComparison.Ordinal), "The Release keyboard button stays.");
            first.Container.Content = view;
            Idle(owner);
            var button = view.AppControlsButton;
            Start(search);
            var originalTip = button.ToolTip;
            var originalSize = button.RenderSize;
            Require(UiAssist.GetIcon(button) == "\uE765" && originalSize.Width > 0, "The unfocused button shows the keyboard.");
            Invoke(owner, "FocusApplication_Click", button, new RoutedEventArgs());
            Idle(owner);
            Require(button.IsKeyboardFocused && UiAssist.GetIcon(button) == "\uE73E" &&
                    Equals(button.Background, button.FindResource("AccentButtonBackground")) &&
                    button.ToolTip is string confirmation && confirmation.Contains("RDPlex has keyboard focus", StringComparison.Ordinal) &&
                    AutomationProperties.GetHelpText(button) == confirmation && button.RenderSize == originalSize,
                "A successful focus transfer shows and describes the check mark without resizing the toolbar.");
            Start(search);
            Require(UiAssist.GetIcon(button) == "\uE765" && Equals(button.ToolTip, originalTip) &&
                    string.IsNullOrEmpty(AutomationProperties.GetHelpText(button)),
                "The keyboard button stops claiming focus as soon as focus moves elsewhere.");
        }
        finally
        {
            other?.Close();
            owner.Tabs.Clear();
            tabs.Items.Clear();
            owner.Close();
            directory.Delete(recursive: true);
        }
    }

    private static (WorkspaceTab Tab, FakeSource Source) AddTab(MainWindow owner, TabControl tabs, string name)
    {
        var identity = Identity(name);
        var source = new FakeSource(identity) { ControlGeneration = 1 };
        var tab = new WorkspaceTab(identity, null!)
        {
            Container = new TabItem { Header = name, Content = new Border() },
            Snapshot = source.Snapshot,
            // The focus-release seam: a synthetic session instead of a Remote Desktop control.
            FocusReleaseSource = source
        };
        tab.Container.Tag = tab;
        AutomationProperties.SetName(tab.Container, $"{name} session tab");
        owner.Tabs.Add(tab);
        tabs.Items.Add(tab.Container);
        Invoke(owner, "UpdateWorkspace");
        // The subscription each session tab gets when it is created.
        Invoke(owner, "WireFocusRelease", tab);
        return (tab, source);
    }

    /// <summary>
    /// The production path: the session's notification (as EmbeddedRdpControl raises it inside the native callback) reaches
    /// the tab's MainWindow subscription, which only schedules the move; <paramref name="beforeDelivery"/> runs before the
    /// dispatcher delivers it.
    /// </summary>
    private static void Release(MainWindow owner, WorkspaceTab tab, int generation, int direction, Action? beforeDelivery = null)
    {
        var focused = Keyboard.FocusedElement;
        ((FakeSource)tab.FocusReleaseSource!).Raise(generation, SessionFocusRelease.TargetFor(direction));
        Require(ReferenceEquals(Keyboard.FocusedElement, focused), "Focus moves only after the native callback has returned.");
        beforeDelivery?.Invoke();
        Idle(owner);
    }

    private static void Start(UIElement element)
    {
        element.Focus();
        Idle(element);
        Require(element.IsKeyboardFocused, "The check starts with keyboard focus in RDPlex.");
    }

    private static bool FocusedRowHolds(object item) =>
        Keyboard.FocusedElement is ListBoxItem row && ReferenceEquals(row.DataContext, item);

    private static string Announced(UIElement element) =>
        UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";

    private static IEnumerable<DependencyObject> Descendants(DependencyObject? root)
    {
        if (root is null)
        {
            yield break;
        }
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static SessionIdentity Identity(string name) =>
        new(Guid.NewGuid(), Guid.NewGuid(), name, "focus-release.example.invalid", 3389, "", "");

    private static ConnectionProfile Profile(string name) => new() { Name = name, Host = "focus-release.example.invalid" };

    private static object? Invoke(object target, string method, params object?[] arguments) =>
        target.GetType().GetMethod(method, NonPublicInstance)!.Invoke(target, arguments);

    private static void Idle(DispatcherObject element) =>
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private sealed class FakeSource(SessionIdentity identity) : IFocusReleaseSource
    {
        public int ControlGeneration { get; set; }
        public RdpSessionState State { get; set; } = RdpSessionState.Connected;
        public bool NativeDialogOpen { get; set; }
        public bool FullScreen { get; set; }
        public bool Disposed { get; set; }
        public event Action<int, FocusReleaseTarget>? FocusReleased;

        /// <summary>What EmbeddedRdpControl raises for its current generation inside the native callback.</summary>
        public void Raise(int generation, FocusReleaseTarget target) => FocusReleased?.Invoke(generation, target);

        public RdpSessionSnapshot Snapshot => new(1, State, RdpEndReason.None, "Synthetic focus-release state", null, identity, null);
        bool IFocusReleaseSource.IsNativeDialogOpen => NativeDialogOpen;
        bool IFocusReleaseSource.IsFullScreen => FullScreen;
        bool IFocusReleaseSource.IsDisposed => Disposed;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
