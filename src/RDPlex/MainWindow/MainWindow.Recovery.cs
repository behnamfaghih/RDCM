using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace RDCM;

/// <summary>
/// Failure recovery on a failed tab (B5, B6): Check connection, Reconnect when available and Edit…. Every probe follows a
/// user action and targets only the endpoint Try again would use. Checks and waits stop when the tab retries, leaves the
/// failed state, is edited or closed, or RDCM exits, and late answers are ignored. Nothing is saved or logged. B6 on
/// request: the same check for the selected rows, in <see cref="ConnectionCheckDialog"/>. A13: Wake for the selected rows, and
/// Wake and reconnect on a failed tab, which sends the packet and then waits as Reconnect when available does.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _recoveryTimer;

    /// <summary>Checks a failed tab's endpoint when the user asks. Checks replace it with a scripted probe.</summary>
    internal IReachabilityProbe ReachabilityProbe { get; set; } = new SystemReachabilityProbe();

    /// <summary>Spacing and the 30-minute limit of Reconnect when available. Checks replace it with a controlled clock.</summary>
    internal IRecoveryClock RecoveryClock { get; set; } = SystemRecoveryClock.Instance;

    /// <summary>A13: sends Wake-on-LAN packets. Checks replace it with a recording sender.</summary>
    internal IWakeOnLanSender WakeSender { get; set; } = new SystemWakeOnLanSender();

    /// <summary>Connects a tab's recovery actions, named with its private-safe label.</summary>
    internal void WireRecovery(WorkspaceTab tab)
    {
        if (tab.View is not { } view)
        {
            return;
        }
        var label = SessionLabel(tab);
        view.CheckConnectionButton.Click += (_, _) => CheckConnection(tab);
        view.CancelCheckButton.Click += (_, _) => CancelCheckByUser(tab);
        AutomationProperties.SetName(view.CancelCheckButton, $"Cancel check of the connection to {label}");
        view.WaitRequested += wait =>
        {
            if (wait) StartWaiting(tab);
            else StopWaiting(tab);
            // The switch shows whether RDPlex is waiting, not only that it was pressed.
            ShowRecovery(tab);
        };
        view.WakeButton.Click += (_, _) => WakeAndWait(tab);
        view.EditProfileButton.Click += (_, _) => EditTabProfile(tab);
        AutomationProperties.SetName(view.CheckConnectionButton, $"Check connection to {label}");
        AutomationProperties.SetName(view.WaitSwitch, $"Reconnect {label} when it's available");
        AutomationProperties.SetName(view.WakeButton, $"Wake and reconnect {label} when it's available");
        AutomationProperties.SetName(view.EditProfileButton, $"Edit connection {label}");
    }

    /// <summary>Applied with every snapshot: recovery lasts only while the tab stays failed.</summary>
    private void UpdateRecovery(WorkspaceTab tab, RdpSessionState state)
    {
        if (state == RdpSessionState.Failed)
        {
            ShowRecovery(tab);
        }
        else if (tab.Recovery.Check is not null || tab.Recovery.Wait is not null || tab.Recovery.Results is not null)
        {
            StopRecovery(tab);
        }
    }

    /// <summary>Cancels the tab's check or wait and clears its results, so any later answer is ignored.</summary>
    internal void StopRecovery(WorkspaceTab tab)
    {
        CancelCheck(tab);
        if (tab.Recovery.Wait is { } wait)
        {
            tab.Recovery.Wait = null;
            wait.Cancel();
        }
        tab.Recovery.Results = null;
        tab.Recovery.Checked = null;
        tab.Recovery.Endpoint = null;
        UpdateRecoveryTimer();
        ShowRecovery(tab);
    }

    private static void CancelCheck(WorkspaceTab tab)
    {
        if (tab.Recovery.Check is { } check)
        {
            tab.Recovery.Check = null;
            check.Cancel();
        }
    }

    private void CheckSelected_Click(object sender, RoutedEventArgs e) => CheckSelectedConnections();

    /// <summary>B6 on request: checks the selected connections, in the list's order, with the same probe as a failed tab.</summary>
    private void CheckSelectedConnections()
    {
        var selected = SelectedProfilesOnScreen;
        if (selected.Count == 0) return;
        if (selected.Count > ConnectionCheckBatch.MaxConnections)
        {
            StatusText.Text = ConnectionCheckBatch.TooMany(selected.Count);
            return;
        }
        new ConnectionCheckDialog(selected, ReachabilityProbe) { Owner = DialogOwner }.ShowDialog();
    }

    private void WakeSelected_Click(object sender, RoutedEventArgs e) => WakeSelectedConnections();

    /// <summary>A13: sends the packet for each selected connection that has a MAC address, once, when the user asks. Nothing waits or connects.</summary>
    private void WakeSelectedConnections()
    {
        var selected = SelectedProfilesOnScreen;
        var wakeable = selected.Where(profile => profile.WakeOnLan is not null).ToArray();
        if (wakeable.Length == 0) return;
        var problems = wakeable.Select(profile => WakeSender.Send(profile.WakeOnLan!)).OfType<string>().ToArray();
        var sent = wakeable.Length - problems.Length;
        var skipped = selected.Count - wakeable.Length;
        var text = problems.Length > 0 ? problems[0] + (sent > 0 ? $" It was sent for {sent} of {wakeable.Length}." : "")
            : sent == 1 ? $"Wake-up packet sent for {wakeable[0].Name}." : $"Wake-up packets sent for {sent} connections.";
        StatusText.Text = skipped == 0 ? text : $"{text} {skipped} selected {(skipped == 1 ? "has" : "have")} no MAC address.";
    }

    /// <summary>A13: shows Wake in the list's menu only while a selected connection has a MAC address.</summary>
    private void UpdateWakeMenuItem() =>
        WakeMenuItem.Visibility = SelectedProfiles.Any(profile => profile.WakeOnLan is not null) ? Visibility.Visible : Visibility.Collapsed;

    private ConnectionProfile? SavedProfile(WorkspaceTab tab) =>
        tab.Identity.ProfileId is Guid id ? Profiles.FirstOrDefault(profile => profile.Id == id) : null;

    /// <summary>The host and port Try again would connect to: the saved profile's, or the tab's own without one.</summary>
    private (string Host, int Port) RecoveryEndpoint(WorkspaceTab tab) =>
        SavedProfile(tab) is { } saved ? (saved.Host, saved.Port) : (tab.Identity.Host, tab.Identity.Port);

    // B13: the gateway Try again would use: the saved profile's, or the tab's own without one.
    private bool RecoversThroughGateway(WorkspaceTab tab) =>
        (SavedProfile(tab) is { } saved ? saved.Gateway : tab.Identity.Gateway) is not null;

    /// <summary>
    /// A13: the Wake-on-LAN that Wake and reconnect would send: offered when the computer didn't answer and its saved
    /// connection has a MAC address and connects directly. Waiting probes the computer, which a connection through an RD
    /// Gateway never does (B13).
    /// </summary>
    private ProfileWakeOnLan? RecoveryWake(WorkspaceTab tab) =>
        SavedProfile(tab) is { WakeOnLan: { } wake } && !RecoversThroughGateway(tab) &&
        tab.Snapshot?.Failure?.Category is RdpFailureCategory.Unreachable or RdpFailureCategory.TimedOut ? wake : null;

    private bool CanRecover(WorkspaceTab tab) =>
        Tabs.Contains(tab) && !tab.PendingClose && tab.Snapshot?.State == RdpSessionState.Failed;

    private string? EditUnavailableReason(WorkspaceTab tab) =>
        tab.Identity.IsTransient ? "Quick Connect sessions have no saved connection to edit."
        : SavedProfile(tab) is null ? "This connection was removed from your saved connections, so there's nothing to edit."
        : null;

    private async void CheckConnection(WorkspaceTab tab)
    {
        if (!CanRecover(tab) || tab.Recovery.Check is not null || tab.Recovery.Wait is not null)
        {
            return;
        }
        if (RecoversThroughGateway(tab))
        {
            tab.Recovery.Results = ConnectionRecovery.ThroughGateway;
            ShowRecovery(tab, announce: true);
            return;
        }
        var (host, port) = RecoveryEndpoint(tab);
        var check = new CancellationTokenSource();
        tab.Recovery.Check = check;
        tab.Recovery.Endpoint = (host, port);
        tab.Recovery.Checked = null;
        tab.Recovery.Results = ConnectionRecovery.Checking(port);
        ShowRecovery(tab, announce: true);
        ReachabilityResult result;
        try
        {
            result = await ReachabilityProbe.CheckAsync(host, port, ConnectionRecovery.CheckTimeout, check.Token);
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            // Not logged: exception text can name the computer.
            result = new(ConnectionRecovery.IsAddress(host) ? NameCheck.Literal : NameCheck.Failed, PortCheck.Failed);
        }
        if (!ReferenceEquals(tab.Recovery.Check, check))
        {
            return;
        }
        tab.Recovery.Check = null;
        tab.Recovery.Checked = result;
        tab.Recovery.Results = ConnectionRecovery.Describe(result, port);
        ShowRecovery(tab, announce: true);
    }

    /// <summary>A13: sends the packet, then waits as Reconnect when available does; a packet that can't be sent says why and waits for nothing.</summary>
    private void WakeAndWait(WorkspaceTab tab)
    {
        if (!CanRecover(tab) || tab.Recovery.Wait is not null)
        {
            return;
        }
        if (RecoveryWake(tab) is not { } wake)
        {
            // The connection changed since the panel was shown (a restore or import removed its MAC address, or added a
            // gateway): the action goes, and focus moves to Reconnect when it's available.
            ShowRecovery(tab);
            return;
        }
        CancelCheck(tab);
        if (WakeSender.Send(wake) is { } problem)
        {
            tab.Recovery.Results = problem;
            ShowRecovery(tab, announce: true);
            return;
        }
        StartWaiting(tab, ConnectionRecovery.WakeSent);
        // The panel announces the wait; the status bar, which is announced too, says the packet went.
        StatusText.Text = $"Wake-up packet sent for {SessionLabel(tab)}.";
    }

    private void StartWaiting(WorkspaceTab tab, string? results = null)
    {
        if (!CanRecover(tab) || tab.Recovery.Wait is not null)
        {
            return;
        }
        CancelCheck(tab);
        if (RecoversThroughGateway(tab))
        {
            tab.Recovery.Results = ConnectionRecovery.ThroughGateway;
            ShowRecovery(tab, announce: true);
            return;
        }
        var endpoint = RecoveryEndpoint(tab);
        var wait = new AvailabilityWait(endpoint.Host, endpoint.Port, ReachabilityProbe, RecoveryClock);
        tab.Recovery.Wait = wait;
        tab.Recovery.Endpoint = endpoint;
        tab.Recovery.Checked = null;
        tab.Recovery.Results = results;
        wait.Progress += attemptStarted =>
        {
            if (!ReferenceEquals(tab.Recovery.Wait, wait))
            {
                return;
            }
            if (wait.LastResult is { } last)
            {
                tab.Recovery.Checked = last;
                tab.Recovery.Results = ConnectionRecovery.Describe(last, endpoint.Port);
            }
            ShowRecovery(tab, announce: attemptStarted);
        };
        wait.Finished += outcome => OnWaitFinished(tab, wait, endpoint, outcome);
        wait.Start();
        UpdateRecoveryTimer();
        ShowRecovery(tab);
    }

    private void OnWaitFinished(WorkspaceTab tab, AvailabilityWait wait, (string Host, int Port) endpoint, WaitOutcome outcome)
    {
        if (!ReferenceEquals(tab.Recovery.Wait, wait))
        {
            return;
        }
        tab.Recovery.Wait = null;
        UpdateRecoveryTimer();
        // Connects once, and only if this tab is still failed and would still connect to the endpoint that answered.
        if (outcome == WaitOutcome.Available && CanRecover(tab) && RecoveryEndpoint(tab) == endpoint)
        {
            StatusText.Text = $"{SessionLabel(tab)} answered. Connecting…";
            ReconnectTab(tab);
            return;
        }
        tab.Recovery.Results = outcome switch
        {
            WaitOutcome.Available => ConnectionRecovery.EndpointChanged,
            WaitOutcome.GaveUp => ConnectionRecovery.GaveUp(endpoint.Port),
            _ => ConnectionRecovery.WaitFailed
        };
        ShowRecovery(tab, announce: true);
    }

    private void StopWaiting(WorkspaceTab tab)
    {
        if (tab.Recovery.Wait is not { } wait)
        {
            return;
        }
        tab.Recovery.Wait = null;
        wait.Cancel();
        UpdateRecoveryTimer();
        tab.Recovery.Results = ConnectionRecovery.Cancelled(wait.Attempts);
        ShowRecovery(tab, announce: true);
    }

    /// <summary>Edit… on the failure panel: the tab's own saved profile, whatever is selected in the list.</summary>
    private void EditTabProfile(WorkspaceTab tab)
    {
        if (!Tabs.Contains(tab) || tab.PendingClose)
        {
            return;
        }
        if (SavedProfile(tab) is not { } profile)
        {
            StatusText.Text = EditUnavailableReason(tab) ?? "";
            ShowRecovery(tab);
            return;
        }
        // Nothing may answer while the editor is open or after the profile changes.
        StopRecovery(tab);
        EditProfile(profile, tab);
    }

    private void ShowRecovery(WorkspaceTab tab, bool announce = false)
    {
        if (tab.View is not { } view)
        {
            return;
        }
        var waiting = tab.Recovery.Wait is { IsRunning: true } wait
            ? ConnectionRecovery.Waiting(wait.Attempts, wait.Elapsed)
            : null;
        view.ShowRecovery(tab.Recovery.Results, waiting, tab.Recovery.Check is not null, EditUnavailableReason(tab), announce,
            canWake: RecoveryWake(tab) is not null, tab.Recovery.Checked,
            _settings.RecentConnections.FirstOrDefault(recent => recent.ProfileId == tab.Identity.ProfileId)?.LastConnected,
            tab.Recovery.Endpoint, RecoveryEndpoint(tab).Host);
        // The status bar follows the page, also while Home is open, but never replaces a message about something else.
        if (_sessionStatusOf == tab.Identity.SessionId && tab.Snapshot?.State == RdpSessionState.Failed && StatusText.Text == _sessionStatus)
        {
            ShowSessionStatus(tab);
        }
    }

    /// <summary>Cancel check: ends a standalone check at once, says so, and ignores its answer.</summary>
    private void CancelCheckByUser(WorkspaceTab tab)
    {
        if (tab.Recovery.Check is null)
        {
            return;
        }
        CancelCheck(tab);
        tab.Recovery.Results = ConnectionRecovery.CheckCancelled;
        ShowRecovery(tab, announce: true);
    }

    private void CancelRecoveryByUser(WorkspaceTab tab)
    {
        if (tab.Recovery.Wait is not null)
        {
            StopWaiting(tab);
        }
        else
        {
            CancelCheckByUser(tab);
        }
    }

    /// <summary>
    /// The failure panel's actions for the current tab in the command palette, listed only while that tab has failed (or,
    /// for the stop command, while a check or wait runs). Titles name no host. The list's own command is connection.check.
    /// </summary>
    private void RegisterRecoveryCommands()
    {
        _commands.Add(new AppCommand
        {
            Id = "session.checkconnection", Title = "Check connection for current session", Category = SessionsCategory,
            Icon = "", Keywords = "diagnose reachability name lookup port failed", ShowInReference = false,
            CanExecute = () => CurrentTab is { } tab && CanRecover(tab) && tab.Recovery.Check is null && tab.Recovery.Wait is null,
            Execute = () => { if (CurrentTab is { } tab) CheckConnection(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.reconnectwhenavailable", Title = "Reconnect current session when available", Category = SessionsCategory,
            Icon = "", Keywords = "wait retry restarting failed", ShowInReference = false,
            CanExecute = () => CurrentTab is { } tab && CanRecover(tab) && tab.Recovery.Wait is null,
            Execute = () => { if (CurrentTab is { } tab) StartWaiting(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.wakeandreconnect", Title = "Wake current session's computer and reconnect when available", Category = SessionsCategory,
            Icon = "\uE7E8", Keywords = "wake on lan wol magic packet sleep asleep power on turn on failed", ShowInReference = false,
            CanExecute = () => CurrentTab is { } tab && CanRecover(tab) && tab.Recovery.Wait is null && RecoveryWake(tab) is not null,
            Execute = () => { if (CurrentTab is { } tab) WakeAndWait(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.stoprecovery", Title = "Stop checking or waiting for current session", Category = SessionsCategory,
            Icon = "", Keywords = "cancel connection check reconnect when available", ShowInReference = false,
            CanExecute = () => CurrentTab is { } tab && (tab.Recovery.Check is not null || tab.Recovery.Wait is not null),
            Execute = () => { if (CurrentTab is { } tab) CancelRecoveryByUser(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.editprofile", Title = "Edit current session's connection…", Category = SessionsCategory,
            Icon = "", Keywords = "fix change host name port failed", ShowInReference = false,
            CanExecute = () => CurrentTab is { } tab && CanRecover(tab) && SavedProfile(tab) is not null,
            UnavailableReason = () => CurrentTab is { } tab && CanRecover(tab) ? EditUnavailableReason(tab) : null,
            Execute = () => { if (CurrentTab is { } tab) EditTabProfile(tab); }
        });
    }

    /// <summary>Refreshes the elapsed time once a second while any tab is waiting.</summary>
    private void UpdateRecoveryTimer()
    {
        UpdateSessionSummary();
        _palette?.RefreshSessions();
        var waiting = Tabs.Any(tab => tab.Recovery.Wait is not null);
        if (!waiting)
        {
            _recoveryTimer?.Stop();
            return;
        }
        if (_recoveryTimer is null)
        {
            _recoveryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _recoveryTimer.Tick += (_, _) =>
            {
                foreach (var tab in Tabs.Where(tab => tab.Recovery.Wait is not null).ToList())
                {
                    ShowRecovery(tab);
                }
            };
        }
        if (!_recoveryTimer.IsEnabled)
        {
            _recoveryTimer.Start();
        }
    }
}
