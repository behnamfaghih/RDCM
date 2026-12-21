using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Button = System.Windows.Controls.Button;

namespace RDCM;

public enum ConnectionListMode
{
    All,
    Favorites,
    Recent
}

/// <summary>Favourites, recent connections, list density, group expansion, and window placement.</summary>
public partial class MainWindow
{
    private const int RecentProfilesShownInWorkspace = 5;

    private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<Guid> _favoriteIds = [];
    private Dictionary<Guid, int> _recentRanks = [];
    private ConnectionListMode _listMode = ConnectionListMode.All;
    private bool _isCompactList;
    private bool _profilesLoaded;
    private bool _preferencesReady;

    /// <summary>Favourite profile ids; replaced (not mutated) on change so bindings refresh.</summary>
    public IReadOnlySet<Guid> FavoriteIds => _favoriteIds;

    public bool IsCompactList
    {
        get => _isCompactList;
        private set
        {
            if (_isCompactList == value)
            {
                return;
            }
            _isCompactList = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCompactList)));
        }
    }

    public IReadOnlyList<ConnectionProfile> RecentProfiles { get; private set; } = [];

    private void InitializePreferences()
    {
        _favoriteIds = [.. _settings.FavoriteProfileIds];
        _collapsedGroups.UnionWith(_settings.CollapsedGroups);
        ((GroupExpansionConverter)FindResource("GroupExpansionConverter")).CollapsedGroups = _collapsedGroups;
        UpdateRecentRanks();
        UpdateLastAttempts();
        IsCompactList = _settings.CompactConnectionList;
        CompactListToggle.IsChecked = IsCompactList;
        _preferencesReady = true;
    }

    private void RestoreWindowPlacement()
    {
        // Without a usable saved position, RDCM opens centred on the monitor with the mouse pointer (as CenterScreen
        // intends), sized for that monitor's DPI; WPF's CenterScreen would size it for the primary monitor's DPI.
        var placement = WindowPlacementSettings.Validate(_settings.MainWindow, MonitorLayout.GetMonitors(), MonitorLayout.GetSystemDpi())
            ?? (MonitorLayout.GetMonitorAtCursor() is { } monitor ? WindowPlacementSettings.CenteredOn(monitor, Width, Height) : null);
        if (placement is null)
        {
            return;
        }
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) => WindowPlacementService.Apply(this, placement);
    }

    private bool _sessionsReopened;
    // B11: connections a --connect request or the jump list asked for before the startup reopen ran.
    private readonly HashSet<Guid> _requestedBeforeReopen = [];
    // B11: requests that arrive while the reopen asks about a Production connection; they run after it.
    private bool _reopening;
    private readonly List<Guid> _requestsDuringReopen = [];
    // B11: set when RDCM closes after an unexpected error, so a session that keeps crashing it isn't reopened.
    private bool _closingAfterFatalError;

    /// <summary>
    /// B11: once, after the startup notices, opens a tab for each saved connection that had one when RDCM last closed,
    /// in the same order, as Connect does: a Production connection still asks first. Connections no longer saved, or
    /// already asked for by a --connect request, are skipped; a tab that request opened stays selected. The status bar
    /// says what happened, after the shown tab's own "Connecting to…".
    /// </summary>
    private void ReopenLastSessions()
    {
        if (_sessionsReopened) return;
        _sessionsReopened = true;
        if (IsDemo || !_profilesLoaded || !_settings.ReopenSessionsAtStartup || _settings.LastSessions is not { Count: > 0 } ids) return;
        var shown = WorkspaceTabs.SelectedItem;
        var saved = ids.Select(id => Profiles.FirstOrDefault(profile => profile.Id == id)).OfType<ConnectionProfile>().ToList();
        var wanted = saved.Where(profile => !_requestedBeforeReopen.Contains(profile.Id) &&
                                            !Tabs.Any(tab => tab.Identity.ProfileId == profile.Id)).ToList();
        _reopening = true;
        try
        {
            foreach (var profile in wanted) OpenTab(profile);
        }
        finally
        {
            _reopening = false;
        }
        if (shown is not null && WorkspaceTabs.Items.Contains(shown)) WorkspaceTabs.SelectedItem = shown;
        var reopened = saved.Count(profile => Tabs.Any(tab => tab.Identity.ProfileId == profile.Id));
        var missing = ids.Count - saved.Count;
        var summary = (reopened == ids.Count ? $"Reopened {reopened} session(s) from last time" : $"Reopened {reopened} of {ids.Count} session(s) from last time") +
                      (missing > 0 ? $". {missing} {(missing == 1 ? "is" : "are")} no longer saved." : "");
        Dispatcher.BeginInvoke(() => StatusText.Text = summary, System.Windows.Threading.DispatcherPriority.ContextIdle);
        // After the summary, so the connection asked for is the one shown and its status is the last word.
        foreach (var id in _requestsDuringReopen)
            Dispatcher.BeginInvoke(() => HandleConnectRequest(id), System.Windows.Threading.DispatcherPriority.ContextIdle);
        _requestsDuringReopen.Clear();
    }

    /// <summary>Saves preferences immediately. Failures are reported in the status bar, not as dialogs.</summary>
    private bool SavePreferences(string? success = null)
    {
        if (TrySaveSettings(out var error))
        {
            var kept = _settingsStore.PreservedNewerDataPath is { } path
                ? $"RDPlex kept the previous preferences file, which had details from a newer version, as {Path.GetFileName(path)} in the same folder."
                : null;
            if ((kept is null ? success : success is null ? kept : $"{success}. {kept}") is { } status) StatusText.Text = status;
            return true;
        }
        StatusText.Text = SettingsSaveMessage(error!, closing: false);
        AppLog.Warning("Saving preferences failed.", error);
        return false;
    }

    private bool TrySaveSettings(out Exception? error)
    {
        SyncSettingsFromState();
        try
        {
            _settingsStore.Save(_settings);
            if (_settingsStore.PreservedNewerDataPath is { } kept)
                AppLog.Information($"Preferences with newer details were kept as {Path.GetFileName(kept)} beside the preferences file.");
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SettingsSaveBlockedException)
        {
            error = exception;
            return false;
        }
    }

    private static string SettingsSaveMessage(Exception error, bool closing)
    {
        var outcome = closing ? "RDPlex couldn't save your preference changes."
            : "Preferences changed in this session, but RDPlex couldn't save them.";
        var action = error is SettingsSaveBlockedException blocked ? blocked.Message
            : closing ? "Check access to the preferences file before trying again."
            : "Check file access. RDPlex will retry when it closes.";
        return $"{outcome} {action}";
    }

    private void SyncSettingsFromState()
    {
        if (_profilesLoaded)
        {
            var existingIds = Profiles.Select(profile => profile.Id).ToHashSet();
            if (_favoriteIds.Any(id => !existingIds.Contains(id)))
            {
                _favoriteIds = _favoriteIds.Where(existingIds.Contains).ToHashSet();
            }
            // A9: a collapsed parent of nested groups is kept while any of its children exists.
            var existingGroups = GroupPath.Tree(Profiles.Select(profile => profile.Group)).Select(node => node.Path)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _collapsedGroups.IntersectWith(existingGroups);
            _settings.PruneProfileReferences(existingIds);
        }
        _settings.FavoriteProfileIds = [.. _favoriteIds];
        _settings.CollapsedGroups = [.. _collapsedGroups.Order(StringComparer.OrdinalIgnoreCase)];
        _settings.CompactConnectionList = IsCompactList;
    }

    private void ToggleFavorite(ConnectionProfile profile)
    {
        var favorites = new HashSet<Guid>(_favoriteIds);
        var added = favorites.Add(profile.Id);
        if (!added)
        {
            favorites.Remove(profile.Id);
        }
        _favoriteIds = favorites;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteIds)));
        UpdateSectionCounts();
        QueueJumpListUpdate();
        if (_listMode == ConnectionListMode.Favorites || _searchQuery.UsesFavourites)
        {
            RefreshProfileView();
        }
        UpdateSelectionCommands();
        SavePreferences(added ? $"Added {profile.Name} to favourites" : $"Removed {profile.Name} from favourites");
    }

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } profile)
        {
            ToggleFavorite(profile);
        }
    }

    private void RowFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ConnectionProfile profile })
        {
            ToggleFavorite(profile);
            e.Handled = true;
        }
    }

    /// <summary>A5: the last attempt per connection, consumed by the connection list.</summary>
    public IReadOnlyDictionary<Guid, ConnectionAttempt> LastAttempts { get; private set; } = new Dictionary<Guid, ConnectionAttempt>();

    /// <summary>A19: what the connection rows highlight: the search's words, which match any shown field (filters such as
    /// host: apply to one field, so they aren't highlighted); none for an invalid query.</summary>
    public IReadOnlyList<string> SearchHighlights { get; private set; } = [];

    private void UpdateSearchHighlights()
    {
        IReadOnlyList<string> highlights = _searchQuery.Error is null ? [.. _searchQuery.Terms] : [];
        if (!highlights.SequenceEqual(SearchHighlights, StringComparer.Ordinal))
        {
            SearchHighlights = highlights;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SearchHighlights)));
        }
    }

    private void UpdateLastAttempts()
    {
        LastAttempts = (_settings.LastAttempts ?? []).DistinctBy(attempt => attempt.ProfileId).ToDictionary(attempt => attempt.ProfileId);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LastAttempts)));
        ((LastAttemptSource)FindResource("LastAttemptSource")).Attempts = LastAttempts;
    }

    /// <summary>
    /// A5: records how an attempt to connect to a saved connection ended, as the tab's state changes: connected (not
    /// after an automatic reconnection), failed, lost, or cancelled. Quick Connect is never recorded. Returns whether it
    /// recorded one; the caller saves.
    /// </summary>
    private bool RecordLastAttempt(RdpSessionSnapshot snapshot, RdpSessionState? previousState)
    {
        if (snapshot.Identity.ProfileId is not { } profileId || previousState == snapshot.State || Profiles.All(profile => profile.Id != profileId))
        {
            return false;
        }
        var outcome = snapshot.State switch
        {
            RdpSessionState.Connected when previousState is not RdpSessionState.AutoReconnecting => ConnectionAttempt.Connected,
            // A disconnection the user asked for that the control doesn't complete isn't a failed attempt.
            RdpSessionState.Failed when previousState is RdpSessionState.Disconnecting => null,
            RdpSessionState.Failed when snapshot.EndReason == RdpEndReason.ConnectionLost => ConnectionAttempt.ConnectionLost,
            RdpSessionState.Failed => ConnectionAttempt.Failed,
            RdpSessionState.Disconnected when snapshot.EndReason == RdpEndReason.ConnectionCancelled => ConnectionAttempt.Cancelled,
            _ => null
        };
        if (outcome is null)
        {
            return false;
        }
        var failure = outcome is ConnectionAttempt.Failed or ConnectionAttempt.ConnectionLost
            ? (snapshot.Failure?.Category
                ?? (snapshot.EndReason == RdpEndReason.ControlError ? RdpFailureCategory.ClientError : RdpFailureCategory.Unknown)).ToString()
            : null;
        _settings.RecordAttempt(profileId, DateTimeOffset.Now, outcome, failure);
        UpdateLastAttempts();
        return true;
    }

    /// <summary>Called when a session actually reaches Connected; failed attempts are never recorded.</summary>
    private void RecordRecentConnection(Guid profileId)
    {
        if (Profiles.All(profile => profile.Id != profileId))
        {
            return;
        }
        _settings.RecordConnection(profileId, DateTimeOffset.Now);
        UpdateRecentRanks();
        SavePreferences();
        if (_listMode == ConnectionListMode.Recent)
        {
            ApplyListMode();
        }
        else if (_searchQuery.UsesRecents)
        {
            RefreshProfileView();
        }
    }

    private bool RemoveProfileReferences(Guid profileId)
    {
        if (_favoriteIds.Contains(profileId))
        {
            _favoriteIds = _favoriteIds.Where(id => id != profileId).ToHashSet();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteIds)));
        }
        _settings.RecentConnections = _settings.RecentConnections.Where(recent => recent.ProfileId != profileId).ToList();
        UpdateRecentRanks();
        return SavePreferences();
    }

    private void UpdateRecentRanks()
    {
        _recentRanks = _settings.RecentConnections
            .Select((recent, index) => (recent.ProfileId, index))
            .ToDictionary(item => item.ProfileId, item => item.index);
        RecentProfiles = _settings.RecentConnections
            .Select(recent => Profiles.FirstOrDefault(profile => profile.Id == recent.ProfileId))
            .OfType<ConnectionProfile>()
            .Take(RecentProfilesShownInWorkspace)
            .ToList();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RecentProfiles)));
        UpdateSectionCounts();
        QueueJumpListUpdate();
        if (RecentConnectionsPanel is not null)
        {
            RecentConnectionsPanel.Visibility = RecentProfiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void RecentConnection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ConnectionProfile profile })
        {
            ConnectionsList.SelectedItem = profile;
            OpenTab(profile);
        }
    }

    private void ConnectionFilter_Checked(object sender, RoutedEventArgs e)
    {
        var mode = sender == ShowFavoritesButton ? ConnectionListMode.Favorites
            : sender == ShowRecentButton ? ConnectionListMode.Recent
            : ConnectionListMode.All;
        if (mode == _listMode || _profileView is null)
        {
            return;
        }
        _listMode = mode;
        ApplyListMode();
    }

    private void SetListMode(ConnectionListMode mode)
    {
        (mode switch
        {
            ConnectionListMode.Favorites => ShowFavoritesButton,
            ConnectionListMode.Recent => ShowRecentButton,
            _ => ShowAllButton
        }).IsChecked = true;
    }

    /// <summary>Grouped by group for All/Favourites; ungrouped, most recent first, for Recent.</summary>
    private void ApplyListMode()
    {
        _searchQuery = SearchQuery.Parse(SearchBox.Text);
        using (_profileView.DeferRefresh())
        {
            _profileView.CustomSort = _listMode == ConnectionListMode.Recent ? new RecentOrderComparer(_recentRanks) : null;
            UpdateGroupLevels();
        }
        RefreshProfileView(refresh: false);
    }

    /// <summary>
    /// A9: one grouping level per "/" part of the deepest group, so "Parent/Child" shows as a tree; Recent isn't grouped.
    /// Flat groups give one level, as before. Changing the levels refreshes the view.
    /// </summary>
    private void UpdateGroupLevels()
    {
        var depth = _listMode == ConnectionListMode.Recent ? 0
            : Profiles.Count == 0 ? 1 : Profiles.Max(profile => GroupPath.Depth(profile.Group));
        var levels = _profileView.GroupDescriptions;
        if (levels.Count == depth && levels.All(level => level is PropertyGroupDescription { Converter: GroupLevelConverter }))
        {
            return;
        }
        using (_profileView.DeferRefresh())
        {
            levels.Clear();
            for (var level = 1; level <= depth; level++)
            {
                levels.Add(new PropertyGroupDescription(nameof(ConnectionProfile.Group), new GroupLevelConverter(level)));
            }
        }
    }

    private void CompactListToggle_Changed(object sender, RoutedEventArgs e)
    {
        IsCompactList = CompactListToggle.IsChecked == true;
        if (_preferencesReady)
        {
            SavePreferences();
        }
    }

    private void ConnectionGroup_ExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (!_preferencesReady || e.OriginalSource is not Expander { DataContext: CollectionViewGroup { Name: string name } } expander)
        {
            return;
        }
        var changed = expander.IsExpanded ? _collapsedGroups.Remove(name) : _collapsedGroups.Add(name);
        if (changed)
        {
            SavePreferences();
        }
    }

    private sealed class RecentOrderComparer(IReadOnlyDictionary<Guid, int> ranks) : IComparer
    {
        public int Compare(object? x, object? y) => Rank(x).CompareTo(Rank(y));

        private int Rank(object? item) =>
            item is ConnectionProfile profile && ranks.TryGetValue(profile.Id, out var rank) ? rank : int.MaxValue;
    }
}
