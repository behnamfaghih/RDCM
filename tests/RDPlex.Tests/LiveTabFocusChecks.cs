using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // Phase 8 TF: keyboard focus after switching session tabs by mouse, by Ctrl+Tab and by Go to. A click on a connected
    // session's tab sends the keyboard into it; Ctrl+Tab and Go to leave it on the tab they select; leaving a session never
    // leaves the keyboard in it, and Ctrl+Tab typed in a session stays there. Tab A is the live session;
    // tab B connects to loopback port 1, which refuses at once, so no other host is contacted. Where keys go is read from the
    // keyboard focus window (GetGUIThreadInfo), never from the remote screen. Keys and clicks are synthetic.
    // ------------------------------------------------------------------------------------------------------------

    private static void TabFocus(string host, string user, ScenarioResult result)
    {
        var refused = new ConnectionProfile { Name = "Closed port", Host = "127.0.0.1", Port = 1, Group = "Lab" };
        using var lab = Lab.Open(host, user, others: [refused]);
        var a = lab.Connect(result);
        if (a is null)
        {
            return;
        }
        using (var observer = new RawObserver(Ocx(a.Session)!))
        {
            result.Note("login", WaitForLogin(observer));
        }
        var window = lab.Window;
        var tabs = (TabControl)window.FindName("WorkspaceTabs");
        var paletteField = typeof(MainWindow).GetField("_palette", NonPublicInstance)!;
        Window? Palette() => paletteField.GetValue(window) as Window;

        LiveLabChecks.Enter("tf: second tab", TimeSpan.FromSeconds(30));
        typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
            .Invoke(window, [window.Profiles.Single(profile => profile.Id == refused.Id)]);
        var b = window.Tabs.SingleOrDefault(tab => tab != a);
        if (b is null || !LiveLabChecks.PumpUntil(() => b.Session.Snapshot.State is RdpSessionState.Failed or RdpSessionState.Disconnected,
                TimeSpan.FromSeconds(20)))
        {
            result.Fail($"the second tab didn't fail at once: {(b is null ? "no tab" : DescribeUnconnected(b.Session))}");
            return;
        }

        string Selected() => tabs.SelectedItem == a.Container ? "A" : tabs.SelectedItem == b.Container ? "B" : "neither";
        bool InA() => SessionHasKeyboard(a.Session);
        string State() => $"selected {Selected()}, keyboard in A {InA()}; {DescribeFocus(window)}; {DescribeKeyboard(window, a.Session)}";
        void ClickHeader(WorkspaceTab tab)
        {
            window.Activate();
            var item = tab.Container!;
            var point = item.PointToScreen(new System.Windows.Point(Math.Min(14, item.ActualWidth / 2), item.ActualHeight / 2));
            SyntheticInput.ClickAt((int)point.X, (int)point.Y);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        }
        void TypeInA()
        {
            ClickSession(window, a);
            LiveLabChecks.PumpUntil(InA, TimeSpan.FromSeconds(3));
            // A had the keyboard already, perhaps, and then the click is still on its way.
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
        }
        // As in S11: Ctrl+Alt+Right needs the control's focus-release event, which not every host raises; then Release keyboard.
        bool ReleaseFromA()
        {
            SyntheticInput.Chord(Keys.Control, Keys.Alt, Keys.Right);
            if (LiveLabChecks.PumpUntil(() => !InA() && Keyboard.FocusedElement is not null, TimeSpan.FromSeconds(4)) || a.View is not { } view)
            {
                return !InA();
            }
            var button = view.AppControlsButton;
            var centre = button.PointToScreen(new System.Windows.Point(button.ActualWidth / 2, button.ActualHeight / 2));
            SyntheticInput.ClickAt((int)centre.X, (int)centre.Y);
            return LiveLabChecks.PumpUntil(() => !InA() && Keyboard.FocusedElement is not null, TimeSpan.FromSeconds(4));
        }
        bool GoTo(string name)
        {
            SyntheticInput.Chord(Keys.Control, Keys.Shift, Keys.P);
            if (!LiveLabChecks.PumpUntil(() => Palette() is not null, TimeSpan.FromSeconds(3)))
            {
                return false;
            }
            var query = (TextBox)Palette()!.FindName("QueryBox");
            query.Text = name;
            query.CaretIndex = name.Length;
            LiveLabChecks.Pump(TimeSpan.FromSeconds(0.5));
            SyntheticInput.Chord(Keys.Return);
            var closed = LiveLabChecks.PumpUntil(() => Palette() is null, TimeSpan.FromSeconds(3));
            if (!closed) Palette()?.Close();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
            return closed;
        }

        // Mouse: B to A by A's tab, then typing in A and A to B by B's tab.
        LiveLabChecks.Enter("tf: mouse", TimeSpan.FromSeconds(40));
        ClickHeader(a);
        var mouseToA = State();
        var mouseReachesA = Selected() == "A" && InA();
        result.Note("mouse to A", mouseToA);
        TypeInA();
        var typingInA = InA();
        result.Note("typing in A", State());
        ClickHeader(b);
        var mouseLeftA = Selected() == "B" && !InA();
        result.Note("mouse to B", State());

        // Ctrl+Tab: in a session it belongs to the remote desktop; from RDPlex it switches tabs.
        LiveLabChecks.Enter("tf: Ctrl+Tab", TimeSpan.FromSeconds(60));
        ClickHeader(a);
        TypeInA();
        SyntheticInput.Chord(Keys.Control, Keys.Tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        var ctrlTabStayed = Selected() == "A";
        result.Note("Ctrl+Tab typed in A", $"{(ctrlTabStayed ? "RDPlex didn't act" : "RDPlex switched tabs")}: {State()}");
        var releasedForCtrlTab = ReleaseFromA();
        result.Note("released from A", $"{releasedForCtrlTab}: {State()}");
        SyntheticInput.Chord(Keys.Control, Keys.Tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        var ctrlTabLeftA = Selected() == "B" && !InA() && b.Container.IsKeyboardFocused;
        result.Note("Ctrl+Tab to B", State());
        SyntheticInput.Chord(Keys.Control, Keys.Tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        var ctrlTabToA = State();
        var ctrlTabOnA = Selected() == "A" && !InA() && a.Container.IsKeyboardFocused;
        result.Note("Ctrl+Tab to A", ctrlTabToA);

        // Go to…: from RDPlex to B, then back to A.
        LiveLabChecks.Enter("tf: Go to", TimeSpan.FromSeconds(60));
        if (InA()) ReleaseFromA();
        var goToB = GoTo(refused.Name);
        var goToLeftA = goToB && Selected() == "B" && !InA() && b.Container.IsKeyboardFocused;
        result.Note("Go to B", $"{goToB}: {State()}");
        var goToA = GoTo("Live lab");
        var goToAState = State();
        var goToOnA = goToA && Selected() == "A" && !InA() && a.Container.IsKeyboardFocused;
        result.Note("Go to A", $"{goToA}: {goToAState}");

        var connected = a.Session.Snapshot.State == RdpSessionState.Connected;
        if (mouseReachesA && typingInA && mouseLeftA && ctrlTabStayed && releasedForCtrlTab && ctrlTabLeftA && ctrlTabOnA && goToLeftA && goToOnA &&
            connected)
        {
            result.Pass("a click on A's tab sent the keyboard into A; Ctrl+Tab and Go to left it on the tab they selected; switching away from A " +
                        "by a click, Ctrl+Tab and Go to always took the keyboard out of A, and Ctrl+Tab typed in A stayed in the session " +
                        "(synthetic keys and clicks)");
        }
        else
        {
            result.Fail($"mouse to A: keyboard in A {mouseReachesA}; typing in A {typingInA}; left A by mouse {mouseLeftA}, by Ctrl+Tab {ctrlTabLeftA} " +
                        $"(released first {releasedForCtrlTab}), by Go to {goToLeftA}; on A's tab after Ctrl+Tab {ctrlTabOnA}, after Go to {goToOnA}; " +
                        $"Ctrl+Tab in A stayed in the session {ctrlTabStayed}; still connected {connected}");
        }
    }
}
