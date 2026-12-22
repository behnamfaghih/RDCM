using System.ComponentModel;
using System.IO;
using System.Text.Json;

namespace RDCM;

/// <summary>
/// A20 (TD-10): one undo step for the last profile change (add, edit, remove, import, bulk edit, move to group). Ctrl+Z,
/// the command palette or the status bar's Undo put the previous list back through a plan with a recovery point first,
/// and only while the connections file is still the one that change saved. There is no redo, and nothing survives a restart.
/// </summary>
public partial class MainWindow
{
    private ProfileUndo? _undo;

    /// <summary>A copy of the list and references before a change, taken before anything is written.</summary>
    private (ConnectionProfile[] Profiles, Guid[] Favourites, RecentConnection[] Recents) CaptureBeforeChange() =>
        (Profiles.Select(profile => profile.Copy()).ToArray(), _favoriteIds.ToArray(),
            _settings.RecentConnections.Select(recent => new RecentConnection { ProfileId = recent.ProfileId, LastConnected = recent.LastConnected }).ToArray());

    /// <summary>
    /// Offers Undo for the change just saved, and shows <paramref name="message"/> with an Undo action. Without a message
    /// (for example when a session starts next and reports its own status) Ctrl+Z still undoes the change.
    /// </summary>
    private void OfferUndo(string description, (ConnectionProfile[] Profiles, Guid[] Favourites, RecentConnection[] Recents) before,
        string? message)
    {
        _undo = ProfileUndo.Capture(_store, description, before.Profiles, before.Favourites, before.Recents);
        if (message is null) return;
        if (_undo is null)
        {
            StatusText.Text = message;
            return;
        }
        SetStatus(message, "Undo", $"Undo the last change ({description})", UndoLastProfileChange);
    }

    /// <summary>Any other write to the connections file ends the undo step.</summary>
    private void ForgetUndo() => _undo = null;

    private void UndoLastProfileChange()
    {
        if (_undo is not { } undo || !_profilesLoaded) return;
        ProfileChangePlan plan;
        try
        {
            plan = _store.PreviewUndo(Profiles, undo);
        }
        catch (Exception exception) when (exception is ProfileUndoUnavailableException or ProfileSourceChangedException)
        {
            _undo = null;
            StatusText.Text = new ProfileUndoUnavailableException().Message;
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "Undo couldn't check the saved connections. Check file access and try again.";
            return;
        }
        if (!plan.CanApply)
        {
            _undo = null;
            StatusText.Text = "There is nothing to undo: the connections already match.";
            return;
        }

        try
        {
            ProtectDiagnosticIdentities(plan.After);
            _store.Apply(plan);
        }
        catch (ProfileSourceChangedException)
        {
            _undo = null;
            StatusText.Text = new ProfileUndoUnavailableException().Message;
            return;
        }
        catch (NotSupportedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Undo could not be saved", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Undo could not be saved",
                "RDPlex could not save the profiles and their recovery point. Check file access and free disk space, then try again.",
                ChoiceDialogKind.Error);
            return;
        }
        _undo = null;

        var selectedIds = SelectedProfiles.Select(profile => profile.Id).ToHashSet();
        var previous = Profiles.ToDictionary(profile => profile.Id);
        var restoredIds = plan.After.Select(profile => profile.Id).Where(id => !previous.ContainsKey(id)).ToHashSet();
        // As the editor's Save; keep session: open sessions keep their settings and offer a reconnect.
        foreach (var profile in plan.After)
        {
            if (!previous.TryGetValue(profile.Id, out var current) || !ConnectionSettingsDiffer(current, profile)) continue;
            foreach (var tab in Tabs.Where(tab => tab.Identity.ProfileId == profile.Id && tab.Session is { HasActiveSession: true }))
            {
                tab.ProfileChanged = true;
            }
        }
        _profiles.ReplaceAll(plan.After);
        _profilesLoaded = true;
        _workspaceProfilesSkipped = false;
        var (favourites, recents) = undo.RestoreReferences(_favoriteIds, _settings.RecentConnections, restoredIds);
        _favoriteIds = favourites;
        _settings.RecentConnections = recents;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteIds)));
        UpdateGroupLevels();
        UpdateRecentRanks();
        RefreshProfileView();
        UpdateWorkspace();
        ConnectionsList.SelectedItems.Clear();
        foreach (var profile in Profiles.Where(profile => selectedIds.Contains(profile.Id) || restoredIds.Contains(profile.Id)))
        {
            ConnectionsList.SelectedItems.Add(profile);
        }
        UpdateSelectionCommands();
        SavePreferences($"Undone: {undo.Description}. A recovery point was saved.");
        ReportKeptNewerConnections(this);
    }

    private static bool ConnectionSettingsDiffer(ConnectionProfile current, ConnectionProfile updated) =>
        current.Name != updated.Name || current.Host != updated.Host || current.Port != updated.Port ||
        current.Username != updated.Username || current.Group != updated.Group || current.AdminSession != updated.AdminSession || current.Gateway != updated.Gateway ||
        current.ReconnectAttempts != updated.ReconnectAttempts ||
        (current.LocalResources ?? RdpLocalResources.Defaults) != (updated.LocalResources ?? RdpLocalResources.Defaults);
}
