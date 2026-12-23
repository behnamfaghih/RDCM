using System.ComponentModel;
using System.Windows;

namespace RDCM;

public partial class MainWindow
{
    private WorkspaceBackupDialog? _workspaceBackupDialog;
    private bool _resumeCloseAfterBackup;
    private bool _workspaceProfilesSkipped;

    private void WorkspaceBackup_Click(object sender, RoutedEventArgs e) => ShowWorkspaceBackup();

    internal void ShowWorkspaceBackup(Func<Func<CancellationToken, WorkspaceBackupSnapshot>, WorkspaceBackupDialog>? createDialog = null)
    {
        if (DemoFilesUnavailable()) return;
        if (_workspaceBackupDialog is { } running)
        {
            running.Activate();
            return;
        }
        var dialog = createDialog?.Invoke(CaptureWorkspaceBackup) ?? new WorkspaceBackupDialog(CaptureWorkspaceBackup);
        // It stays open while other windows are used, so it belongs to the main window, not to a session window that can close.
        dialog.Owner = this;
        dialog.LastBackup = _settings.LastBackupAt;
        dialog.BackedUp = takenAt =>
        {
            _settings.LastBackupAt = takenAt;
            SavePreferences();
        };
        _workspaceBackupDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            _workspaceBackupDialog = null;
            if (!_resumeCloseAfterBackup) return;
            _resumeCloseAfterBackup = false;
            Dispatcher.InvokeAsync(Close);
        };
        dialog.Show();
    }

    internal WorkspaceBackupSnapshot CaptureWorkspaceBackup(CancellationToken cancellation)
    {
        Dispatcher.VerifyAccess();
        if (!_profilesLoaded || _workspaceProfilesSkipped)
            throw WorkspaceBackupSnapshot.Invalid("Some connections could not be loaded. Resolve the connection recovery or validation issue before backing up.");
        return WorkspaceBackupCapture.Take(_store, _settingsStore, _templateStore, _savedViewStore, Profiles, _savedViews,
            _settings.Appearance, IsCompactList, _settings.SidebarCollapsed, _collapsedGroups, _favoriteIds,
            _settings.PinnedViews ?? [], _settings.ConfirmProductionConnections, _settings.ReopenSessionsAtStartup, _settings.ArrowKeysLeaveSession, cancellation);
    }

    private bool DeferCloseForWorkspaceBackup(CancelEventArgs e)
    {
        if (_workspaceBackupDialog?.DeferOwnerClose() != true) return false;
        e.Cancel = true;
        _resumeCloseAfterBackup = true;
        return true;
    }
}
