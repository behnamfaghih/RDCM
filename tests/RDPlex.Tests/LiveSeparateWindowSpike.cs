using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // Phase 9 B16 spike: can a connected session's view (toolbar, Production label and the Remote Desktop control) move from
    // its tab into a window of its own and back without a reconnect? The harness moves the tab's SessionView itself, as the
    // feature would, five times, to another monitor where there is one (the owner PC's monitors use different scaling).
    // Recorded: connection state and OnConnected events, the control's window handle, whether a click puts the keyboard in
    // the session in the separate window, display updates sent, process handles and GDI/USER objects, and finally what
    // closing the separate window with the session still in it does. Synthetic clicks; nothing on the remote screen is read.
    // ------------------------------------------------------------------------------------------------------------

    private const int SpikeRounds = 5;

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
        var (handles0, gdi0, user0) = SpikeResources();
        var updates0 = display.UpdatesSent;
        var problems = new List<string>();

        for (var round = 1; round <= SpikeRounds; round++)
        {
            LiveLabChecks.Enter($"b16: round {round} out", TimeSpan.FromSeconds(60));
            var target = round % 2 == 1 ? other : mainMonitor;
            var view = (FrameworkElement)tab.Container.Content;
            tab.Container.Content = null;
            var separate = new Window { Title = "B16 spike", Width = 900, Height = 640, Content = view, ShowActivated = true };
            separate.Show();
            var separateHandle = new WindowInteropHelper(separate).Handle;
            SetWindowPos(separateHandle, IntPtr.Zero, target.WorkArea.Left + 40, target.WorkArea.Top + 40,
                Math.Min(1200, target.WorkArea.Width - 80), Math.Min(800, target.WorkArea.Height - 80), 0x0014); // NOZORDER | NOACTIVATE
            separate.Activate();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(4));
            SyntheticInput.ClickCenterOf(tab.Session.Handle);
            var keyboard = LiveLabChecks.PumpUntil(() => SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(separate).PixelsPerDip * 100;
            var outState = $"{tab.Session.Snapshot.State}, same control {tab.Session.Handle == control}, in the separate window " +
                           $"{Win.IsInside(separateHandle, tab.Session.Handle)}, keyboard after a click {keyboard}, window at {dpi:0}%, " +
                           $"updates {display.UpdatesSent - updates0}";
            result.Note($"round {round} out", outState);
            if (tab.Session.Snapshot.State != RdpSessionState.Connected || tab.Session.Handle != control ||
                !Win.IsInside(separateHandle, tab.Session.Handle) || !keyboard)
            {
                problems.Add($"round {round} out: {outState}");
            }

            LiveLabChecks.Enter($"b16: round {round} back", TimeSpan.FromSeconds(60));
            separate.Content = null;
            tab.Container.Content = view;
            separate.Close();
            window.Activate();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(4));
            var mainHandle = new WindowInteropHelper(window).Handle;
            SyntheticInput.ClickCenterOf(tab.Session.Handle);
            var keyboardBack = LiveLabChecks.PumpUntil(() => SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
            var backState = $"{tab.Session.Snapshot.State}, same control {tab.Session.Handle == control}, in the main window " +
                            $"{Win.IsInside(mainHandle, tab.Session.Handle)}, keyboard after a click {keyboardBack}, updates {display.UpdatesSent - updates0}";
            result.Note($"round {round} back", backState);
            if (tab.Session.Snapshot.State != RdpSessionState.Connected || tab.Session.Handle != control ||
                !Win.IsInside(mainHandle, tab.Session.Handle) || !keyboardBack)
            {
                problems.Add($"round {round} back: {backState}");
            }
        }

        var (handles1, gdi1, user1) = SpikeResources();
        result.Note("resources", $"handles {handles0} -> {handles1}, GDI {gdi0} -> {gdi1}, USER {user0} -> {user1}");
        result.Note("events", $"OnConnected {observer.ConnectedEntries - connectedEvents} more; raw {string.Join(", ", observer.Events.TakeLast(12))}");
        result.Note("display updates", $"{display.UpdatesSent - updates0} over {SpikeRounds} rounds");
        if (observer.ConnectedEntries != connectedEvents) problems.Add("the control connected again during the moves");

        // What closing the separate window with the session still in it does (the feature must not let this happen
        // unnoticed): the window takes its child windows with it.
        LiveLabChecks.Enter("b16: close with the session inside", TimeSpan.FromSeconds(60));
        var last = (FrameworkElement)tab.Container.Content;
        tab.Container.Content = null;
        var closing = new Window { Title = "B16 spike close", Width = 900, Height = 640, Content = last };
        closing.Show();
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        closing.Close();
        LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State != RdpSessionState.Connected, TimeSpan.FromSeconds(10));
        result.Note("after closing the separate window with the session in it",
            $"{tab.Session.Snapshot.State} ({tab.Session.Snapshot.EndReason}); control window alive {IsWindow(control)}");
        tab.Container.Content = last;
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        result.Note("after putting the view back in its tab", $"{tab.Session.Snapshot.State}; control window alive {IsWindow(tab.Session.Handle)}");

        if (problems.Count == 0)
        {
            result.Pass($"{SpikeRounds} moves out to a separate window and back: still connected, same control, no new OnConnected, " +
                        $"keyboard in the session after a click each time, {display.UpdatesSent - updates0} display updates, " +
                        $"handles {handles1 - handles0:+0;-0}, GDI {gdi1 - gdi0:+0;-0}, USER {user1 - user0:+0;-0} (synthetic clicks)");
        }
        else
        {
            result.Fail(string.Join("; ", problems));
        }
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

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
