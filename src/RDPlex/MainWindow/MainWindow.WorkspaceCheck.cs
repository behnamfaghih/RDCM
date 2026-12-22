using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace RDCM;

/// <summary>
/// A18: Check workspace… runs the local check on what is already loaded and shows its findings in the profile review.
/// Nothing is written unless fixes are applied: connection fixes go through a recovery point (and Ctrl+Z), and view
/// removals through the saved views store, which refuses views changed elsewhere. No computer is contacted.
/// </summary>
public partial class MainWindow
{
    private CancellationTokenSource? _workspaceCheckCancellation;

    /// <summary>The scan the command runs off the UI thread. Checks substitute it to pause a real scan part-way.</summary>
    internal Func<WorkspaceCheckInput, CancellationToken, WorkspaceCheckResult> WorkspaceCheckRunner { get; set; } = WorkspaceCheck.Run;

    /// <summary>A scan is running; it ends before the review opens.</summary>
    internal bool IsCheckingWorkspace => _workspaceCheckCancellation is not null;

    /// <summary>Esc, or closing RDCM, stops a running check; nothing has been written by then.</summary>
    private bool CancelWorkspaceCheck()
    {
        if (_workspaceCheckCancellation is not { IsCancellationRequested: false } running) return false;
        running.Cancel();
        return true;
    }

