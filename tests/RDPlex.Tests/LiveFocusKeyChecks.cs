using System.Windows.Interop;
using RDCM;

internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // Phase 11 O1: do Ctrl+Alt+Left and Ctrl+Alt+Right reach RDPlex when AllowAxToContainerEvents is set before connecting?
    // The same steps without and with it, in RDPlex's own tab, before and after a reconnect, and on the hosted lab in full
    // screen too. RDPlex takes no key itself: it counts what the control reports (DISPID 23), where the keyboard then is, and
    // on the hosted lab which keys a window in the remote session received. Keys are synthetic. A trace: it passes when every
    // step was measured against a connected session.
    // ------------------------------------------------------------------------------------------------------------

    private static void FocusKeys(string host, string user, ScenarioResult result)
    {
        var problems = new List<string>();
        try
        {
            foreach (var allowed in new[] { false, true })
            {
                EmbeddedRdpControl.RequestFocusReleaseEvents = allowed;
                if (FocusKeysWith(allowed ? "on: " : "off: ", host, user, result) is { } problem) problems.Add(problem);
            }
        }
        finally
        {
            EmbeddedRdpControl.RequestFocusReleaseEvents = false;
        }
        result.Note("refused by the control", TraceText().Contains("didn't accept Ctrl+Alt+arrow", StringComparison.Ordinal));
        if (problems.Count == 0) result.Pass("recorded (synthetic keys)");
        else result.Fail(string.Join("; ", problems));
    }

    private static string? FocusKeysWith(string label, string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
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
            PressAndCount(lab, tab, observer, $"{label}connected, ", result);

            LiveLabChecks.Enter("o1: reconnecting", TimeSpan.FromSeconds(150));
            var logins = lab.LoginCount(tab);
            tab.Session.DisconnectSession();
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
            observer.Dispose();
            tab.ReconnectTarget!.ReconnectWithIdentity(null);
            if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90)))
                return $"{label}the reconnect didn't reach Connected ({tab.Session.Snapshot.State})";
            observer = new RawObserver(Ocx(tab.Session)!);
            result.Note($"{label}login after the reconnect", WaitForLogin(observer, () => lab.LoginCount(tab) > logins));
            PressAndCount(lab, tab, observer, $"{label}reconnected, ", result);
            if (LabRemoteWindow.Available) PressInFullScreen(lab, tab, observer, $"{label}full screen, ", result);
            return tab.Session.Snapshot.State == RdpSessionState.Connected ? null : $"{label}ended {tab.Session.Snapshot.State}";
        }
        finally
        {
            observer.Dispose();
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

    private static void PressAndCount(Lab lab, WorkspaceTab tab, RawObserver observer, string label, ScenarioResult result)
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
        (typeof(EmbeddedRdpControl).GetField("_fullScreen", NonPublicInstance)!.GetValue(tab.Session) as SessionFullScreen)?.RequestExit();
        LiveLabChecks.PumpUntil(() => !tab.Session.IsFullScreen, TimeSpan.FromSeconds(15));
    }
}
