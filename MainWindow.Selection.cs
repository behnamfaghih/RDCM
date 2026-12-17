using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;

namespace RDCM;

/// <summary>
/// A3: Shift and Ctrl selection in the connection list, its "N selected" announcement, and the bulk edit and bulk
/// remove that go through the review and a recovery point. Open sessions are never closed or reconnected here.
/// </summary>
public partial class MainWindow
{
    /// <summary>Every selected connection, in the order of <see cref="Profiles"/> (not always the order on screen).</summary>
    private IReadOnlyList<ConnectionProfile> SelectedProfiles
    {
        get
        {
            var selected = ConnectionsList.SelectedItems.OfType<ConnectionProfile>().ToHashSet();
            return selected.Count < 2 ? selected.ToArray() : Profiles.Where(selected.Contains).ToArray();
        }
    }

    /// <summary>Go to… explains a single-connection command only while several are selected; with none it stays hidden.</summary>
    private string? SingleSelectionReason() =>
        ConnectionsList.SelectedItems.Count > 1 ? ProfileSelection.SingleOnlyReason(ConnectionsList.SelectedItems.Count) : null;

    private void UpdateSelectionAnnouncement(int count)
    {
        var text = ProfileSelection.Announcement(count);
        if (SelectionCountText.Text == text) return;
        SelectionCountText.Text = text;
        SelectionCountText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length > 0)
        {
            UIElementAutomationPeer.CreatePeerForElement(SelectionCountText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void BulkEdit_Click(object sender, RoutedEventArgs e) => BulkEditSelected();

    private void BulkEditSelected()
    {
        var selected = SelectedProfiles;
        if (selected.Count < 2 || !CanModifyProfiles()) return;
        var dialog = new BulkEditDialog(selected, Profiles.Select(profile => profile.Group)) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Edit is not { IsEmpty: false } edit) return;
        var ids = selected.Select(profile => profile.Id).ToArray();
        ReviewBulkChange(() => _store.PreviewBulkEdit(Profiles, ids, edit), "Edit unavailable");
    }

    private void MoveToGroup_Click(object sender, RoutedEventArgs e) => MoveSelectedToGroup();

    private void CopyAddress_Click(object sender, RoutedEventArgs e) => CopySelectedAddresses();

    /// <summary>A21 test seam: replaces the clipboard, so checks never touch the user's.</summary>
    internal Action<string> ClipboardWriter { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>A21: the selected connections' addresses as the list shows them, one per line in the order on screen.</summary>
    private void CopySelectedAddresses()
    {
        // The list's items follow its view (groups, Recent's order), which Profiles doesn't.
        var chosen = ConnectionsList.SelectedItems.OfType<ConnectionProfile>().ToHashSet();
        var selected = ConnectionsList.Items.OfType<ConnectionProfile>().Where(chosen.Contains).ToList();
        if (selected.Count == 0) return;
        try
        {
            ClipboardWriter(string.Join(Environment.NewLine, selected.Select(profile => profile.Address)));
        }
        catch (System.Runtime.InteropServices.ExternalException exception)
        {
            AppLog.Warning("Copying connection addresses failed.", exception);
            StatusText.Text = "Couldn't copy the address because another app is using the clipboard. Try again.";
            return;
        }
        StatusText.Text = selected.Count == 1 ? $"Copied {selected[0].Address}" : $"Copied {selected.Count} addresses";
    }

    /// <summary>A17: Move to group… for one or many selected connections, through the review and a recovery point.</summary>
    private void MoveSelectedToGroup()
    {
        var selected = SelectedProfiles;
        if (selected.Count == 0 || !CanModifyProfiles()) return;
        var dialog = new MoveToGroupDialog(selected, GroupPath.Tree(Profiles.Select(profile => profile.Group))) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Group is not { } group) return;
        var ids = selected.Select(profile => profile.Id).ToArray();
        ReviewBulkChange(() => _store.PreviewMoveToGroup(Profiles, ids, group), "Move unavailable");
    }

    /// <summary>A8: copies a template's values into the connections selected when Template Manager opened, through the review and a recovery point.</summary>
    private void ApplyTemplateToSelected(ConnectionTemplate template, IReadOnlyList<ConnectionProfile> selected)
    {
        if (selected.Count == 0 || !CanModifyProfiles()) return;
        var ids = selected.Select(profile => profile.Id).ToArray();
        ReviewBulkChange(() => _store.PreviewApplyTemplate(Profiles, ids, template), "Template unavailable");
    }

    private void BulkRemoveSelected()
    {
        var selected = SelectedProfiles;
        if (selected.Count == 0 || !CanModifyProfiles()) return;
        var ids = selected.Select(profile => profile.Id).ToArray();
        ReviewBulkChange(() => _store.PreviewBulkRemove(Profiles, ids), "Remove unavailable");
    }

    /// <summary>Reviews a bulk plan; Apply runs only what was reviewed, against the revision it was reviewed for.</summary>
    private void ReviewBulkChange(Func<ProfileChangePlan> preview, string unavailableTitle)
    {
        try
        {
            var review = new ProfileReviewDialog(preview()) { Owner = this };
            if (review.ShowDialog() == true && review.Plan is { CanApply: true } plan)
            {
                ApplyBulkChange(plan);
            }
        }
        catch (ArgumentException exception)
        {
            ChoiceDialog.ShowMessage(this, unavailableTitle, exception.Message, ChoiceDialogKind.Warning);
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(this, "Profiles changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(this, unavailableTitle,
                "The current profiles could not be read or verified. Check file access and try again.", ChoiceDialogKind.Warning);
        }
    }

    private void ApplyBulkChange(ProfileChangePlan plan)
    {
        // The list must still be the one that was reviewed; otherwise nothing is written.
        if (Profiles.Count != plan.Before.Count || Profiles.Where((profile, index) => profile.Id != plan.Before[index].Id).Any())
        {
            ChoiceDialog.ShowMessage(this, "Profiles changed",
                "The connection list changed while you were reviewing. Nothing was saved. Select the connections and try again.",
                ChoiceDialogKind.Warning);
            return;
        }
        var before = CaptureBeforeChange();
        try
        {
            ForgetUndo();
            // One redactor rebuild for the whole change, before anything is written or logged.
            ProtectDiagnosticIdentities(plan.After);
            _store.Apply(plan);
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(this, "Profiles changed", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (NotSupportedException exception)
        {
            ChoiceDialog.ShowMessage(this, "Profile change could not be saved", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(this, "Profile change could not be saved",
                "RDCM could not save the profiles and their recovery point. Check file access and free disk space, then try again.",
                ChoiceDialogKind.Error);
            return;
        }

        _profilesLoaded = true;
        _workspaceProfilesSkipped = false;
        var changed = plan.ChangedIds.ToHashSet();
        if (plan.Kind == ProfileChangeKind.BulkRemove)
        {
            // Open sessions stay connected, as with Remove; keep sessions. Favourites and Recent drop the removed profiles.
            _profiles.ReplaceAll(Profiles.Where(profile => !changed.Contains(profile.Id)).ToArray());
            if (_favoriteIds.Overlaps(changed))
            {
                _favoriteIds = _favoriteIds.Where(id => !changed.Contains(id)).ToHashSet();
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteIds)));
            }
            _settings.RecentConnections = _settings.RecentConnections.Where(recent => !changed.Contains(recent.ProfileId)).ToList();
            UpdateRecentRanks();
            RefreshProfileView();
            UpdateWorkspace();
            UpdateSelectionCommands();
            var removed = $"Removed {changed.Count} profile(s). A recovery point was saved; open sessions stay connected.";
            // A failed preferences save keeps its message; Ctrl+Z still undoes the removal.
            OfferUndo($"removed {changed.Count} connection(s)", before, SavePreferences(removed) ? removed : null);
        }
        else
        {
            var reconnect = 0;
            for (var index = 0; index < Profiles.Count; index++)
            {
                var current = Profiles[index];
                if (!changed.Contains(current.Id)) continue;
                var updated = plan.After[index];
                var connectionChanged = current.Group != updated.Group || current.Username != updated.Username ||
                    (current.LocalResources ?? RdpLocalResources.Defaults) != (updated.LocalResources ?? RdpLocalResources.Defaults);
                // plan.After was protected once above; protecting each copy would rebuild the whole redactor per profile.
                CopyProfile(updated, current);
                if (!connectionChanged) continue;
                // As the editor's Save; keep session: open sessions keep their settings and offer a reconnect.
                foreach (var tab in Tabs.Where(tab => tab.Identity.ProfileId == current.Id && tab.Session is { HasActiveSession: true }))
                {
                    tab.ProfileChanged = true;
                    reconnect++;
                }
            }
            var selected = Profiles.Where(profile => changed.Contains(profile.Id)).ToArray();
            RefreshProfileView();
            UpdateRecentRanks();
            ConnectionsList.SelectedItems.Clear();
            foreach (var profile in selected) ConnectionsList.SelectedItems.Add(profile);
            UpdateSelectionCommands();
            var moved = plan is { Kind: ProfileChangeKind.MoveToGroup, TargetGroup: { } target } ? target : null;
            OfferUndo(plan is { Kind: ProfileChangeKind.ApplyTemplate, TemplateName: { } template }
                    ? $"Applied template “{template}” to {changed.Count} profile(s). A recovery point was saved."
                    : moved is null ? $"changed {changed.Count} connection(s)" : $"moved {changed.Count} connection(s) to “{moved}”", before,
                (moved is null
                    ? $"Changed {changed.Count} profile(s). A recovery point was saved."
                    : $"Moved {changed.Count} connection(s) to “{moved}”. A recovery point was saved.") +
                (reconnect > 0 ? " Open sessions keep their settings; reconnect to apply." : ""));
        }
        ReportKeptNewerConnections(this);
    }
}
