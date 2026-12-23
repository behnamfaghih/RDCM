using System.Windows.Interop;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // "o1": the setting "Leave a session with Ctrl+Alt+arrow keys", off and on, in RDPlex's own tab, before and after a
    // reconnect, and on the hosted lab in full screen too. RDPlex takes no key itself: this counts what the control reports
    // (DISPID 23), where the keyboard then is, and on the hosted lab which keys a window in the remote session received. Keys
    // are synthetic. It passes when, with the setting on, Left ends in the connection list and Right on the tab every time,
    // and ordinary keys never leave the session. What the arrow keys do with it off is Windows' choice, so that is recorded only.
    // ------------------------------------------------------------------------------------------------------------

    private static void FocusKeys(string host, string user, ScenarioResult result)
    {
        var problems = new List<string>();
        // How often the arrow keys left with the setting off: never from Windows 11 22H2, every time before it.
        var leftWithout = 0;
        foreach (var leave in new[] { false, true })
        {
            if (FocusKeysWith(leave, problems, ref leftWithout, host, user, result) is { } problem) problems.Add(problem);
        }
        result.Note("refused by the control", TraceText().Contains("didn't accept Ctrl+Alt+arrow", StringComparison.Ordinal));
        if (problems.Count == 0) result.Pass("with the setting on, Ctrl+Alt+Left ended in the connection list and Ctrl+Alt+Right on the tab, before and after a reconnect, and ordinary keys stayed in the session (synthetic keys)");
        else result.Fail(string.Join("; ", problems));
    }

    private static string? FocusKeysWith(bool leave, List<string> problems, ref int leftWithout, string host, string user, ScenarioResult result)
    {
        var label = leave ? "on: " : "off: ";
        using var lab = Lab.Open(host, user, settings: new AppSettings { ArrowKeysLeaveSession = leave });
        var tab = lab.Connect(result);
        if (tab is null) return $"{label}{result.Outcome}";
        var observer = new RawObserver(Ocx(tab.Session)!);
        try
        {
            var login = WaitForLogin(observer, () => lab.LoginCount(tab) > 0);
            result.Note($"{label}login", login);
            // A host that waits at its own sign-in screen is still connected, and the control still sees the keys.
            if (tab.Session.Snapshot.State != RdpSessionState.Connected) return $"{label}ended {tab.Session.Snapshot.State} before any key";
            if (LabRemoteWindow.Available) result.Note($"{label}remote window", LabRemoteWindow.Start(user));
            PressAndCount(lab, tab, observer, $"{label}connected, ", result, leave, problems);

            if (!Again(ref observer)) return $"{label}the reconnect didn't reach Connected ({tab.Session.Snapshot.State})";
            PressAndCount(lab, tab, observer, $"{label}reconnected, ", result, leave, problems);
            if (LabRemoteWindow.Available) PressInFullScreen(lab, tab, observer, $"{label}full screen, ", result);
            if (!leave)
            {
                leftWithout = observer.FocusEntries;
                return tab.Session.Snapshot.State == RdpSessionState.Connected ? null : $"{label}ended {tab.Session.Snapshot.State}";
            }

            // Turned off again in the same tab: from the next connection the keys do what they did without the setting.
            typeof(MainWindow).GetMethod("SetArrowKeysLeaveSession", NonPublicInstance)!.Invoke(lab.Window, [false]);
            var generation = tab.Session.ControlGeneration;
            if (!Again(ref observer)) return $"{label}the last reconnect didn't reach Connected ({tab.Session.Snapshot.State})";
            PressAndCount(lab, tab, observer, "turned off again: ", result, leave: false, problems);
            result.Note("turned off again: releases", $"{observer.FocusEntries} (without the setting {leftWithout}), control {generation} -> {tab.Session.ControlGeneration}");
            if (leftWithout == 0 && observer.FocusEntries > 0) problems.Add($"turned off again, the keys still left the session {observer.FocusEntries} times");
            return tab.Session.Snapshot.State == RdpSessionState.Connected ? null : $"{label}ended {tab.Session.Snapshot.State}";
        }
        finally
        {
            observer.Dispose();
        }

        bool Again(ref RawObserver watching)
        {
            LiveLabChecks.Enter("o1: reconnecting", TimeSpan.FromSeconds(150));
            var logins = lab.LoginCount(tab);
            tab.Session.DisconnectSession();
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
            watching.Dispose();
            tab.ReconnectTarget!.ReconnectWithIdentity(null);
            var connected = LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90));
            watching = new RawObserver(Ocx(tab.Session)!);
            if (connected) result.Note($"{label}login after a reconnect", WaitForLogin(watching, () => lab.LoginCount(tab) > logins));
            return connected;
        }
    }

    // On a test server only chords the other scenarios already type there; the lab's throwaway session also gets letters.
    private static (string Name, Keys[] Chord)[] OrdinaryKeys() => LabRemoteWindow.Available
        ? [("B", [Keys.B]), ("Ctrl+F", [Keys.Control, Keys.F]), ("Left", [Keys.Left]), ("Ctrl+Left", [Keys.Control, Keys.Left]), ("Alt+P", [Keys.Alt, Keys.P])]
        : [("Ctrl+B", [Keys.Control, Keys.B]), ("Ctrl+F", [Keys.Control, Keys.F])];

    private static (string Name, Keys[] Chord)[] ReleaseKeys() => LabRemoteWindow.Available
        ? [("Ctrl+Alt+Left", [Keys.Control, Keys.Alt, Keys.Left]), ("Ctrl+Alt+Right", [Keys.Control, Keys.Alt, Keys.Right]),
           ("Ctrl+Alt+Up", [Keys.Control, Keys.Alt, Keys.Up]), ("Ctrl+Alt+Down", [Keys.Control, Keys.Alt, Keys.Down])]
        : [("Ctrl+Alt+Left", [Keys.Control, Keys.Alt, Keys.Left]), ("Ctrl+Alt+Right", [Keys.Control, Keys.Alt, Keys.Right])];

    private static void PressAndCount(Lab lab, WorkspaceTab tab, RawObserver observer, string label, ScenarioResult result, bool leave, List<string> problems)
    {
        foreach (var (name, chord) in OrdinaryKeys().Concat(ReleaseKeys()))
        {
            LiveLabChecks.Enter($"o1: {label}{name}", TimeSpan.FromSeconds(30));
            ClickSession(lab.Window, tab);
            LiveLabChecks.PumpUntil(() => SessionHasKeyboard(tab.Session), TimeSpan.FromSeconds(3));
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(500));
            var inSession = SessionHasKeyboard(tab.Session);
            PressOne(name, chord, tab, observer, label, result, () =>
                $"keyboard in the session before {inSession}, after {SessionHasKeyboard(tab.Session)}; {DescribeFocus(lab.Window)}");
            var arrows = name.StartsWith("Ctrl+Alt+", StringComparison.Ordinal);
            if (!arrows && !SessionHasKeyboard(tab.Session)) problems.Add($"{label}{name} left the session");
            if (!arrows || !leave) continue;
            var there = name == "Ctrl+Alt+Left" ? System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.ListBoxItem : tab.Container.IsKeyboardFocused;
            if (!there) problems.Add($"{label}{name} ended at {DescribeFocus(lab.Window)}");
        }
    }

    private static void PressOne(string name, Keys[] chord, WorkspaceTab tab, RawObserver observer, string label, ScenarioResult result, Func<string> where)
    {
        var (raw, typed, remote) = (observer.FocusEntries, TypedFocusEntries(), LabRemoteWindow.KeyCount());
        SyntheticInput.Chord(chord);
        LiveLabChecks.Pump(TimeSpan.FromSeconds(1.5));
        result.Note($"{label}{name}", $"DISPID 23 +{observer.FocusEntries - raw}, RDPlex's sink +{TypedFocusEntries() - typed}" +
            $"{(observer.FocusEntries > raw ? $" (direction {observer.Directions[^1]})" : "")}; {where()}; remote window got {LabRemoteWindow.KeysSince(remote)}");
    }

    private static void PressInFullScreen(Lab lab, WorkspaceTab tab, RawObserver observer, string label, ScenarioResult result)
    {
        LiveLabChecks.Enter("o1: full screen", TimeSpan.FromSeconds(60));
        typeof(MainWindow).GetMethod("EnterFullScreen", NonPublicInstance)!.Invoke(lab.Window, [tab]);
        if (!LiveLabChecks.PumpUntil(() => tab.Session.IsFullScreen, TimeSpan.FromSeconds(20)))
        {
            result.Note($"{label}entered", false);
            return;
        }
        LiveLabChecks.Pump(TimeSpan.FromSeconds(3));
        var main = new WindowInteropHelper(lab.Window).Handle;
        foreach (var (name, chord) in OrdinaryKeys()[..1].Concat(ReleaseKeys()[..2]).Concat(OrdinaryKeys()[..1].Select(key => ("B afterwards", key.Chord))))
        {
            LiveLabChecks.Enter($"o1: {label}{name}", TimeSpan.FromSeconds(30));
            if (!name.EndsWith("afterwards", StringComparison.Ordinal)) SyntheticInput.ClickScreenCenter();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
            PressOne(name, chord, tab, observer, label, result, () => $"still full screen {tab.Session.IsFullScreen}; {DescribeKeyboard(main, tab.Session.Handle)}");
        }
        SyntheticInput.Chord([Keys.Control, Keys.Alt, Keys.Cancel]);
        var left = LiveLabChecks.PumpUntil(() => !tab.Session.IsFullScreen, TimeSpan.FromSeconds(15));
        result.Note($"{label}Ctrl+Alt+Break left it", left);
        if (!left) (typeof(EmbeddedRdpControl).GetField("_fullScreen", NonPublicInstance)!.GetValue(tab.Session) as SessionFullScreen)?.RequestExit();
    }
}