    private async void CheckWorkspace()
    {
        if (_workspaceCheckCancellation is not null || !CanModifyProfiles()) return;
        var viewsUnavailable = false;
        try
        {
            _savedViews = _savedViewStore.Load();
            UpdatePinnedViews();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            viewsUnavailable = true;
        }

        // The scan reads copies, so the window stays usable; the review is refused if any input changed meanwhile.
        var snapshot = Profiles.Select(profile => profile.Copy()).ToArray();
        static RecentConnection[] CopyDates(IEnumerable<RecentConnection>? dates) =>
            (dates ?? []).Select(date => new RecentConnection { ProfileId = date.ProfileId, LastConnected = date.LastConnected }).ToArray();
        var input = new WorkspaceCheckInput(snapshot, viewsUnavailable ? Array.Empty<SavedView>() : _savedViews.ToArray(),
            _favoriteIds.ToArray(), CopyDates(_settings.RecentConnections), DateTimeOffset.Now)
        {
            ViewsUnavailable = viewsUnavailable,
            ConnectionDates = CopyDates(_settings.ConnectionDates),
            ConnectionDatesSince = _settings.ConnectionDatesSince
        };
        using var cancellation = new CancellationTokenSource();
        _workspaceCheckCancellation = cancellation;
        void CancelOnClose(object? sender, EventArgs e) => cancellation.Cancel();
        Closed += CancelOnClose;
        var previousStatus = StatusText.Text;
        StatusText.Text = "Checking the workspace… Press Esc to cancel.";
        WorkspaceCheckResult result;
        try
        {
            var runner = WorkspaceCheckRunner;
            result = await Task.Run(() => runner(input, cancellation.Token), cancellation.Token);
            // Escape can arrive after the worker finishes but before the dispatcher resumes.
            cancellation.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) StatusText.Text = "Workspace check cancelled. Nothing was changed.";
            return;
        }
        finally
        {
            Closed -= CancelOnClose;
            _workspaceCheckCancellation = null;
        }
        if (!IsLoaded || !IsVisible) return;
        StatusText.Text = previousStatus;
        if (!SameCheckInputs(input))
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Workspace changed",
                "Connections, connection history, favourites or saved views changed while they were being checked. Nothing was saved. Run the workspace check again.",
                ChoiceDialogKind.Warning);
            return;
        }

        try
        {
            var review = new ProfileReviewDialog(_store.PreviewWorkspaceCheck(Profiles, result)) { Owner = DialogOwner };
            if (review.ShowDialog() == true && review.Plan is { CanApply: true } plan)
            {
                ApplyWorkspaceFixes(plan);
            }
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Workspace check unavailable",
                "The current connections could not be read or verified. Check file access and try again.", ChoiceDialogKind.Warning);
        }
    }

    // Everything the findings depend on, compared with the copies the scan read: a connection made, a favourite toggled
    // or a view saved during the scan makes the result stale.
    private bool SameCheckInputs(WorkspaceCheckInput input)
    {
        static bool SameDates(IReadOnlyList<RecentConnection> current, IReadOnlyList<RecentConnection> scanned) =>
            current.Count == scanned.Count && current.Zip(scanned).All(pair =>
                pair.First.ProfileId == pair.Second.ProfileId && pair.First.LastConnected == pair.Second.LastConnected);
        return SameCheckedValues(input.Profiles) &&
               SameDates(_settings.RecentConnections, input.Recents) &&
               SameDates(_settings.ConnectionDates ?? [], input.ConnectionDates) &&
               _settings.ConnectionDatesSince == input.ConnectionDatesSince &&
               _favoriteIds.SetEquals(input.Favourites) &&
               (input.ViewsUnavailable || _savedViews.SequenceEqual(input.Views));
    }

    // The profile values the findings depend on, compared with the copies the scan read.
    private bool SameCheckedValues(IReadOnlyList<ConnectionProfile> snapshot) =>
        Profiles.Count == snapshot.Count && Profiles.Select((profile, index) => (profile, checkedCopy: snapshot[index])).All(pair =>
            pair.profile.Id == pair.checkedCopy.Id && pair.profile.Port == pair.checkedCopy.Port &&
            string.Equals(pair.profile.Name, pair.checkedCopy.Name, StringComparison.Ordinal) &&
            string.Equals(pair.profile.Host, pair.checkedCopy.Host, StringComparison.Ordinal) &&
            string.Equals(pair.profile.Username, pair.checkedCopy.Username, StringComparison.Ordinal) &&
            string.Equals(pair.profile.Group, pair.checkedCopy.Group, StringComparison.Ordinal) &&
            ReferenceEquals(pair.profile.Tags, pair.checkedCopy.Tags));

    private void ApplyWorkspaceFixes(ProfileChangePlan plan)
    {
        // The list must still be the one that was checked; otherwise nothing is written.
        if (Profiles.Count != plan.Before.Count || Profiles.Where((profile, index) => profile.Id != plan.Before[index].Id).Any())
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed",
                "The connection list changed while you were reviewing. Nothing was saved. Run the workspace check again.",
                ChoiceDialogKind.Warning);
            return;
        }

        var messages = new List<string>();
        (ConnectionProfile[] Profiles, Guid[] Favourites, RecentConnection[] Recents)? before = null;
        if (plan.ChangesProfiles)
        {
            before = CaptureBeforeChange();
            try
            {
                ForgetUndo();
                ProtectDiagnosticIdentities(plan.After);
                _store.Apply(plan);
            }
            catch (ProfileSourceChangedException exception)
            {
                ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
                return;
            }
            catch (NotSupportedException exception)
            {
                ChoiceDialog.ShowMessage(DialogOwner, "Fixes could not be saved", exception.Message, ChoiceDialogKind.Warning);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                ChoiceDialog.ShowMessage(DialogOwner, "Fixes could not be saved",
                    "RDPlex could not save the connections and their recovery point. Check file access and free disk space, then try again.",
                    ChoiceDialogKind.Error);
                return;
            }

            _profilesLoaded = true;
            _workspaceProfilesSkipped = false;
            var removed = plan.RemovedIds.ToHashSet();
            var changed = plan.ChangedIds.ToHashSet();
            var after = plan.After.ToDictionary(profile => profile.Id);
            foreach (var current in Profiles.Where(profile => changed.Contains(profile.Id)))
            {
                var updated = after[current.Id];
                var groupChanged = current.Group != updated.Group;
                CopyProfile(updated, current);
                // As a bulk edit: open sessions keep their settings and offer a reconnect.
                if (!groupChanged) continue;
                foreach (var tab in Tabs.Where(tab => tab.Identity.ProfileId == current.Id && tab.Session is { HasActiveSession: true }))
                    tab.ProfileChanged = true;
            }
            if (removed.Count > 0)
            {
                // As Remove: open sessions stay connected; Favourites and Recent drop the removed profiles.
                _profiles.ReplaceAll(Profiles.Where(profile => !removed.Contains(profile.Id)).ToArray());
                if (_favoriteIds.Overlaps(removed))
                {
                    _favoriteIds = _favoriteIds.Where(id => !removed.Contains(id)).ToHashSet();
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteIds)));
                }
                _settings.RecentConnections = _settings.RecentConnections.Where(recent => !removed.Contains(recent.ProfileId)).ToList();
            }
            UpdateRecentRanks();
            RefreshProfileView();
            UpdateWorkspace();
            UpdateSelectionCommands();
            messages.Add($"Fixed {changed.Count + removed.Count} connection(s). A recovery point was saved.");
        }

        if (plan.RemovedViewIds.Count > 0)
        {
            var gone = plan.RemovedViewIds.ToHashSet();
            var remaining = _savedViews.Where(view => !gone.Contains(view.Id)).ToArray();
            var count = _savedViews.Count - remaining.Length;
            try
            {
                _savedViewStore.Save(remaining);
                _savedViews = remaining;
                UpdatePinnedViews();
                if (_activeSavedView is { } active && gone.Contains(active.Id))
                {
                    _activeSavedView = null;
                    UpdateSavedViewIndicator();
                }
                messages.Add($"Removed {count} saved view(s).");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                ChoiceDialog.ShowMessage(DialogOwner, "Saved views were not changed", SavedViewsDialog.StoreError(exception), ChoiceDialogKind.Warning);
            }
        }

        var message = messages.Count == 0 ? null : string.Join(" ", messages);
        if (before is { } previous)
        {
            // A failed preferences save keeps its message; Ctrl+Z still undoes the connection fixes, not view removals.
            var saved = plan.RemovedIds.Count == 0 || SavePreferences(message);
            OfferUndo("workspace check fixes", previous, saved ? message : null);
        }
        else if (message is not null)
        {
            StatusText.Text = message;
        }
        ReportKeptNewerConnections(this);
    }
}
