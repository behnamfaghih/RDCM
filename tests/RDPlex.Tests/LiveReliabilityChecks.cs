using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using RDCM;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;

/// <summary>O11: two failures that users of other managers report, checked against a real session.</summary>
internal static partial class LiveScenarioChecks
{
    // ------------------------------------------------------------------------------------------------------------
    // "sharing": what a connection shares is changed in the connection editor, saved, RDPlex is closed and started again on
    // the same data, and the control of the connected session is asked. Then again after a reconnect with a fresh control.
    // Only the clipboard is shared, in the second round. Drives, printers and the microphone stay blocked throughout.
    // ------------------------------------------------------------------------------------------------------------

    private const string Blocked = "clipboard False, drives False, printers False, microphone False";
    private const string OnlyClipboard = "clipboard True, drives False, printers False, microphone False";

    private static void SharingSurvivesRestart(string host, string user, ScenarioResult result)
    {
        var lab = Lab.Open(host, user, resources: new RdpLocalResources
        {
            Clipboard = RedirectionPreference.Allow, Drives = RedirectionPreference.Block,
            Printers = RedirectionPreference.Block, Microphone = RedirectionPreference.Block
        });
        try
        {
            foreach (var (clipboard, expected) in new[] { (RedirectionPreference.Block, Blocked), (RedirectionPreference.Allow, OnlyClipboard) })
            {
                LiveLabChecks.Enter($"sharing: clipboard {clipboard} in the editor", TimeSpan.FromSeconds(60));
                EditClipboard(lab, clipboard);
                lab = Lab.Restart(lab);
                var kept = lab.Window.Profiles.Single().LocalResources?.Clipboard;
                result.Note($"{clipboard}: saved, after the restart", kept?.ToString() ?? "none");
                var tab = lab.Connect(result);
                if (tab is null) return;
                var connected = SharingOf(tab);
                result.Note($"{clipboard}: control of the connected session", connected);
                var generation = tab.Session.ControlGeneration;
                if (!ReconnectWithFreshControl(tab, generation))
                {
                    result.Fail($"{clipboard}: the reconnect didn't reach Connected on a fresh control ({tab.Session.Snapshot.State}, generation {generation} -> {tab.Session.ControlGeneration})");
                    return;
                }
                var again = SharingOf(tab);
                result.Note($"{clipboard}: fresh control after a reconnect", again);
                if (kept != clipboard || connected != expected || again != expected)
                {
                    result.Fail($"{clipboard}: saved {kept}, connected with {connected}, reconnected with {again}; expected {expected}");
                    return;
                }
                // With an open session the editor asks whether to reconnect it.
                CloseTab(lab, tab);
            }
            result.Pass("the clipboard blocked and then allowed in the editor was saved, was there after a restart, and reached the control of the connected session and the fresh control after a reconnect; drives, printers and the microphone stayed blocked");
        }
        finally
        {
            lab.Dispose();
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // "close-early": a tab closed just after its session connected. Windows' control can stop for good when it is destroyed
    // while the first graphics messages are still being handled (hosted Windows Server 2025, 23 December 2026).
    // ------------------------------------------------------------------------------------------------------------

    private static void ClosesEarly(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user);
        var slowest = 0L;
        var waited = 0;
        for (var round = 0; round < 15; round++)
        {
            var delay = new[] { 0, 100, 250, 500, 1000 }[round % 5];
            LiveLabChecks.Enter($"close-early: round {round + 1}, connecting", TimeSpan.FromSeconds(100));
            var tab = lab.Connect(result);
            if (tab is null) return;
            LiveLabChecks.Pump(TimeSpan.FromMilliseconds(delay));
            LiveLabChecks.Enter($"close-early: round {round + 1}, closing {delay} ms after it connected", TimeSpan.FromSeconds(45));
            var before = SettlingControls.Count;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            CloseTab(lab, tab);
            slowest = Math.Max(slowest, clock.ElapsedMilliseconds);
            if (SettlingControls.Count == before + 1) waited++;
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
        }
        LiveLabChecks.Enter("close-early: the controls that wait are destroyed", TimeSpan.FromSeconds(45));
        if (!LiveLabChecks.PumpUntil(() => SettlingControls.Count == 0, TimeSpan.FromSeconds(20)))
        {
            result.Fail($"{SettlingControls.Count} controls were still waiting 20 s after the last tab closed");
            return;
        }
        if (waited != 15)
        {
            result.Fail($"only {waited} of 15 controls waited before they were destroyed");
            return;
        }
        result.Pass($"15 tabs closed 0 to 1000 ms after they connected; RDPlex went on each time and no control was left (slowest close {slowest} ms)");
    }

    private static void EditClipboard(Lab lab, RedirectionPreference preference)
    {
        var window = lab.Window;
        ((System.Windows.Controls.ListBox)window.FindName("ConnectionsList")).SelectedItem = window.Profiles.Single();
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
        GroupTreeChecks.Drive(window, commands.Get("connection.edit").Execute, dialog =>
        {
            ((Selector)dialog.FindName("ClipboardPreference")).SelectedItem = preference;
            ((Button)dialog.FindName("SaveProfileButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        });
    }

    private static void CloseTab(Lab lab, WorkspaceTab tab) =>
        typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance, [typeof(WorkspaceTab), typeof(bool)])!.Invoke(lab.Window, [tab, false]);

    private static string SharingOf(WorkspaceTab tab)
    {
        dynamic client = Ocx(tab.Session)!;
        return $"clipboard {ReadSetting(() => (object)client.AdvancedSettings9.RedirectClipboard)}, " +
               $"drives {ReadSetting(() => (object)client.AdvancedSettings9.RedirectDrives)}, " +
               $"printers {ReadSetting(() => (object)client.AdvancedSettings9.RedirectPrinters)}, " +
               $"microphone {ReadSetting(() => (object)client.AdvancedSettings9.AudioCaptureRedirectionMode)}";
    }

    /// <summary>A number of reconnect attempts that is taken away again needs a fresh control (see b10).</summary>
    private static bool ReconnectWithFreshControl(WorkspaceTab tab, int generation)
    {
        foreach (var attempts in new int?[] { 3, null })
        {
            LiveLabChecks.Enter($"reconnecting with {attempts?.ToString() ?? "no"} number of attempts", TimeSpan.FromSeconds(180));
            tab.Session.DisconnectSession();
            LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State is RdpSessionState.Disconnected or RdpSessionState.Failed, TimeSpan.FromSeconds(60));
            tab.ReconnectTarget!.ReconnectWithIdentity(tab.Identity with { ReconnectAttempts = attempts });
            if (!LiveLabChecks.PumpUntil(() => tab.Session.Snapshot.State == RdpSessionState.Connected, TimeSpan.FromSeconds(90))) return false;
        }
        return tab.Session.ControlGeneration != generation;
    }

    // ------------------------------------------------------------------------------------------------------------
    // "window-end": a session in its own window reconnects, on a fresh control too. It stays in that one window, and the
    // window goes with it: once when the tab is closed and once when the window of an ended session is closed.
    // ------------------------------------------------------------------------------------------------------------

    private static void WindowEndsWithSession(string host, string user, ScenarioResult result)
    {
        using var lab = Lab.Open(host, user, resources: new RdpLocalResources
        {
            Clipboard = RedirectionPreference.Block, Drives = RedirectionPreference.Block,
            Printers = RedirectionPreference.Block, Microphone = RedirectionPreference.Block
        });
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(lab.Window)!;
        var problems = new List<string>();
        foreach (var byTab in new[] { true, false })
        {
            var how = byTab ? "tab closed" : "window closed";
            var tab = lab.Connect(result);
            if (tab is null) return;
            commands.Get("session.newwindow").Execute();
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            if (tab.SeparateWindow is not { } separate)
            {
                result.Fail("Move to new window opened no window");
                return;
            }
            var generation = tab.Session.ControlGeneration;
            var reconnected = ReconnectWithFreshControl(tab, generation);
            LiveLabChecks.Pump(TimeSpan.FromSeconds(2));
            var inside = Win.IsInside(new WindowInteropHelper(separate).Handle, tab.Session.Handle);
            var after = $"{tab.Session.Snapshot.State}, control {generation} -> {tab.Session.ControlGeneration}, same window {ReferenceEquals(tab.SeparateWindow, separate)}, in it {inside}, session windows {SessionWindows()}";
            result.Note($"{how}: after the reconnect", after);
            if (!reconnected || !inside || !ReferenceEquals(tab.SeparateWindow, separate) || SessionWindows() != 1) problems.Add($"{how}, after the reconnect: {after}");

            LiveLabChecks.Enter($"window-end: {how}", TimeSpan.FromSeconds(90));
            if (byTab)
            {
                CloseTab(lab, tab);
            }
            else
            {
                // Ended first, so that closing the window has nothing to ask.
                tab.Session.DisconnectSession();
                LiveLabChecks.PumpUntil(() => !tab.Session.HasActiveSession, TimeSpan.FromSeconds(60));
                LiveLabChecks.Pump(TimeSpan.FromSeconds(1));
                result.Note($"{how}: its window while the session has ended", $"{SessionWindows()} session window, {tab.Session.Snapshot.State}");
                separate.Close();
            }
            LiveLabChecks.PumpUntil(() => SessionWindows() == 0 && lab.Window.Tabs.Count == 0, TimeSpan.FromSeconds(20));
            var end = $"session windows {SessionWindows()}, tabs {lab.Window.Tabs.Count}";
            result.Note($"{how}: afterwards", end);
            if (SessionWindows() != 0 || lab.Window.Tabs.Count != 0) problems.Add($"{how}: {end}");
        }
        if (problems.Count == 0)
        {
            result.Pass("after reconnects on the same and on a fresh control the session was still in its own window, the only one; closing the tab, and closing the window of an ended session, left neither a window nor a tab");
        }
        else
        {
            result.Fail(string.Join("; ", problems));
        }
    }

    /// <summary>Hidden ones too: a closed window isn't among them.</summary>
    private static int SessionWindows() => Application.Current.Windows.OfType<SessionWindow>().Count();
}
