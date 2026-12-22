using System.Windows;
using System.Windows.Threading;

namespace RDCM;

/// <summary>B18: how long each session has been connected, in its tab's tooltip and, for the current tab, in the status bar.</summary>
public partial class MainWindow
{
    private static readonly TimeSpan SessionDurationRefresh = TimeSpan.FromSeconds(15);

    /// <summary>Runs only while the current tab is connected, so the status bar's duration stays current.</summary>
    private DispatcherTimer? _sessionDurationTimer;

    /// <summary>
    /// The start of the tab's connection: set when it connects, kept while Remote Desktop reconnects it automatically
    /// (the remote session goes on), cleared by anything else. Held in memory only.
    /// </summary>
    private void TrackConnectionStart(WorkspaceTab tab, RdpSessionState state) =>
        tab.ConnectedSince = state switch
        {
            RdpSessionState.Connected => tab.ConnectedSince ?? RecoveryClock.Now,
            RdpSessionState.AutoReconnecting => tab.ConnectedSince,
            _ => null
        };

    /// <summary>How long the tab has been connected, or null when it isn't connected now.</summary>
    private TimeSpan? SessionDuration(WorkspaceTab tab) =>
        tab.Snapshot?.State == RdpSessionState.Connected && tab.ConnectedSince is { } since
            ? TimeSpan.FromTicks(Math.Max(0, (RecoveryClock.Now - since).Ticks))
            : null;

    /// <summary>The tab's tooltip as it opens: its name when the tab shortens it, its address, user and group, then how long it has been connected.</summary>
    private string SessionToolTip(WorkspaceTab tab) =>
        (tab.HeaderLabel.IsShortened ? tab.HeaderLabel.FullName + "\n" : "") + WorkspaceTab.Describe(tab.Identity) + (SessionDuration(tab) is { } duration ? $"\nConnected for {FormatDuration(duration)}" : "");

    private static string FormatDuration(TimeSpan duration) => duration switch
    {
        { TotalMinutes: < 1 } => "less than a minute",
        { TotalHours: < 1 } => $"{duration.Minutes} min",
        { TotalDays: < 1 } => $"{duration.Hours} h {duration.Minutes:00} min",
        _ => $"{(int)duration.TotalDays} d {duration.Hours} h"
    };

    /// <summary>The status bar's session counts, and how long the current tab has been connected.</summary>
    private void UpdateSessionSummary()
    {
        var open = Tabs.Count(tab => tab.Snapshot?.State != RdpSessionState.Disposed);
        var connected = Tabs.Count(tab => !tab.PendingClose && tab.Snapshot?.State == RdpSessionState.Connected);
        var connecting = Tabs.Count(tab => !tab.PendingClose && tab.Snapshot?.State is RdpSessionState.Created or RdpSessionState.Connecting or RdpSessionState.Reconnecting or RdpSessionState.AutoReconnecting);
        // One that waits for its computer connects by itself, so it isn't counted as failed.
        var waiting = Tabs.Count(tab => !tab.PendingClose && tab.Recovery.Wait is not null);
        var failed = Tabs.Count(tab => !tab.PendingClose && tab.Snapshot?.State == RdpSessionState.Failed && tab.Recovery.Wait is null);
        var current = CurrentTab is { PendingClose: false } tab ? SessionDuration(tab) : null;
        SessionSummaryText.Text = open == 0
            ? "No open sessions"
            : $"{open} session{(open == 1 ? "" : "s")} · {connected} connected" +
              (connecting > 0 ? $" · {connecting} connecting" : "") +
              (waiting > 0 ? $" · {waiting} waiting" : "") +
              (failed > 0 ? $" · {failed} failed" : "") +
              (current is { } duration ? $" · current tab connected for {FormatDuration(duration)}" : "");
        // Never started again once the window has closed (it no longer has a presentation source).
        if (current is null || PresentationSource.FromVisual(this) is null)
        {
            _sessionDurationTimer?.Stop();
            return;
        }
        if (_sessionDurationTimer is null)
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = SessionDurationRefresh };
            timer.Tick += (_, _) => UpdateSessionSummary();
            Closed += (_, _) => timer.Stop();
            _sessionDurationTimer = timer;
        }
        if (!_sessionDurationTimer.IsEnabled)
        {
            _sessionDurationTimer.Start();
        }
    }
}
