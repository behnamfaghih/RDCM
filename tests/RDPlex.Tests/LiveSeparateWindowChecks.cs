using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // B16 (TD-15): Go to's Move to new window and Move back to tabs, five times, the window moved to another
    // monitor where there is one (the owner PC's monitors use different scaling). Recorded: connection state and
    // OnConnected events, the control's window handle, whether a click puts the keyboard in the session, display updates
    // sent, and process handles and GDI/USER objects. The spike before the feature moved the view by hand and also closed a
    // window with the session inside (it stayed connected; TD-15). Synthetic clicks; nothing on the remote screen is read.
    // ------------------------------------------------------------------------------------------------------------

    private const int SpikeRounds = 5;
    private const int RoundFromRDPlex = 2;

    private static void SeparateWindowSpike(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var tab = lab.Connect(result);
        if (tab is null)
        {
            return;
        }
        using var observer = new RawObserver(Ocx(tab.Session)!);
        result.Note("login", WaitForLogin(observer, () => lab.LoginCount(tab) > 0));
        var window = lab.Window;
        var display = (RemoteDisplayCoordinator)typeof(EmbeddedRdpControl).GetField("_display", NonPublicInstance)!.GetValue(tab.Session)!;
        var control = tab.Session.Handle;
        var connectedEvents = observer.ConnectedEntries;
        var monitors = MonitorLayout.GetMonitors();
        var mainMonitor = monitors.OrderBy(monitor => Distance(monitor, window)).First();
        var other = monitors.FirstOrDefault(monitor => monitor != mainMonitor) ?? mainMonitor;
        result.Note("monitors", string.Join("; ", monitors.Select(monitor => $"{monitor.Bounds.Width}x{monitor.Bounds.Height} at {monitor.Dpi.Percent}%")));
        // RDPlex is the program in use from here on. Windows lets no program in the background bring its window forward, and
        // a scenario that runs alone starts there.
        var clicked = ClickSession(tab);
        result.Note("before the moves", DescribeKeyboard(window, tab.Session));
        if (!clicked)
        {
            result.Fail("the first click didn't give the session the keyboard, so the moves weren't tested");
            return;
        }
        var (handles0, gdi0, user0) = SpikeResources();
        var updates0 = display.UpdatesSent;
        var problems = new List<string>();
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;

        for (var round = 1; round <= SpikeRounds; round++)
        {
            LiveLabChecks.Enter($"b16: round {round} out", TimeSpan.FromSeconds(60));
            var target = round % 2 == 1 ? other : mainMonitor;
            // As from the tab's menu: the keyboard is in RDPlex, not in the session, when the move begins.
            if (round == RoundFromRDPlex) KeyboardTo(tab.Container!, "the tab");
            commands.Get("session.newwindow").Execute();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            if (tab.SeparateWindow is not { } separate)
            {
                problems.Add($"round {round}: Move to new window opened no window");
                break;
            }
            var separateHandle = new WindowInteropHelper(separate).Handle;
            SetWindowPos(separateHandle, IntPtr.Zero, target.WorkArea.Left + 40, target.WorkArea.Top + 40,
                Math.Min(1200, target.WorkArea.Width - 80), Math.Min(800, target.WorkArea.Height - 80), 0x0014); // NOZORDER | NOACTIVATE
            LiveLabChecks.Pump(TimeSpan.FromSeconds(4));
            var keyboardOnMove = SessionHasKeyboard(tab.Session);
            var keyboard = ClickSession(tab);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(separate).PixelsPerDip * 100;
            var outState = $"{tab.Session.Snapshot.State}, same control {tab.Session.Handle == control}, in the separate window " +
                           $"{Win.IsInside(separateHandle, tab.Session.Handle)}, keyboard after the move {keyboardOnMove}, after a click {keyboard}, window at {dpi:0}%, " +
                           $"updates {display.UpdatesSent - updates0}";
            result.Note($"round {round} out", outState);
            if (tab.Session.Snapshot.State != RdpSessionState.Connected || tab.Session.Handle != control ||
                !Win.IsInside(separateHandle, tab.Session.Handle) || !keyboardOnMove || !keyboard)
            {
                problems.Add($"round {round} out: {outState}");
            }
            if (round == 1) LeaveAndReturn(separate, tab, "its own window", result, problems);

            LiveLabChecks.Enter($"b16: round {round} back", TimeSpan.FromSeconds(60));
            if (round == RoundFromRDPlex) KeyboardTo(tab.View!.MoveBackButton, "Move back to tabs");
            commands.Get("session.backtotabs").Execute();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(4));
            var mainHandle = new WindowInteropHelper(window).Handle;
            var keyboardBackOnMove = SessionHasKeyboard(tab.Session);
            var keyboardBack = ClickSession(tab);
            var backState = $"{tab.Session.Snapshot.State}, same control {tab.Session.Handle == control}, in the main window " +
                            $"{Win.IsInside(mainHandle, tab.Session.Handle)}, keyboard after the move {keyboardBackOnMove}, after a click {keyboardBack}, updates {display.UpdatesSent - updates0}";
            result.Note($"round {round} back", backState);
            if (tab.Session.Snapshot.State != RdpSessionState.Connected || tab.Session.Handle != control ||
                !Win.IsInside(mainHandle, tab.Session.Handle) || !keyboardBackOnMove || !keyboardBack)
            {
                problems.Add($"round {round} back: {backState}");
            }
            if (round == 1) LeaveAndReturn(window, tab, "the main window", result, problems);
        }

        void KeyboardTo(System.Windows.UIElement element, string name)
        {
            element.Focus();
            var away = LiveLabChecks.PumpUntil(() => element.IsKeyboardFocusWithin && !SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
            result.Note($"round {RoundFromRDPlex}, keyboard on {name} before the move", away);
            if (!away) problems.Add($"round {RoundFromRDPlex}: the keyboard didn't go to {name} before the move");
        }

        var (handles1, gdi1, user1) = SpikeResources();
        result.Note("resources", $"handles {handles0} -> {handles1}, GDI {gdi0} -> {gdi1}, USER {user0} -> {user1}");
        result.Note("events", $"OnConnected {observer.ConnectedEntries - connectedEvents} more; raw {string.Join(", ", observer.Events.TakeLast(12))}");
        result.Note("display updates", $"{display.UpdatesSent - updates0} over {SpikeRounds} rounds");
        if (observer.ConnectedEntries != connectedEvents) problems.Add("the control connected again during the moves");

        if (problems.Count == 0)
        {
            result.Pass($"{SpikeRounds} moves to a new window and back to tabs: still connected, same control, no new OnConnected, " +
                        $"keyboard in the session after each move, after a click and after another window was used, {display.UpdatesSent - updates0} display updates, " +
                        $"handles {handles1 - handles0:+0;-0}, GDI {gdi1 - gdi0:+0;-0}, USER {user1 - user0:+0;-0} (synthetic clicks)");
        }
        else
        {
            result.Fail(string.Join("; ", problems));
        }
    }

    /// <summary>
    /// Clicks the remote desktop and waits until it has the keyboard and the click has surely arrived: when the session had the
    /// keyboard before, the click is still on its way, and it would bring the session's window back in front of the next one.
    /// </summary>
    private static bool ClickSession(WorkspaceTab tab)
    {
        SyntheticInput.ClickCenterOf(tab.Session.Handle);
        LiveLabChecks.PumpUntil(() => SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
        LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
        return SessionHasKeyboard(tab.Session);
    }

    /// <summary>
    /// Another window is used for a moment, then the session's again: the session gets the keyboard back, also when the last
    /// element its window remembers is a button that is hidden by now, as Reconnect is once it has connected.
    /// </summary>
    private static void LeaveAndReturn(Window used, WorkspaceTab tab, string where, ScenarioResult result, List<string> problems)
    {
        System.Windows.Input.FocusManager.SetFocusedElement(used, tab.View!.PanelPrimaryButton);
        var before = ClickSession(tab);
        var remembered = System.Windows.Input.FocusManager.GetFocusedElement(used)?.GetType().Name ?? "nothing";
        var text = new System.Windows.Controls.TextBox();
        var note = new Window { Content = text, Width = 240, Height = 120, Left = used.Left, Top = used.Top, ShowInTaskbar = false };
        bool left, back;
        try
        {
            note.Show();
            note.Activate();
            text.Focus();
            left = LiveLabChecks.PumpUntil(() => note.IsActive && !SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
            used.Activate();
            back = LiveLabChecks.PumpUntil(() => SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
            back &= SessionHasKeyboard(tab.Session);
        }
        finally { note.Close(); }
        var state = $"keyboard in the session {before}, gone while another window was used {left}, back afterwards {back}, the window remembered {remembered}, still {tab.Session.Snapshot.State}";
        result.Note($"left and used again, {where}", state);
        // In its own window nothing else could have taken the hidden button's place, so the step tests what it says.
        if (used is SessionWindow && remembered != "Button") problems.Add($"left and used again, {where}: the window remembered {remembered}, not the hidden button");
        if (!before || !left || !back || tab.Session.Snapshot.State != RdpSessionState.Connected) problems.Add($"left and used again, {where}: {state}");
    }

    private static double Distance(MonitorDescription monitor, Window window)
    {
        Win.RectOf(new WindowInteropHelper(window).Handle, out var left, out var top, out var right, out var bottom);
        var (x, y) = ((left + right) / 2, (top + bottom) / 2);
        return monitor.Bounds.Contains(x, y) ? 0 : 1 + Math.Abs(monitor.Bounds.X - x) + Math.Abs(monitor.Bounds.Y - y);
    }

    private static (int Handles, int Gdi, int User) SpikeResources()
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        return (process.HandleCount, (int)GetGuiResources(process.Handle, 0), (int)GetGuiResources(process.Handle, 1));
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr process, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
