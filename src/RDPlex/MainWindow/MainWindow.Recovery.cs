using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace RDCM;

/// <summary>
/// Failure recovery on a failed tab (B5, B6): Check connection, Reconnect when available and Edit…. Every probe follows a
/// user action and targets only the endpoint Try again would use. Checks and waits stop when the tab retries, leaves the
/// failed state, is edited or closed, or RDCM exits, and late answers are ignored. Nothing is saved or logged. B6 on
/// request: the same check for the selected rows, in <see cref="ConnectionCheckDialog"/>.
/// </summary>
public partial class MainWindow
{
    private DispatcherTimer? _recoveryTimer;

    /// <summary>Checks a failed tab's endpoint when the user asks. Checks replace it with a scripted probe.</summary>
    internal IReachabilityProbe ReachabilityProbe { get; set; } = new SystemReachabilityProbe();

    /// <summary>Spacing and the 30-minute limit of Reconnect when available. Checks replace it with a controlled clock.</summary>
    internal IRecoveryClock RecoveryClock { get; set; } = SystemRecoveryClock.Instance;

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
        AutomationProperties.SetName(view.CancelCheckButton, $"Cancel connection check for {label}");
        view.WaitButton.Click += (_, _) => StartWaiting(tab);
        view.StopWaitingButton.Click += (_, _) => StopWaiting(tab);
        view.EditProfileButton.Click += (_, _) => EditTabProfile(tab);
        AutomationProperties.SetName(view.CheckConnectionButton, $"Check connection to {label}");
        AutomationProperties.SetName(view.WaitButton, $"Reconnect {label} when available");
        AutomationProperties.SetName(view.StopWaitingButton, $"Stop waiting for {label}");
        AutomationProperties.SetName(view.EditProfileButton, $"Edit {label} profile");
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
        new ConnectionCheckDialog(selected, ReachabilityProbe) { Owner = this }.ShowDialog();
    }

    private ConnectionProfile? SavedProfile(WorkspaceTab tab) =>
        tab.Identity.ProfileId is Guid id ? Profiles.FirstOrDefault(profile => profile.Id == id) : null;

    /// <summary>The host and port Try again would connect to: the saved profile's, or the tab's own without one.</summary>
    private (string Host, int Port) RecoveryEndpoint(WorkspaceTab tab) =>
        SavedProfile(tab) is { } saved ? (saved.Host, saved.Port) : (tab.Identity.Host, tab.Identity.Port);

    // B13: the gateway Try again would use: the saved profile's, or the tab's own without one.
    private bool RecoversThroughGateway(WorkspaceTab tab) =>
        (SavedProfile(tab) is { } saved ? saved.Gateway : tab.Identity.Gateway) is not null;

    private bool CanRecover(WorkspaceTab tab) =>
        Tabs.Contains(tab) && !tab.PendingClose && tab.Snapshot?.State == RdpSessionState.Failed;

    private string? EditUnavailableReason(WorkspaceTab tab) =>
        tab.Identity.IsTransient ? "Quick Connect sessions have no saved profile to edit."
        : SavedProfile(tab) is null ? "This connection's saved profile was removed, so there's nothing to edit."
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
            result = new(NameCheck.Failed, PortCheck.Failed);
        }
        if (!ReferenceEquals(tab.Recovery.Check, check))
        {
            return;
        }
        tab.Recovery.Check = null;
        tab.Recovery.Results = ConnectionRecovery.Describe(result, port);
        ShowRecovery(tab, announce: true);
    }

    private void StartWaiting(WorkspaceTab tab)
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
        tab.Recovery.Results = null;
        wait.Progress += attemptStarted =>
        {
            if (!ReferenceEquals(tab.Recovery.Wait, wait))
            {
                return;
            }
            if (wait.LastResult is { } last)
            {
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
            ? ConnectionRecovery.Waiting(SessionLabel(tab), wait.Attempts, wait.Elapsed)
            : null;
        view.ShowRecovery(tab.Recovery.Results, waiting, tab.Recovery.Check is not null, EditUnavailableReason(tab), announce);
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
