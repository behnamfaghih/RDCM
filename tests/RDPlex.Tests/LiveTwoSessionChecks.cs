using System.Windows.Controls;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // Phase 9 TF2: two sessions connected at once, each signed in with its own throwaway account on the hosted runner (the
    // second through an alias name that the lab's listener certificate also covers, so Windows keeps one saved sign-in for
    // each). After each switch, by a click on a tab, a click in a session, Ctrl+Tab and a drag of the tab that isn't selected,
    // keys typed next must reach the selected session only: where they go is read from the keyboard focus window
    // (GetGUIThreadInfo) before and after typing, never from the remote screen. Keys, clicks and the drag are synthetic.
    // ------------------------------------------------------------------------------------------------------------

    private static string Sessions()
    {
        try
        {
            using var query = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("qwinsta.exe")
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var text = query.StandardOutput.ReadToEnd();
            query.WaitForExit(10000);
            return string.Join(" | ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return $"qwinsta failed: {exception.Message}";
        }
    }

    private static void TwoSessions(string host, string user, ScenarioResult result)
    {
        var host2 = Environment.GetEnvironmentVariable("RDCM_LAB_HOST2")?.Trim();
        var user2 = Environment.GetEnvironmentVariable("RDCM_LAB_USER2")?.Trim();
        if (string.IsNullOrEmpty(host2) || string.IsNullOrEmpty(user2))
        {
            result.Fail("no second account: the lab sets RDCM_LAB_HOST2 and RDCM_LAB_USER2 only when tf2 is among the scenarios");
            return;
        }
        var second = new ConnectionProfile { Name = "Second account", Host = host2, Port = 3389, Username = user2, Group = "Lab" };
        using var lab = Lab.Open(host, user, others: [second]);
        var a = lab.Connect(result);
        if (a is null)
        {
            return;
        }
        using (var observer = new RawObserver(Ocx(a.Session)!))
        {
            result.Note("A login", WaitForLogin(observer));
        }
        var window = lab.Window;
        LiveLabChecks.Enter("tf2: second session", TimeSpan.FromSeconds(150));
        typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
            .Invoke(window, [window.Profiles.Single(profile => profile.Id == second.Id)]);
        var b = window.Tabs.SingleOrDefault(tab => tab != a);
        if (b is null || !LiveLabChecks.PumpUntil(() => b.Session.Snapshot.State is RdpSessionState.Connected or RdpSessionState.Failed
                or RdpSessionState.Disconnected, TimeSpan.FromSeconds(120)) || b.Session.Snapshot.State != RdpSessionState.Connected)
        {
            result.Fail($"the second session didn't connect: {(b is null ? "no tab" : DescribeUnconnected(b.Session))}");
            return;
        }
        using (var observer = new RawObserver(Ocx(b.Session)!))
        {
            result.Note("B login", WaitForLogin(observer));
            // Why a second session might end before its login (the runner's sessions, with the throwaway accounts only).
            result.Note("B events", string.Join(", ", observer.Events.TakeLast(12)));
            result.Note("B state", $"{b.Session.Snapshot.State} ({b.Session.Snapshot.EndReason}) {b.Session.Snapshot.Detail}");
            result.Note("runner sessions", Sessions());
        }
        bool BothConnected() => a.Session.Snapshot.State == RdpSessionState.Connected && b.Session.Snapshot.State == RdpSessionState.Connected;
        result.Note("both connected", BothConnected());

        var tabs = (TabControl)window.FindName("WorkspaceTabs");
        string Selected() => tabs.SelectedItem == a.Container ? "A" : tabs.SelectedItem == b.Container ? "B" : "neither";
        bool InA() => SessionHasKeyboard(a.Session);
        bool InB() => SessionHasKeyboard(b.Session);
        string State() => $"selected {Selected()}, keyboard in A {InA()}, in B {InB()}; {DescribeFocus(window)}";
        System.Drawing.Point HeaderPoint(WorkspaceTab tab)
        {
            var item = tab.Container!;
            var point = item.PointToScreen(new System.Windows.Point(Math.Min(14, item.ActualWidth / 2), item.ActualHeight / 2));
            return new System.Drawing.Point((int)point.X, (int)point.Y);
        }
        void ClickHeader(WorkspaceTab tab)
        {
            window.Activate();
            var point = HeaderPoint(tab);
            SyntheticInput.ClickAt(point.X, point.Y);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        }
        // Keys typed into the selected session (letters, harmless on a remote desktop); true when, before and after, the
        // keyboard was in that session only.
        bool TypeOnlyInto(WorkspaceTab target)
        {
            bool OnlyTarget() => target == a ? InA() && !InB() : InB() && !InA();
            var before = OnlyTarget();
            foreach (var key in new[] { Keys.B, Keys.F, Keys.P })
            {
                SyntheticInput.Chord(key);
            }
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            return before && OnlyTarget() && Selected() == (target == a ? "A" : "B");
        }
        var steps = new List<(string Name, bool Passed)>();
        void Record(string name, bool passed)
        {
            steps.Add((name, passed));
            result.Note(name, $"{passed}: {State()}");
        }

        // A click on each connected session's tab sends the keyboard there, and typing reaches only that session.
        LiveLabChecks.Enter("tf2: clicks on the tabs", TimeSpan.FromSeconds(60));
        ClickHeader(b);
        Record("click B's tab, type", TypeOnlyInto(b));
        ClickHeader(a);
        Record("click A's tab, type", TypeOnlyInto(a));
        ClickHeader(b);
        Record("click B's tab again, type", TypeOnlyInto(b));

        // A click in the other session's area (its tab first, so it shows) then typing.
        LiveLabChecks.Enter("tf2: click in a session", TimeSpan.FromSeconds(60));
        ClickHeader(a);
        ClickSession(window, a);
        LiveLabChecks.PumpUntil(InA, TimeSpan.FromSeconds(3));
        Record("click in A's session, type", TypeOnlyInto(a));

        // Ctrl+Tab from RDPlex (not from inside a session): the tab it selects keeps the keyboard, no session gets the keys;
        // then a click in that session.
        LiveLabChecks.Enter("tf2: Ctrl+Tab", TimeSpan.FromSeconds(60));
        var view = a.View!;
        var release = view.AppControlsButton.PointToScreen(new System.Windows.Point(view.AppControlsButton.ActualWidth / 2,
            view.AppControlsButton.ActualHeight / 2));
        SyntheticInput.ClickAt((int)release.X, (int)release.Y);
        LiveLabChecks.PumpUntil(() => !InA(), TimeSpan.FromSeconds(4));
        SyntheticInput.Chord(Keys.Control, Keys.Tab);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        Record("Release keyboard in A, then Ctrl+Tab to B", Selected() == "B" && !InA() && !InB() && b.Container.IsKeyboardFocused);
        ClickSession(window, b);
        LiveLabChecks.PumpUntil(InB, TimeSpan.FromSeconds(3));
        Record("click in B's session, type", TypeOnlyInto(b));

        // Part 1.2: drag A's tab (not selected, connected) onto B's: it ends like a click on A's tab.
        LiveLabChecks.Enter("tf2: drag A's tab", TimeSpan.FromSeconds(60));
        window.Activate();
        var from = HeaderPoint(a);
        var to = HeaderPoint(b);
        SyntheticInput.Drag(from, new System.Drawing.Point(to.X + 10, to.Y));
        LiveLabChecks.PumpUntil(() => Selected() == "A" && InA(), TimeSpan.FromSeconds(5));
        result.Note("order after the drag", string.Join(" ", window.Tabs.Select(tab => tab == a ? "A" : "B")));
        Record("drag A's tab onto B's, type", TypeOnlyInto(a));

        var connected = BothConnected();
        result.Note("both still connected", connected);
        if (connected && steps.All(step => step.Passed))
        {
            result.Pass($"two sessions with two accounts stayed connected; after each of {steps.Count} switches (clicks on the tabs, a click in a " +
                        "session, Ctrl+Tab, a drag of the tab that wasn't selected) the keys typed next reached the selected session only " +
                        "(keyboard focus window; synthetic input)");
        }
        else
        {
            result.Fail($"both still connected {connected}; failed steps: " +
                        string.Join(", ", steps.Where(step => !step.Passed).Select(step => step.Name)));
        }
    }
}
