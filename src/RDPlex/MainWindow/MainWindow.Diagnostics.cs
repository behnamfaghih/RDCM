using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace RDCM;

/// <summary>
/// E2: the opt-in diagnostic log, kept in a Logs folder beside the preferences file, and E3's fatal exit. The log is
/// attached to <see cref="AppLog"/> only while the preference is on, and its redactor follows the saved connections and
/// open sessions.
/// </summary>
public partial class MainWindow
{
    private DiagnosticLog _diagnosticLog = null!;
    private bool _redactionQueued;

    /// <summary>Opens a folder in File Explorer. Replaced by checks, which must never open Explorer.</summary>
    internal Action<string> OpenFolder { get; set; } = folder =>
        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true })?.Dispose();

    internal string DiagnosticsFolder => _diagnosticLog.Folder;

    private void InitializeDiagnosticLog()
    {
        _diagnosticLog = new DiagnosticLog(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_settingsStore.FilePath))!, "Logs"));
        _profiles.CollectionChanged += Profiles_DiagnosticRedaction;
        Tabs.CollectionChanged += Tabs_DiagnosticRedaction;
        Closed += (_, _) => AppLog.Detach(_diagnosticLog);
        ApplyDiagnosticLog();
    }

    private void ApplyDiagnosticLog()
    {
        if (_settings.DiagnosticLogEnabled)
        {
            UpdateDiagnosticRedaction();
            AppLog.Attach(_diagnosticLog);
        }
        else
        {
            AppLog.Detach(_diagnosticLog);
        }
    }

    /// <summary>Settings: turns the log on or off at once and saves the choice.</summary>
    internal void SetDiagnosticLog(bool enabled)
    {
        if (_settings.DiagnosticLogEnabled == enabled) return;
        if (!enabled) AppLog.Information("Diagnostic log turned off.");
        _settings.DiagnosticLogEnabled = enabled;
        ApplyDiagnosticLog();
        if (enabled) AppLog.Information($"Diagnostic log turned on. RDPlex {typeof(MainWindow).Assembly.GetName().Version}, {Environment.OSVersion.VersionString}.");
        SavePreferences(enabled ? "Diagnostic log turned on" : "Diagnostic log turned off");
    }

    /// <summary>Settings: opens the Logs folder, creating it if needed. Returns a message when it can't.</summary>
    internal string? OpenDiagnosticsFolder()
    {
        if (IsDemo) return "Opening folders in File Explorer is unavailable in the demo.";
        try
        {
            Directory.CreateDirectory(_diagnosticLog.Folder);
            OpenFolder(_diagnosticLog.Folder);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            AppLog.Warning("The diagnostics folder couldn't be opened.", exception);
            return $"RDPlex couldn't open the diagnostics folder. You can open it yourself: {_diagnosticLog.Folder}";
        }
    }

    // New and changed identities are protected synchronously, before anything else can log them. Bulk changes (load,
    // import, restore, undo, bulk remove) arrive as one Reset through ReplaceAll and are rebuilt once, at once; bulk edits
    // and moves change profiles in place and protect all their new values once, in ApplyBulkChange. Removals
    // only leave extra values hidden, so dropping them waits for one coalesced rebuild.
    private void Profiles_DiagnosticRedaction(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_settings.DiagnosticLogEnabled) return;
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            UpdateDiagnosticRedaction();
            return;
        }
        if (e.NewItems is { Count: > 0 } added) ProtectDiagnosticIdentities(added.OfType<ConnectionProfile>());
        if (e.OldItems is { Count: > 0 }) QueueDiagnosticRedaction();
    }

    private void Tabs_DiagnosticRedaction(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var tab in e.OldItems?.OfType<WorkspaceTab>() ?? []) tab.PropertyChanged -= Tab_DiagnosticIdentityChanged;
        foreach (var tab in e.NewItems?.OfType<WorkspaceTab>() ?? []) tab.PropertyChanged += Tab_DiagnosticIdentityChanged;
        if (!_settings.DiagnosticLogEnabled) return;
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            UpdateDiagnosticRedaction();
            return;
        }
        if (e.NewItems is { Count: > 0 } added) ProtectDiagnosticIdentities(sessions: added.OfType<WorkspaceTab>().Select(tab => tab.Identity));
        if (e.OldItems is { Count: > 0 }) QueueDiagnosticRedaction();
    }

    // A session's identity changes in place (reconnect with an edited profile); the tab raises this before any later entry.
    private void Tab_DiagnosticIdentityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkspaceTab.Identity) && sender is WorkspaceTab tab)
            ProtectDiagnosticIdentities(sessions: [tab.Identity]);
    }

    /// <summary>Adds identities to the current redactor at once; values are never removed here.</summary>
    internal void ProtectDiagnosticIdentities(IEnumerable<ConnectionProfile>? profiles = null, IEnumerable<SessionIdentity>? sessions = null)
    {
        if (_settings.DiagnosticLogEnabled && _diagnosticLog is not null)
            _diagnosticLog.Redactor = _diagnosticLog.Redactor.Including(profiles ?? [], sessions ?? []);
    }

    /// <summary>Copies edited values into a saved profile in place, protecting the new values first.</summary>
    internal void ApplyProfileValues(ConnectionProfile source, ConnectionProfile target)
    {
        ProtectDiagnosticIdentities([source]);
        CopyProfile(source, target);
    }

    // Drops values no longer in use, once, after a burst of removals.
    private void QueueDiagnosticRedaction()
    {
        if (!_settings.DiagnosticLogEnabled || _redactionQueued) return;
        _redactionQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _redactionQueued = false;
            UpdateDiagnosticRedaction();
        });
    }

    private void UpdateDiagnosticRedaction()
    {
        if (_settings.DiagnosticLogEnabled)
            _diagnosticLog.Redactor = DiagnosticRedactor.ForWorkspace(Profiles, Tabs.Select(tab => tab.Identity));
    }

    /// <summary>E3: an unexpected error is closing RDCM, so closing doesn't ask about active sessions.</summary>
    internal void PrepareForFatalExit()
    {
        _allowClose = true;
        _closingAfterFatalError = true;
    }
}
