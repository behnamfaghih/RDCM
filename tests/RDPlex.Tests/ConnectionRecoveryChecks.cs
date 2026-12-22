using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

/// <summary>
/// B5 and B6 failure recovery, checked with scripted probes, a controlled clock and synthetic tabs. Only
/// <see cref="LoopbackPanel"/> opens sockets, and only to 127.0.0.1 on this computer. Nothing here resolves a name, creates a
/// Remote Desktop control or reads user data. Real name resolution, remote ports, Narrator and physical monitors still need a
/// manual pass.
/// </summary>
internal static class ConnectionRecoveryChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string SavedHost = "recovery-saved.example.invalid";
    private const string PrivateHost = "recovery-private.example.invalid";
    private const string PrivateUser = "recovery-private-user";
    private static readonly IPAddress[] Documentation = [IPAddress.Parse("192.0.2.10")];

    public static void RunAll(Action<string, Action> run)
    {
        run("connection check: missing name, not found, refused, timeout, unreachable and open are classified within the 5-second bound, without the host",
            () => WithoutContext(Classification));
        run("reconnect when available: probes at least 5 s apart, counts attempts, connects once on the first open port, cancels at once and gives up at 30 minutes",
            () => WithoutContext(Waiting));
    }

    private static void Classification()
    {
        var resolves = 0;
        Task<IPAddress[]> Found(string host, CancellationToken token) { resolves++; return Task.FromResult(Documentation); }
        static Task<IPAddress[]> Fails(SocketError error) => Task.FromException<IPAddress[]>(new SocketException((int)error));
        static Task Refuses(SocketError error) => Task.FromException(new SocketException((int)error));
        static Task Hang(CancellationToken token) => Task.Delay(Timeout.Infinite, token);
        static ReachabilityResult Check(SystemReachabilityProbe probe, string host, int port = 3389, int timeoutMs = 4500) =>
            probe.CheckAsync(host, port, TimeSpan.FromMilliseconds(timeoutMs), CancellationToken.None).GetAwaiter().GetResult();

        var open = new SystemReachabilityProbe(Found, (_, _, _) => Task.CompletedTask);
        Require(Check(open, "  ") == new ReachabilityResult(NameCheck.Missing, PortCheck.NotChecked) && resolves == 0,
            "A missing name is reported without any lookup.");
        Require(Check(open, SavedHost) == new ReachabilityResult(NameCheck.Resolved, PortCheck.Open) && resolves == 1, "Success.");
        Require(Check(open, "192.0.2.10") == new ReachabilityResult(NameCheck.Literal, PortCheck.Open) &&
                Check(open, "[2001:db8::1]").Name == NameCheck.Literal && resolves == 1, "An IP address needs no lookup.");
        Require(Check(new SystemReachabilityProbe((_, _) => Fails(SocketError.HostNotFound), (_, _, _) => Task.CompletedTask), SavedHost) ==
                new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked), "An unknown name stops before the port.");
        Require(Check(new SystemReachabilityProbe(Found, (_, _, _) => Refuses(SocketError.ConnectionRefused)), SavedHost).Port == PortCheck.Refused,
            "Refused.");
        Require(Check(new SystemReachabilityProbe(Found, (_, _, _) => Refuses(SocketError.HostUnreachable)), SavedHost).Port == PortCheck.Unreachable,
            "No route.");
        Require(Check(new SystemReachabilityProbe(async (_, token) => { await Hang(token); return Documentation; },
                (_, _, _) => Task.CompletedTask), SavedHost, timeoutMs: 30) == new ReachabilityResult(NameCheck.TimedOut, PortCheck.NotChecked),
            "A slow lookup times out.");
        Require(Check(new SystemReachabilityProbe(Found, (_, _, token) => Hang(token)), SavedHost, timeoutMs: 30) ==
                new ReachabilityResult(NameCheck.Resolved, PortCheck.TimedOut), "A silent port times out.");
        // A connect that ignores cancellation still returns within the bound.
        Require(Check(new SystemReachabilityProbe(Found, (_, _, _) => new TaskCompletionSource().Task), SavedHost, timeoutMs: 30).Port ==
                PortCheck.TimedOut, "The bound holds even when the operation ignores cancellation.");
        Require(Check(open, SavedHost, port: 0).Port == PortCheck.Failed, "An invalid port is never connected.");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            var thrown = false;
            try { open.CheckAsync(SavedHost, 3389, TimeSpan.FromSeconds(4), cancelled.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { thrown = true; }
            Require(thrown, "A cancelled check reports cancellation, not a result.");
        }
        Require(ConnectionRecovery.CheckTimeout > TimeSpan.Zero && ConnectionRecovery.CheckTimeout <= TimeSpan.FromSeconds(5),
            "Initial results arrive within 5 seconds.");

        var texts = new[]
        {
            new ReachabilityResult(NameCheck.Missing, PortCheck.NotChecked), new(NameCheck.NotFound, PortCheck.NotChecked),
            new(NameCheck.TimedOut, PortCheck.NotChecked), new(NameCheck.Resolved, PortCheck.Refused),
            new(NameCheck.Resolved, PortCheck.TimedOut), new(NameCheck.Resolved, PortCheck.Unreachable),
            new(NameCheck.Resolved, PortCheck.Open), new(NameCheck.Failed, PortCheck.Failed)
        }.Select(result => ConnectionRecovery.Describe(result, 3390)).ToList();
        Require(texts.Distinct().Count() == texts.Count && texts.Skip(3).All(text => text.Contains("3390", StringComparison.Ordinal)) &&
                texts.All(text => !text.Contains("example", StringComparison.OrdinalIgnoreCase) && !text.Contains("192.0.2", StringComparison.Ordinal)),
            "Each outcome has its own plain text, names the port and never the host or address.");
        // The failed tab's list has a row for the name, so there the text starts with what isn't in a row.
        ReachabilityResult found = new(NameCheck.Resolved, PortCheck.Open), address = new(NameCheck.Literal, PortCheck.Open);
        Require(ConnectionRecovery.Describe(found, 3390) == ConnectionRecovery.Describe(address, 3390) &&
                ConnectionRecovery.Describe(found, 3390, onFailedTab: false) != ConnectionRecovery.Describe(address, 3390, onFailedTab: false),
            "Only Check connection, which has no list, says in words whether a name was looked up.");
    }

    private static void Waiting()
    {
        var clock = new FakeClock();
        var probe = new ScriptedProbe(clock);
        var refused = new ReachabilityResult(NameCheck.Resolved, PortCheck.Refused);
        var open = new ReachabilityResult(NameCheck.Resolved, PortCheck.Open);

        var wait = new AvailabilityWait(SavedHost, 3390, probe, clock);
        var outcomes = new List<WaitOutcome>();
        wait.Finished += outcomes.Add;
        Require(probe.Calls.Count == 0 && !wait.IsRunning, "Nothing is probed until the user starts waiting.");
        wait.Start();
        Require(probe.Calls.Count == 1 && wait.Attempts == 1 && probe.Calls[0].Host == SavedHost && probe.Calls[0].Port == 3390 &&
                probe.Calls[0].Timeout <= ConnectionRecovery.CheckTimeout, "The first probe starts at once, bounded, for the configured endpoint.");
        wait.Start();
        Require(probe.Calls.Count == 1, "Starting again doesn't overlap probes.");
        Require(clock.Pending.Count == 1 && clock.Pending[0].Delay == AvailabilityWait.GiveUpAfter, "The 30-minute deadline runs from the start.");
        probe.Complete(0, refused);
        Require(probe.Calls.Count == 1 && clock.Pauses.Count == 1 && clock.Pauses[0].Delay >= TimeSpan.FromSeconds(5) &&
                wait.LastResult == refused, "A closed port waits at least 5 seconds before the next probe.");
        clock.Advance(TimeSpan.FromSeconds(4.9));
        Require(probe.Calls.Count == 1, "No probe before 5 seconds.");
        clock.Advance(TimeSpan.FromSeconds(0.1));
        Require(probe.Calls.Count == 2 && probe.Calls[1].StartedAt - probe.Calls[0].StartedAt >= TimeSpan.FromSeconds(5) &&
                wait.Attempts == 2 && wait.Elapsed == TimeSpan.FromSeconds(5), "The second probe follows, with attempts and elapsed time.");
        clock.Advance(TimeSpan.FromSeconds(30));
        Require(probe.Calls.Count == 2, "A probe in flight is never overlapped.");
        probe.Complete(1, open);
        Require(outcomes.SequenceEqual([WaitOutcome.Available]) && !wait.IsRunning && clock.Pending.Count == 0, "The first open port ends the wait once.");
        clock.Advance(TimeSpan.FromMinutes(1));
        Require(probe.Calls.Count == 2 && outcomes.Count == 1, "Nothing runs after success.");

        // Cancel while a probe is in flight: immediate, and the late answer is ignored.
        var inFlight = new AvailabilityWait(SavedHost, 3390, probe, clock);
        var inFlightOutcomes = new List<WaitOutcome>();
        inFlight.Finished += inFlightOutcomes.Add;
        inFlight.Start();
        inFlight.Cancel();
        Require(inFlightOutcomes.SequenceEqual([WaitOutcome.Cancelled]) && !inFlight.IsRunning && probe.Calls[^1].Token.IsCancellationRequested,
            "Cancel stops at once and cancels the probe.");
        probe.Complete(probe.Calls.Count - 1, open);
        inFlight.Cancel();
        Require(inFlightOutcomes.Count == 1, "A late open port after Cancel never connects.");

        // Cancel during the 5-second pause.
        var pausing = new AvailabilityWait(SavedHost, 3390, probe, clock);
        var pausingOutcomes = new List<WaitOutcome>();
        pausing.Finished += pausingOutcomes.Add;
        pausing.Start();
        probe.Complete(probe.Calls.Count - 1, refused);
        var calls = probe.Calls.Count;
        pausing.Cancel();
        clock.Advance(TimeSpan.FromMinutes(1));
        Require(pausingOutcomes.SequenceEqual([WaitOutcome.Cancelled]) && probe.Calls.Count == calls && clock.Pending.Count == 0,
            "Cancel during the pause stops the next probe.");

        // Gives up at exactly 30 minutes, never probing closer than 5 seconds.
        var longWait = new AvailabilityWait(SavedHost, 3390, probe, clock);
        var longOutcomes = new List<WaitOutcome>();
        longWait.Finished += longOutcomes.Add;
        var first = probe.Calls.Count;
        longWait.Start();
        for (var guard = 0; longWait.IsRunning && guard < 1000; guard++)
        {
            // A real probe answers within its timeout; this one takes 2 seconds or its whole timeout, whichever is shorter.
            var timeout = probe.Calls[^1].Timeout;
            clock.Advance(timeout < TimeSpan.FromSeconds(2) ? timeout : TimeSpan.FromSeconds(2));
            probe.Complete(probe.Calls.Count - 1, refused);
            if (clock.Pauses is [var pause, ..]) clock.Advance(pause.Due - clock.Now);
        }
        var starts = probe.Calls.Skip(first).Select(call => call.StartedAt).ToList();
        Require(longOutcomes.SequenceEqual([WaitOutcome.GaveUp]) && longWait.Elapsed == AvailabilityWait.GiveUpAfter &&
                starts.Zip(starts.Skip(1), (a, b) => b - a).All(gap => gap >= TimeSpan.FromSeconds(5)) &&
                probe.Calls.Skip(first).All(call => call.StartedAt - starts[0] + call.Timeout <= AvailabilityWait.GiveUpAfter) &&
                longWait.Attempts == starts.Count, "Gives up at 30 minutes, spaced, with every probe bounded by the deadline.");

        // The deadline doesn't wait for a hung probe: it ends the wait at 30 minutes, cancels the probe and ignores its success.
        var hung = new AvailabilityWait(SavedHost, 3390, probe, clock);
        var hungOutcomes = new List<WaitOutcome>();
        hung.Finished += hungOutcomes.Add;
        hung.Start();
        var hungCall = probe.Calls.Count - 1;
        clock.Advance(AvailabilityWait.GiveUpAfter);
        Require(hungOutcomes.SequenceEqual([WaitOutcome.GaveUp]) && !hung.IsRunning && probe.Calls[hungCall].Token.IsCancellationRequested &&
                hung.Elapsed == AvailabilityWait.GiveUpAfter && clock.Pending.Count == 0, "The deadline is enforced while a probe is in flight.");
        probe.Complete(hungCall, open);
        Require(hungOutcomes.Count == 1, "A success after the deadline is ignored.");

        // An open port reported at the deadline, before the deadline timer has run, is rejected.
        var late = new AvailabilityWait(SavedHost, 3390, probe, clock);
        var lateOutcomes = new List<WaitOutcome>();
        late.Finished += lateOutcomes.Add;
        late.Start();
        clock.Jump(AvailabilityWait.GiveUpAfter);
        probe.Complete(probe.Calls.Count - 1, open);
        Require(lateOutcomes.SequenceEqual([WaitOutcome.GaveUp]) && clock.Pending.Count == 0, "Success at or after the deadline never counts.");

        // An unexpected probe failure ends the wait with a result instead of crashing.
        var failing = new AvailabilityWait(SavedHost, 3390, new ThrowingProbe(), clock);
        var failingOutcomes = new List<WaitOutcome>();
        failing.Finished += failingOutcomes.Add;
        failing.Start();
        Require(failingOutcomes.SequenceEqual([WaitOutcome.Failed]) && !failing.IsRunning, "A failing probe stops the wait.");
    }

    public static void Desktop()
    {
        // Run first on this STA. EnvironmentLabelChecks and FocusReleaseChecks.TabAutomationName depend on the results cached for DesktopResult.
        EnvironmentLabelChecks.RunDesktopChecks();
        using var fixture = new Fixture();
        var owner = fixture.Owner;
        var clock = new FakeClock();
        var probe = new ScriptedProbe(clock);
        owner.ReachabilityProbe = probe;
        owner.RecoveryClock = clock;
        var refused = new ReachabilityResult(NameCheck.Resolved, PortCheck.Refused);
        var open = new ReachabilityResult(NameCheck.Resolved, PortCheck.Open);

        var profile = new ConnectionProfile { Name = "Recovery saved", Host = SavedHost, Port = 3390 };
        var other = new ConnectionProfile { Name = "Recovery other", Host = "recovery-other.example.invalid", Port = 3389 };
        owner.Profiles.Add(profile);
        owner.Profiles.Add(other);
        var reconnect = new FakeReconnect();
        var tab = fixture.Add(SessionIdentity.Capture(profile), reconnect);
        reconnect.Reconnected = _ => fixture.Apply(tab, RdpSessionState.Connecting);
        var view = tab.View!;
        var second = fixture.Add(SessionIdentity.Capture(other), new FakeReconnect());
        fixture.Select(tab);
        fixture.Apply(tab, RdpSessionState.Failed);
        Require(probe.Calls.Count == 0, "Opening, failing and selecting a tab never probes.");

        Require(view.WaitOptions.Visibility == Visibility.Visible && view.CheckCard.IsVisible && view.CheckConnectionButton.IsEnabled &&
                view.WaitSwitch.IsEnabled && view.EditProfileButton.IsEnabled, "The failure panel offers the recovery actions.");
        Require(Name(view.CheckConnectionButton) == "Check connection to Recovery saved" &&
                Name(view.WaitSwitch) == "Reconnect Recovery saved when it's available" && Name(view.EditProfileButton) == "Edit connection Recovery saved",
            "Each action has a specific accessible name.");
        Require(new Control[] { view.CheckConnectionButton, view.CancelCheckButton, view.WaitSwitch, view.EditProfileButton }
                .All(button => button.Focusable && KeyboardNavigation.GetIsTabStop(button)), "Each action is keyboard reachable.");
        Require(AutomationProperties.GetLiveSetting(view.RecoveryResults) == AutomationLiveSetting.Polite &&
                AutomationProperties.GetLiveSetting(view.WaitingText) == AutomationLiveSetting.Polite, "Results and progress are announced politely.");
        // The brushes are the same objects only until the theme changes, so change it.
        foreach (var palette in new[] { "Light", "Dark" })
        {
            LayoutAuditChecks.With(palette, 1, () => Require(
                ReferenceEquals(view.RecoveryResults.Foreground, view.FindResource("SecondaryText")) && ReferenceEquals(view.WaitingText.Foreground, view.FindResource("SecondaryText")),
                $"New text follows the theme ({palette})."));
        }

        // Check connection: bounded, single, plain results; stale results are dropped.
        Click(view.CheckConnectionButton);
        Click(view.CheckConnectionButton);
        Require(probe.Calls.Count == 1 && probe.Calls[0].Host == SavedHost && probe.Calls[0].Port == 3390 &&
                probe.Calls[0].Timeout <= TimeSpan.FromSeconds(5) && view.RecoveryResults.Text.Contains("Checking", StringComparison.Ordinal) &&
                view.CancelCheckButton.Visibility == Visibility.Visible && view.CheckConnectionButton.Visibility == Visibility.Collapsed,
            "One bounded check of this tab's endpoint, with Cancel check in its place.");
        probe.Complete(0, refused);
        Idle(owner);
        Require(view.RecoveryResults.Text == ConnectionRecovery.Describe(refused, 3390) && view.RecoveryResults.IsVisible &&
                view.CheckConnectionButton.Visibility == Visibility.Visible, "Results are shown.");
        Click(view.CheckConnectionButton);
        // Try again's handler (wired by OpenTab for real tabs) is ReconnectTab.
        typeof(MainWindow).GetMethod("ReconnectTab", NonPublicInstance)!.Invoke(owner, [tab]);
        Idle(owner);
        Require(reconnect.Calls.Count == 1 && probe.Calls[^1].Token.IsCancellationRequested && view.WaitOptions.Visibility != Visibility.Visible,
            "Try again cancels the check and retries the same tab.");
        probe.Complete(probe.Calls.Count - 1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 1 && string.IsNullOrEmpty(view.RecoveryResults.Text), "A late check result is ignored.");

        // Reconnect when available: visible progress, focus kept, connects once on the first open port.
        fixture.Apply(tab, RdpSessionState.Failed);
        view.WaitSwitch.Focus();
        Click(view.WaitSwitch);
        Idle(owner);
        Require(view.IsWaiting && view.WaitingText.IsVisible && view.CheckConnectionButton.Visibility != Visibility.Visible && view.WaitSwitch.IsKeyboardFocused &&
                view.WaitingText.Text == "Checked once so far. Stops after 30 minutes.", "The switch stays on and focused while waiting, with the number of checks.");
        probe.Complete(probe.Calls.Count - 1, refused);
        Idle(owner);
        clock.Advance(TimeSpan.FromSeconds(5));
        Idle(owner);
        Require(view.WaitingText.Text == "Checked 2 times in 5 seconds. Stops after 30 minutes." &&
                view.RecoveryResults.Text == ConnectionRecovery.Describe(refused, 3390), "The second attempt and the last result are shown.");
        probe.Complete(probe.Calls.Count - 1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 2 && !view.IsWaiting && tab.Recovery.Wait is null, "Connects once on the first open port.");
        clock.Advance(TimeSpan.FromMinutes(1));
        Idle(owner);
        Require(reconnect.Calls.Count == 2, "Nothing runs after connecting.");

        // Cancel stops at once and returns focus; a late answer is ignored.
        fixture.Apply(tab, RdpSessionState.Failed);
        Click(view.WaitSwitch);
        Idle(owner);
        view.WaitSwitch.Focus();
        Click(view.WaitSwitch);
        Require(!view.IsWaiting && view.WaitSwitch.IsKeyboardFocused && probe.Calls[^1].Token.IsCancellationRequested &&
                view.RecoveryResults.Text == "Stopped waiting after 1 check.", "Cancel stops at once with feedback and focus.");
        probe.Complete(probe.Calls.Count - 1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 2, "A late open port after Cancel never connects.");

        // An edited endpoint never connects from an old probe.
        Click(view.WaitSwitch);
        profile.Host = "recovery-edited-elsewhere.example.invalid";
        probe.Complete(probe.Calls.Count - 1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 2 && view.RecoveryResults.Text.Contains("didn't connect", StringComparison.Ordinal),
            "A changed endpoint doesn't connect.");
        profile.Host = SavedHost;
        Click(view.WaitSwitch);
        probe.Complete(probe.Calls.Count - 1, refused);
        Idle(owner);
        clock.Advance(AvailabilityWait.GiveUpAfter);
        Idle(owner);
        Require(!view.IsWaiting && view.RecoveryResults.Text.Contains("30 minutes", StringComparison.Ordinal) &&
                reconnect.Calls.Count == 2, "Gives up after 30 minutes with a message.");

        // Edit… uses the tab's own profile, not the list selection; cancel doesn't connect; Save & connect retries this tab.
        owner.ConnectionsList.SelectedItem = other;
        var tabCount = owner.Tabs.Count;
        WithModal<ProfileDialog>(owner, () => Click(view.EditProfileButton), dialog => dialog.Close());
        Require(reconnect.Calls.Count == 2 && profile.Host == SavedHost, "Cancelling the editor changes nothing and doesn't connect.");
        string? editedName = null;
        WithModal<ProfileDialog>(owner, () => Click(view.EditProfileButton), dialog =>
        {
            editedName = ((TextBox)dialog.FindName("NameBox")).Text;
            ((TextBox)dialog.FindName("HostBox")).Text = "recovery-fixed.example.invalid";
            typeof(ProfileDialog).GetMethod("SaveAndConnect_Click", NonPublicInstance)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
        });
        Idle(owner);
        Require(editedName == "Recovery saved" && profile.Host == "recovery-fixed.example.invalid" && other.Host == "recovery-other.example.invalid" &&
                reconnect.Calls.Count == 3 && reconnect.Calls[^1]?.Host == "recovery-fixed.example.invalid" && owner.Tabs.Count == tabCount &&
                second.Snapshot!.State == RdpSessionState.Failed, "Save & connect saves the tab's profile and retries the same tab.");

        // A closed tab ignores a late answer.
        fixture.Apply(tab, RdpSessionState.Failed);
        Click(view.WaitSwitch);
        fixture.CloseTab(tab);
        Require(probe.Calls[^1].Token.IsCancellationRequested && tab.Recovery.Wait is null && !owner.Tabs.Contains(tab),
            "Closing the tab through its normal teardown cancels its wait.");
        probe.Complete(probe.Calls.Count - 1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 3, "A closed tab never connects.");

        // Quick Connect: no profile to edit, and no private details in names or progress.
        var quick = new SessionIdentity(Guid.NewGuid(), null, $"Quick Connect · {PrivateHost}", PrivateHost, 3389, PrivateUser, "");
        var quickTab = fixture.Add(quick, new FakeReconnect(), privateNumber: 4);
        var quickView = quickTab.View!;
        Click(quickView.WaitSwitch);
        Idle(owner);
        var visible = new[]
        {
            Name(quickView.CheckConnectionButton), Name(quickView.WaitSwitch),
            Name(quickView.EditProfileButton), quickView.WaitingText.Text, AutomationProperties.GetHelpText(quickView.EditProfileButton)
        };
        Require(!quickView.EditProfileButton.IsEnabled &&
                AutomationProperties.GetHelpText(quickView.EditProfileButton).Contains("Quick Connect", StringComparison.Ordinal) &&
                visible.All(text => !text.Contains(PrivateHost, StringComparison.OrdinalIgnoreCase) && !text.Contains(PrivateUser, StringComparison.OrdinalIgnoreCase)) &&
                quickView.WaitingText.Text.StartsWith("Checked once so far. ", StringComparison.Ordinal),
            "Quick Connect can't be edited, says why, and stays private.");
        Click(quickView.WaitSwitch);

        // A removed profile can't be edited either.
        var removed = fixture.Add(new SessionIdentity(Guid.NewGuid(), Guid.NewGuid(), "Recovery removed", SavedHost, 3389, "", ""), new FakeReconnect());
        Require(!removed.View!.EditProfileButton.IsEnabled &&
                AutomationProperties.GetHelpText(removed.View.EditProfileButton).Contains("removed", StringComparison.Ordinal), "A removed profile says why.");

        // Narrow width: every action stays inside the panel.
        fixture.Select(removed);
        owner.Width = 640;
        Idle(owner);
        var panel = removed.View.StatePanel;
        Require(panel.ActualWidth > 0 && new FrameworkElement[] { removed.View.CheckConnectionButton, removed.View.WaitSwitch, removed.View.EditProfileButton }
                .All(action => action.TranslatePoint(new Point(action.ActualWidth, 0), panel).X <= panel.ActualWidth + 0.5),
            "The actions fit a narrow window.");
        Console.WriteLine($"RECOVERY UI dpi={(int)Math.Round(System.Windows.Media.VisualTreeHelper.GetDpi(owner).PixelsPerInchX)} probes={probe.Calls.Count}");
    }

    /// <summary>
    /// B13: a failed tab through an RD Gateway never probes the computer directly, for Check connection or Reconnect when
    /// available; the panel says why. A tab without a gateway still probes.
    /// </summary>
    public static void ThroughGateway()
    {
        using var fixture = new Fixture();
        var owner = fixture.Owner;
        var clock = new FakeClock();
        var probe = new ScriptedProbe(clock);
        owner.ReachabilityProbe = probe;
        owner.RecoveryClock = clock;
        var gatewayed = new ConnectionProfile { Name = "Behind gateway", Host = "internal.example.invalid", Port = 3389,
            Gateway = new ProfileGateway { Host = "gw.example.invalid" } };
        owner.Profiles.Add(gatewayed);
        var tab = fixture.Add(SessionIdentity.Capture(gatewayed), new FakeReconnect());
        var view = tab.View!;
        fixture.Select(tab);
        fixture.Apply(tab, RdpSessionState.Failed);
        Click(view.CheckConnectionButton);
        Idle(owner);
        Require(probe.Calls.Count == 0 && view.RecoveryResults.Text == ConnectionRecovery.ThroughGateway,
            "Check connection never contacts the computer behind a gateway, and says why.");
        Click(view.WaitSwitch);
        Idle(owner);
        Require(probe.Calls.Count == 0 && tab.Recovery.Wait is null && view.RecoveryResults.Text == ConnectionRecovery.ThroughGateway,
            "Reconnect when available doesn't wait on the computer behind a gateway either.");
        // Edited to connect directly, the saved profile's details decide: the next check probes.
        gatewayed.Gateway = null;
        Click(view.CheckConnectionButton);
        Idle(owner);
        Require(probe.Calls.Count == 1 && probe.Calls[0].Host == "internal.example.invalid", "Without a gateway the check probes as before.");
        owner.StopRecovery(tab);
    }

    /// <summary>
    /// A13: a failed tab whose computer didn't answer offers Wake and reconnect when its saved connection has a MAC address.
    /// One action sends the packet (to a recording sender; nothing goes on the network) and then waits as Reconnect when
    /// available does, with the same scripted probe and controlled clock. It isn't offered for other failures, without a MAC
    /// address, or through an RD Gateway, whose computer is never probed directly.
    /// </summary>
    public static void WakeThenReconnect()
    {
        using var fixture = new Fixture();
        var owner = fixture.Owner;
        var clock = new FakeClock();
        var probe = new ScriptedProbe(clock);
        var sender = new RecordingWakeSender();
        owner.ReachabilityProbe = probe;
        owner.RecoveryClock = clock;
        owner.WakeSender = sender;
        var refused = new ReachabilityResult(NameCheck.Resolved, PortCheck.Refused);
        var open = new ReachabilityResult(NameCheck.Resolved, PortCheck.Open);
        var wake = new ProfileWakeOnLan { MacAddress = "00-00-5E-00-53-01", BroadcastAddress = "192.0.2.255" };
        var sleeper = new ConnectionProfile { Name = "Recovery sleeper", Host = SavedHost, Port = 3390, WakeOnLan = wake };
        var awake = new ConnectionProfile { Name = "Recovery awake", Host = "recovery-awake.example.invalid", Port = 3389 };
        owner.Profiles.Add(sleeper);
        owner.Profiles.Add(awake);
        var reconnect = new FakeReconnect();
        var tab = fixture.Add(SessionIdentity.Capture(sleeper), reconnect);
        reconnect.Reconnected = _ => fixture.Apply(tab, RdpSessionState.Connecting);
        var view = tab.View!;
        var other = fixture.Add(SessionIdentity.Capture(awake), new FakeReconnect());
        fixture.Select(tab);
        Require(probe.Calls.Count == 0 && sender.Sent.Count == 0, "Failing and selecting a tab sends and probes nothing.");
        Require(view.WakeButton.IsVisible && view.WakeButton.IsEnabled && Name(view.WakeButton) == "Wake and reconnect Recovery sleeper when it's available" &&
                view.WakeButton.Focusable && KeyboardNavigation.GetIsTabStop(view.WakeButton) &&
                (view.WakeButton.ToolTip as string)?.Contains("Wake-on-LAN", StringComparison.Ordinal) == true &&
                other.View!.WakeButton.Visibility == Visibility.Collapsed,
            "A computer that didn't answer, with a MAC address, offers Wake and reconnect, named and keyboard reachable; one without doesn't.");

        view.WakeButton.Focus();
        Click(view.WakeButton);
        Idle(owner);
        Require(sender.Sent.SequenceEqual([wake]) && probe.Calls.Count == 1 && probe.Calls[0].Host == SavedHost && probe.Calls[0].Port == 3390 &&
                view.IsWaiting && view.WaitSwitch.IsKeyboardFocused && view.RecoveryResults.Text == ConnectionRecovery.WakeSent &&
                view.WaitingText.Text == "Checked once so far. Stops after 30 minutes." &&
                owner.StatusText.Text == "Wake-up packet sent for Recovery sleeper.",
            "One action sends the packet, then waits on this tab's endpoint, with Cancel focused; the status bar says it was sent.");
        probe.Complete(0, refused);
        Idle(owner);
        clock.Advance(TimeSpan.FromSeconds(5));
        Idle(owner);
        Require(probe.Calls.Count == 2 && sender.Sent.Count == 1 && view.RecoveryResults.Text == ConnectionRecovery.Describe(refused, 3390) &&
                view.WaitingText.Text == "Checked 2 times in 5 seconds. Stops after 30 minutes.",
            "The wait checks again 5 seconds later, shows the last result, and doesn't send again.");
        probe.Complete(1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 1 && tab.Recovery.Wait is null && !view.IsWaiting, "It connects once, when the port answers.");

        fixture.Apply(tab, RdpSessionState.Failed);
        view.WakeButton.Focus();
        Click(view.WakeButton);
        Idle(owner);
        Click(view.WaitSwitch);
        Idle(owner);
        Require(view.WaitSwitch.IsKeyboardFocused && view.WakeButton.IsVisible && probe.Calls[^1].Token.IsCancellationRequested && sender.Sent.Count == 2 &&
                view.RecoveryResults.Text == "Stopped waiting after 1 check.", "Cancel stops at once and returns focus to Wake and reconnect.");

        sender.Problem = SystemWakeOnLanSender.NoRoute;
        var calls = probe.Calls.Count;
        Click(view.WakeButton);
        Idle(owner);
        Require(sender.Sent.Count == 3 && tab.Recovery.Wait is null && probe.Calls.Count == calls &&
                view.RecoveryResults.Text == SystemWakeOnLanSender.NoRoute && view.WaitOptions.IsVisible,
            "A packet that couldn't be sent says why and waits for nothing.");
        sender.Problem = null;

        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
        var command = commands.Get("session.wakeandreconnect");
        Require(command.CanExecute(), "Go to… offers it for the current failed tab.");
        command.Execute();
        Idle(owner);
        Require(sender.Sent.Count == 4 && tab.Recovery.Wait is not null && probe.Calls.Count == calls + 1, "Go to… sends and waits the same way.");
        Require(!command.CanExecute(), "Not while it already waits.");
        owner.StopRecovery(tab);

        fixture.Apply(tab, RdpSessionState.Failed, RdpFailureCategory.SignInFailed);
        Require(view.WakeButton.Visibility == Visibility.Collapsed && !command.CanExecute(), "A failure other than no answer doesn't offer it.");
        fixture.Apply(tab, RdpSessionState.Failed, RdpFailureCategory.TimedOut);
        Require(view.WakeButton.IsVisible && command.CanExecute(), "A connection that timed out does.");
        sleeper.Gateway = new ProfileGateway { Host = "gw.example.invalid" };
        fixture.Apply(tab, RdpSessionState.Failed);
        Click(view.WakeButton);
        Idle(owner);
        Require(view.WakeButton.Visibility == Visibility.Collapsed && !command.CanExecute() && sender.Sent.Count == 4 && probe.Calls.Count == calls + 1,
            "Through an RD Gateway it isn't offered, so the computer behind it is never probed.");
        sleeper.Gateway = null;
        fixture.Apply(tab, RdpSessionState.Failed);
        Require(view.WakeButton.IsVisible, "Without the gateway it's offered again.");

        // The panel follows an edit saved through Edit…, without waiting for the next failure.
        WithModal<ProfileDialog>(owner, () => Click(view.EditProfileButton), dialog =>
        {
            ((TextBox)dialog.FindName("WakeMacBox")).Text = "";
            ((TextBox)dialog.FindName("WakeBroadcastBox")).Text = "";
            typeof(ProfileDialog).GetMethod("Save_Click", NonPublicInstance)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
        });
        Idle(owner);
        Require(sleeper.WakeOnLan is null && view.WakeButton.Visibility == Visibility.Collapsed && !command.CanExecute() && sender.Sent.Count == 4,
            "Removing the MAC address in the editor removes the action at once.");
        WithModal<ProfileDialog>(owner, () => Click(view.EditProfileButton), dialog =>
        {
            ((TextBox)dialog.FindName("WakeMacBox")).Text = "00:00:5e:00:53:01";
            typeof(ProfileDialog).GetMethod("Save_Click", NonPublicInstance)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
        });
        Idle(owner);
        Require(sleeper.WakeOnLan?.MacAddress == "00-00-5E-00-53-01" && view.WakeButton.IsVisible && command.CanExecute(),
            "Adding one there offers it at once.");

        // A change the panel hasn't shown yet (as a restore or import makes): the action goes, sends nothing and focus moves on.
        sleeper.WakeOnLan = null;
        view.WakeButton.Focus();
        Click(view.WakeButton);
        Idle(owner);
        Require(view.WakeButton.Visibility == Visibility.Collapsed && view.WaitSwitch.IsKeyboardFocused && sender.Sent.Count == 4 &&
                tab.Recovery.Wait is null && !command.CanExecute(), "Once the MAC address is removed, it isn't offered and sends nothing.");
    }

    public static void EditingAndTeardown()
    {
        using var fixture = new Fixture();
        var owner = fixture.Owner;
        var clock = new FakeClock();
        var probe = new ScriptedProbe(clock);
        owner.ReachabilityProbe = probe;
        owner.RecoveryClock = clock;
        var open = new ReachabilityResult(NameCheck.Resolved, PortCheck.Open);
        var profile = new ConnectionProfile { Name = "Recovery list", Host = SavedHost, Port = 3390 };
        owner.Profiles.Add(profile);
        var reconnect = new FakeReconnect();
        var tab = fixture.Add(SessionIdentity.Capture(profile), reconnect);
        reconnect.Reconnected = _ => fixture.Apply(tab, RdpSessionState.Connecting);
        var view = tab.View!;
        fixture.Select(tab);
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;
        AppCommand Command(string id) => commands.Get(id);
        PaletteItem[] PaletteItems() =>
            ((IEnumerable<PaletteItem>)typeof(MainWindow).GetMethod("BuildPaletteItems", NonPublicInstance)!.Invoke(owner, null)!).ToArray();
        string[] Titles() => PaletteItems().Select(item => item.Title).ToArray();
        const string Stop = "Stop checking or waiting for current session";

        // Palette: the failed current tab's actions, with generic titles; listing them runs nothing.
        var titles = Titles();
        Require(titles.Contains("Check connection for current session") && titles.Contains("Reconnect current session when available") &&
                titles.Contains("Edit current session's connection…") && !titles.Contains(Stop) && probe.Calls.Count == 0,
            "The palette offers the failed tab's actions and runs nothing by itself.");

        // A standalone check can be cancelled from the panel at once; its late answer is ignored.
        Command("session.checkconnection").Execute();
        Require(probe.Calls.Count == 1 && view.CancelCheckButton.Visibility == Visibility.Visible &&
                Name(view.CancelCheckButton) == "Cancel check of the connection to Recovery list" && Titles().Contains(Stop) &&
                !Command("session.checkconnection").CanExecute(), "A palette check runs once and can be stopped.");
        view.CancelCheckButton.Focus();
        Click(view.CancelCheckButton);
        Require(probe.Calls[0].Token.IsCancellationRequested && view.RecoveryResults.Text == ConnectionRecovery.CheckCancelled &&
                view.CheckConnectionButton.IsKeyboardFocused && view.CancelCheckButton.Visibility != Visibility.Visible,
            "Cancel check stops at once, says so and returns focus.");
        probe.Complete(0, open);
        Idle(owner);
        Require(view.RecoveryResults.Text == ConnectionRecovery.CheckCancelled && reconnect.Calls.Count == 0, "A cancelled check's answer is ignored.");

        // Palette wait and stop.
        Command("session.reconnectwhenavailable").Execute();
        Idle(owner);
        Require(view.IsWaiting && Titles().Contains(Stop), "The palette starts waiting.");
        Command("session.stoprecovery").Execute();
        Require(!view.IsWaiting && view.RecoveryResults.Text == ConnectionRecovery.Cancelled(1), "The palette stops waiting at once.");
        probe.Complete(probe.Calls.Count - 1, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 0, "A stopped wait never connects.");

        // A probe still in flight at 30 minutes: the wait gives up at once with a message, and its late success is ignored.
        Click(view.WaitSwitch);
        var atDeadline = probe.Calls.Count - 1;
        clock.Advance(AvailabilityWait.GiveUpAfter);
        Idle(owner);
        Require(probe.Calls[atDeadline].Token.IsCancellationRequested && !view.IsWaiting &&
                view.RecoveryResults.Text == ConnectionRecovery.GaveUp(3390), "The deadline ends a wait whose probe hasn't answered.");
        probe.Complete(atDeadline, open);
        Idle(owner);
        Require(reconnect.Calls.Count == 0, "Success after the deadline never connects.");

        // The connection list's Edit… cancels the tab's wait before the editor opens; an answer meanwhile never connects.
        Click(view.WaitSwitch);
        var beforeEdit = probe.Calls.Count - 1;
        owner.ConnectionsList.SelectedItem = profile;
        Require(ReferenceEquals(owner.ConnectionsList.SelectedItem, profile), "The profile is selected in the list.");
        var cancelledBeforeEditor = false;
        var reconnectsWhileOpen = -1;
        WithModal<ProfileDialog>(owner,
            () => typeof(MainWindow).GetMethod("Edit_Click", NonPublicInstance)!.Invoke(owner, [owner, new RoutedEventArgs()]),
            dialog =>
            {
                cancelledBeforeEditor = probe.Calls[beforeEdit].Token.IsCancellationRequested && tab.Recovery.Wait is null;
                probe.Complete(beforeEdit, open);
                owner.Dispatcher.Invoke(DispatcherPriority.Background, () => { });
                reconnectsWhileOpen = reconnect.Calls.Count;
                dialog.Close();
            });
        Idle(owner);
        Require(cancelledBeforeEditor && reconnectsWhileOpen == 0 && reconnect.Calls.Count == 0 && probe.Calls.Count == beforeEdit + 1,
            "Edit… from the list cancels outstanding work first; nothing probes or connects while the editor is open.");

        // A failed save from the panel's Edit… is reported, keeps the profile and never connects.
        var loaded = typeof(MainWindow).GetField("_profilesLoaded", NonPublicInstance)!;
        var saveMessage = false;
        loaded.SetValue(owner, false);
        try
        {
            WithModal<ProfileDialog>(owner, () => Click(view.EditProfileButton), dialog =>
            {
                ((TextBox)dialog.FindName("HostBox")).Text = "recovery-unsaved.example.invalid";
                CloseNextModal<ChoiceDialog>(owner, () => saveMessage = true);
                typeof(ProfileDialog).GetMethod("SaveAndConnect_Click", NonPublicInstance)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
            });
        }
        finally
        {
            loaded.SetValue(owner, true);
        }
        Idle(owner);
        Require(saveMessage && profile.Host == SavedHost && reconnect.Calls.Count == 0 && owner.Tabs.Contains(tab) &&
                tab.Snapshot!.State == RdpSessionState.Failed, "A failed save keeps the profile and doesn't connect.");

        // Production teardown: closing a tab cancels only its own work, and late successful answers are ignored.
        Click(view.WaitSwitch);
        var closedWait = probe.Calls.Count - 1;
        var quickReconnect = new FakeReconnect();
        var quick = new SessionIdentity(Guid.NewGuid(), null, $"Quick Connect · {PrivateHost}", PrivateHost, 3389, PrivateUser, "");
        var checkTab = fixture.Add(quick, quickReconnect, privateNumber: 7);
        Click(checkTab.View!.CheckConnectionButton);
        var closedCheck = probe.Calls.Count - 1;
        fixture.Select(checkTab);
        var items = PaletteItems();
        Require(items.Single(item => item.Title == "Edit current session's connection…").Subtitle?.Contains("Quick Connect", StringComparison.Ordinal) == true &&
                items.All(item => !$"{item.Title} {item.Subtitle}".Contains(PrivateHost, StringComparison.OrdinalIgnoreCase)),
            "A Quick Connect tab's palette Edit says why it's unavailable, without private details.");
        fixture.CloseTab(tab);
        Require(probe.Calls[closedWait].Token.IsCancellationRequested && !probe.Calls[closedCheck].Token.IsCancellationRequested,
            "Closing a tab cancels only its own work.");
        fixture.CloseTab(checkTab);
        probe.Complete(closedWait, open);
        probe.Complete(closedCheck, open);
        Idle(owner);
        Require(probe.Calls[closedCheck].Token.IsCancellationRequested && reconnect.Calls.Count == 0 && quickReconnect.Calls.Count == 0 &&
                checkTab.Recovery.Check is null && string.IsNullOrEmpty(checkTab.View.RecoveryResults.Text), "Closed tabs ignore late successful answers.");

        // Production shutdown: exiting RDCM cancels every outstanding wait and check; late successful answers are ignored.
        var waitReconnect = new FakeReconnect();
        var waitTab = fixture.Add(new SessionIdentity(Guid.NewGuid(), null, "Recovery exit wait", SavedHost, 3389, "", ""), waitReconnect);
        var checkReconnect = new FakeReconnect();
        var exitCheck = fixture.Add(new SessionIdentity(Guid.NewGuid(), null, "Recovery exit check", SavedHost, 3389, "", ""), checkReconnect);
        Click(waitTab.View!.WaitSwitch);
        var exitWait = probe.Calls.Count - 1;
        Click(exitCheck.View!.CheckConnectionButton);
        var exitCheckCall = probe.Calls.Count - 1;
        fixture.CloseOwner();
        Require(probe.Calls[exitWait].Token.IsCancellationRequested && probe.Calls[exitCheckCall].Token.IsCancellationRequested &&
                waitTab.Recovery.Wait is null && exitCheck.Recovery.Check is null, "Exit cancels every outstanding wait and check.");
        probe.Complete(exitWait, open);
        probe.Complete(exitCheckCall, open);
        clock.Advance(AvailabilityWait.GiveUpAfter);
        owner.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        Require(waitReconnect.Calls.Count == 0 && checkReconnect.Calls.Count == 0 && clock.Pending.Count == 0, "Nothing connects after exit.");
    }

    /// <summary>
    /// The failed tab's panel with the production probe (B6), against this computer only: an IP literal skips name
    /// resolution, a listening loopback port answers as open, and the same port after the listener stops is refused. Each
    /// result appears in the panel within the 5-second bound, and keyboard focus ends on Check connection (via Cancel check
    /// while a check is still running). Reconnect when available, with the real clock, reconnects the same tab once when the port answers.
    /// </summary>
    public static void LoopbackPanel()
    {
        using var fixture = new Fixture();
        var owner = fixture.Owner;
        owner.ReachabilityProbe = new SystemReachabilityProbe(
            (_, _) => throw new InvalidOperationException("An IP literal must not be resolved."));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var reconnect = new FakeReconnect();
            var tab = fixture.Add(new SessionIdentity(Guid.NewGuid(), null, "Recovery loopback", "127.0.0.1", port, "", ""), reconnect);
            reconnect.Reconnected = _ => fixture.Apply(tab, RdpSessionState.Connecting);
            fixture.Select(tab);
            var view = tab.View!;
            var observed = new List<string>();

            void PumpWhile(Func<bool> busy, string scenario)
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (busy())
                {
                    Require(elapsed.Elapsed < TimeSpan.FromSeconds(5), scenario);
                    var frame = new DispatcherFrame();
                    owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                    Dispatcher.PushFrame(frame);
                    Thread.Sleep(10);
                }
                Idle(owner);
            }

            string CheckNow()
            {
                view.CheckConnectionButton.Focus();
                Require(view.CheckConnectionButton.IsKeyboardFocused, "Check connection takes keyboard focus.");
                Click(view.CheckConnectionButton);
                // A loopback connect can finish before Click returns; when it hasn't, Cancel check holds focus meanwhile.
                var inFlight = tab.Recovery.Check is not null;
                Require(!inFlight || (view.CancelCheckButton.IsKeyboardFocused && view.RecoveryResults.Text == ConnectionRecovery.Checking(port)),
                    "While the real check runs, Cancel check holds focus and the panel says it is checking.");
                observed.Add(inFlight ? "in flight" : "immediate");
                PumpWhile(() => tab.Recovery.Check is not null, "The real check finishes within its bound.");
                Require(view.CheckConnectionButton.IsKeyboardFocused && view.RecoveryResults.IsVisible,
                    "The result is shown and focus returns to Check connection.");
                return view.RecoveryResults.Text;
            }

            Require(CheckNow() == ConnectionRecovery.Describe(new(NameCheck.Literal, PortCheck.Open), port),
                "A listening loopback port is reported as answering.");

            // Reconnect when available, with the real clock: the first check finds the port answering and reconnects this tab once.
            view.WaitSwitch.Focus();
            Click(view.WaitSwitch);
            PumpWhile(() => reconnect.Calls.Count == 0, "Reconnect when available connects once the loopback port answers.");
            Require(reconnect.Calls.Count == 1 && tab.Recovery.Wait is null && !view.IsWaiting,
                "The answering port reconnects the same tab once and the wait ends.");

            fixture.Apply(tab, RdpSessionState.Failed);
            Idle(owner);
            listener.Stop();
            Require(CheckNow() == ConnectionRecovery.Describe(new(NameCheck.Literal, PortCheck.Refused), port),
                "The same port with no listener is reported as refused.");
            Require(reconnect.Calls.Count == 1, "A check never connects.");
            Console.WriteLine($"RECOVERY LOOPBACK port={port}: open ({observed[0]}), reconnect once, refused ({observed[1]})");
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>
    /// Hosted High Contrast screenshots only (L4): a failed tab's recovery panel from a synthetic Failed snapshot (no Remote
    /// Desktop control, no network), saved through <see cref="AccessibilityAuditChecks.SaveScreenshot"/>.
    /// </summary>
    public static void SaveFailedPanelScreenshot()
    {
        using var fixture = new Fixture();
        var tab = fixture.Add(new SessionIdentity(Guid.NewGuid(), null, "Synthetic failed tab", "192.0.2.10", 3389, "", ""), new FakeReconnect());
        fixture.Select(tab);
        Idle(fixture.Owner);
        AccessibilityAuditChecks.SaveScreenshot(fixture.Owner, "failed-tab-panel");
    }

    /// <summary>Closes the next modal of type T (for example a save failure message) once it opens.</summary>
    private static void CloseNextModal<T>(Window owner, Action seen, int attempts = 100) where T : Window =>
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            if (owner.OwnedWindows.OfType<T>().SingleOrDefault(window => window.IsVisible) is { } modal)
            {
                seen();
                modal.Close();
            }
            else if (attempts > 1)
            {
                CloseNextModal<T>(owner, seen, attempts - 1);
            }
        });

    private static string Name(System.Windows.Controls.Primitives.ButtonBase button) => UIElementAutomationPeer.CreatePeerForElement(button).GetName();
    // A switch is turned the way an assistive technology turns it.
    private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
    {
        if (button is System.Windows.Controls.Primitives.ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true;
        else button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
    }
    private static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Require(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException(scenario);
    }

    private static void WithoutContext(Action action)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { action(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void WithModal<T>(Window owner, Action open, Action<T> drive) where T : Window
    {
        var found = false;
        Exception? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = owner.OwnedWindows.OfType<T>().SingleOrDefault(window => window.IsVisible);
            found = modal is not null;
            if (modal is null) return;
            try { drive(modal); }
            catch (Exception exception)
            {
                failure = exception;
                modal.Close();
            }
        });
        open();
        interaction.Abort();
        if (failure is not null) throw new InvalidOperationException("Dialog interaction failed.", failure);
        Require(found, $"{typeof(T).Name} opened.");
    }

    private sealed class FakeClock : IRecoveryClock
    {
        public TimeSpan Now { get; private set; }
        public List<(TimeSpan Due, TimeSpan Delay, TaskCompletionSource Source)> Pending { get; } = [];

        public Task Delay(TimeSpan delay, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested) return Task.FromCanceled(cancellation);
            var source = new TaskCompletionSource();
            var entry = (Now + delay, delay, source);
            Pending.Add(entry);
            cancellation.Register(() =>
            {
                Pending.Remove(entry);
                source.TrySetCanceled(cancellation);
            });
            return source.Task;
        }

        /// <summary>Pending pauses between probes (the deadline timer is the 30-minute entry).</summary>
        public List<(TimeSpan Due, TimeSpan Delay, TaskCompletionSource Source)> Pauses =>
            Pending.Where(entry => entry.Delay < AvailabilityWait.GiveUpAfter).ToList();

        /// <summary>Moves time on without running due timers, as if the UI thread were busy when they fell due.</summary>
        public void Jump(TimeSpan by) => Now += by;

        public void Advance(TimeSpan by)
        {
            Now += by;
            foreach (var entry in Pending.Where(entry => entry.Due <= Now).ToList())
            {
                Pending.Remove(entry);
                entry.Source.TrySetResult();
            }
        }
    }

    private sealed class ScriptedProbe(FakeClock clock) : IReachabilityProbe
    {
        public List<(string Host, int Port, TimeSpan Timeout, CancellationToken Token, TimeSpan StartedAt, TaskCompletionSource<ReachabilityResult> Source)> Calls { get; } = [];

        // Ignores cancellation on purpose, so checks can deliver a late answer.
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation)
        {
            var source = new TaskCompletionSource<ReachabilityResult>();
            Calls.Add((host, port, timeout, cancellation, clock.Now, source));
            return source.Task;
        }

        public void Complete(int index, ReachabilityResult result) => Calls[index].Source.TrySetResult(result);
    }

    private sealed class ThrowingProbe : IReachabilityProbe
    {
        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation) =>
            Task.FromException<ReachabilityResult>(new InvalidOperationException("synthetic"));
    }

    private sealed class RecordingWakeSender : IWakeOnLanSender
    {
        public List<ProfileWakeOnLan> Sent { get; } = [];
        public string? Problem { get; set; }

        public string? Send(ProfileWakeOnLan wake)
        {
            Sent.Add(wake);
            return Problem;
        }
    }

    private sealed class FakeReconnect : ISessionReconnectTarget
    {
        public List<SessionIdentity?> Calls { get; } = [];
        public Action<SessionIdentity?>? Reconnected { get; set; }

        public void ReconnectWithIdentity(SessionIdentity? identity)
        {
            Calls.Add(identity);
            Reconnected?.Invoke(identity);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("rdcm-recovery-");
        private readonly TabControl _tabs;
        public MainWindow Owner { get; }

        public Fixture()
        {
            var store = new ProfileStore(Path.Combine(_directory.FullName, "connections.json"));
            var preferences = new AppSettingsStore(Path.Combine(_directory.FullName, "settings.json"));
            preferences.Save(new() { Appearance = "Light" });
            Owner = new MainWindow(store, preferences) { ShowInTaskbar = false, Width = 1100, Height = 720 };
            _tabs = (TabControl)Owner.FindName("WorkspaceTabs");
            Owner.Show();
        }

        public WorkspaceTab Add(SessionIdentity identity, ISessionReconnectTarget reconnect, int privateNumber = 0)
        {
            var view = new SessionView();
            var tab = new WorkspaceTab(identity, null!) { View = view, ReconnectTarget = reconnect };
            tab.Container = new TabItem { Header = identity.Name, Content = view, Tag = tab };
            typeof(WorkspaceTab).GetProperty("PrivateSessionNumber", NonPublicInstance)!.SetValue(tab, privateNumber);
            Owner.Tabs.Add(tab);
            _tabs.Items.Add(tab.Container);
            Owner.WireRecovery(tab);
            typeof(MainWindow).GetMethod("UpdateWorkspace", NonPublicInstance)!.Invoke(Owner, null);
            Apply(tab, RdpSessionState.Failed);
            Idle(Owner);
            return tab;
        }

        public void Apply(WorkspaceTab tab, RdpSessionState state, RdpFailureCategory failure = RdpFailureCategory.Unreachable) =>
            typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(Owner,
            [
                tab, new RdpSessionSnapshot((tab.Snapshot?.Sequence ?? 0) + 1, state, RdpEndReason.None, $"Synthetic {state}", null, tab.Identity,
                    state == RdpSessionState.Failed ? new RdpFailureInfo(failure, 516) : null)
            ]);

        public void Select(WorkspaceTab tab)
        {
            _tabs.SelectedItem = tab.Container;
            Idle(Owner);
        }

        /// <summary>The production teardown (CloseTab without the confirmation).</summary>
        public void CloseTab(WorkspaceTab tab) =>
            typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(Owner, [tab, false]);

        /// <summary>The production shutdown, with the synthetic tabs still open.</summary>
        public void CloseOwner()
        {
            _closed = true;
            Owner.Close();
        }

        private bool _closed;

        public void Dispose()
        {
            if (!_closed)
            {
                foreach (var tab in Owner.Tabs.ToList()) Owner.StopRecovery(tab);
                Owner.Tabs.Clear();
                _tabs.Items.Clear();
                Owner.Close();
            }
            _directory.Delete(recursive: true);
        }
    }
}
