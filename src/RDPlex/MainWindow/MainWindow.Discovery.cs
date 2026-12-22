using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using System.Windows.Threading;

namespace RDCM;

public partial class MainWindow
{
    private readonly SavedViewStore _savedViewStore;
    private IReadOnlyList<SavedView> _savedViews = [];
    private SavedView? _activeSavedView;
    private bool _activatingSavedView;

    private void LoadSavedViews()
    {
        try
        {
            _savedViews = _savedViewStore.Load();
            UpdatePinnedViews();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            _startupNotices.Add(new StartupNotice("Saved views unavailable",
                SavedViewsDialog.StoreError(exception), ChoiceDialogKind.Warning, null));
        }
    }

    // A9: parents of nested groups are offered too, because group: matches a group and its children.
    private string[] ProfileGroups() => GroupPath.Tree(Profiles.Select(profile => profile.Group)).Select(node => node.Path)
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    private void ConnectionFilters_Click(object sender, RoutedEventArgs e) => ShowConnectionFilters();

    private void ShowConnectionFilters()
    {
        var picker = new SearchFiltersDialog(ProfileGroups(), ProfileTags.Catalog(Profiles)) { Owner = DialogOwner };
        if (picker.ShowDialog() != true || picker.Filters.Length == 0) return;
        if (ProfileSidebar.Visibility != Visibility.Visible) SetSidebarCollapsed(false);
        SearchBox.Text = $"{SearchBox.Text.Trim()} {picker.Filters}".TrimStart();
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
    }

    private void SavedViews_Click(object sender, RoutedEventArgs e) => ShowSavedViews();

    private void ShowSavedViews()
    {
        try { _savedViews = _savedViewStore.Load(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Saved views unavailable", SavedViewsDialog.StoreError(exception), ChoiceDialogKind.Warning);
            return;
        }
        // A view holds a search, so a group chosen on Home is saved as one.
        var search = _onHome && _groupFilter is { } group ? $"{SearchBox.Text.Trim()} group:{SearchQuery.Quote(group)}".TrimStart() : SearchBox.Text;
        var dialog = new SavedViewsDialog(_savedViewStore, _savedViews, search, _listMode, _activeSavedView?.Id,
            ProfileGroups(), ProfileTags.Catalog(Profiles), _settings.PinnedViews ?? []) { Owner = DialogOwner };
        dialog.ShowDialog();
        _savedViews = dialog.Views;
        if (!dialog.PinnedViews.SequenceEqual(_settings.PinnedViews ?? []))
            SetPinnedViews(dialog.PinnedViews, "Pinned views updated");
        UpdatePinnedViews();
        if (dialog.ChosenView is { } choice)
        {
            OpenSavedView(choice);
        }
        else if (_activeSavedView is { } active)
        {
            _activeSavedView = _savedViews.FirstOrDefault(view => view.Id == active.Id);
            UpdateSavedViewIndicator();
        }
    }

    /// <summary>A16: the sidebar's pinned views, in the order pinned; a pin whose view is gone isn't shown.</summary>
    private void UpdatePinnedViews()
    {
        var pinned = (_settings.PinnedViews ?? []).Select(id => _savedViews.FirstOrDefault(view => view.Id == id))
            .OfType<SavedView>().ToArray();
        PinnedViewsList.ItemsSource = pinned;
        PinnedViewsList.Visibility = pinned.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetPinnedViews(IEnumerable<Guid> ids, string status)
    {
        _settings.PinnedViews = AppSettings.NormalizePins(ids);
        SavePreferences(status);
        UpdatePinnedViews();
    }

    private void PinnedView_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SavedView view) OpenSavedView(view);
    }

    private void UnpinView_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SavedView view) return;
        var index = PinnedViewsList.Items.IndexOf(view);
        SetPinnedViews((_settings.PinnedViews ?? []).Where(id => id != view.Id), $"Unpinned view “{view.Name}”");
        // The unpinned button is gone: once its menu has closed, focus the pin now in its place, else Saved views….
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            PinnedViewsList.UpdateLayout();
            var count = PinnedViewsList.Items.Count;
            var next = count == 0 ? null : PinnedViewsList.ItemContainerGenerator.ContainerFromIndex(Math.Clamp(index, 0, count - 1));
            if ((next is null ? null : FindPinButton(next)) is { } button) button.Focus();
            // While several connections are selected, their own buttons are in its place.
            else if (!SavedViewsButton.Focus()) SearchBox.Focus();
        });
    }

    private static System.Windows.Controls.Button? FindPinButton(DependencyObject container)
    {
        if (container is System.Windows.Controls.Button button) return button;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(container); index++)
            if (FindPinButton(VisualTreeHelper.GetChild(container, index)) is { } found) return found;
        return null;
    }

    private void OpenSavedView(SavedView view)
    {
        _activeSavedView = view;
        _activatingSavedView = true;
        try
        {
            SearchBox.Text = view.Search;
            SetListMode(view.Mode);
        }
        finally { _activatingSavedView = false; }
        if (ProfileSidebar.Visibility != Visibility.Visible) SetSidebarCollapsed(false);
        SearchBox.Focus();
        SearchBox.CaretIndex = SearchBox.Text.Length;
        StatusText.Text = $"Opened view “{view.Name}”.";
    }

    private bool ClearDiscoverySearch()
    {
        if (_activeSavedView is not null)
        {
            _activeSavedView = null;
            _activatingSavedView = true;
            try
            {
                SearchBox.Clear();
                SetListMode(ConnectionListMode.All);
            }
            finally { _activatingSavedView = false; }
            return true;
        }
        if (SearchBox.Text.Length == 0) return false;
        SearchBox.Clear();
        return true;
    }

    private void UpdateSavedViewIndicator()
    {
        SearchClearButton.Visibility = _activeSavedView is not null || SearchBox.Text.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;
        SearchClearButton.ToolTip = _activeSavedView is null ? "Clear search (Esc)" : "Leave saved view (Esc)";
        AutomationProperties.SetName(SearchClearButton, _activeSavedView is null ? "Clear search" : "Leave saved view");
        var label = _activeSavedView is { } view
            ? "View: " + view.Name + (view.Search != SearchBox.Text.Trim() || view.Mode != _listMode ? " (modified)" : "")
            : "";
        if (CurrentSavedViewText.Text == label) return;
        CurrentSavedViewText.Text = label;
        CurrentSavedViewText.ToolTip = label;
        CurrentSavedViewText.Visibility = label.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UIElementAutomationPeer.CreatePeerForElement(CurrentSavedViewText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ShowTags()
    {
        if (!CanModifyProfiles()) return;
        var dialog = new TagManagerDialog(Profiles, ApplyTagChange) { Owner = DialogOwner };
        dialog.ShowDialog();
    }

    private bool ApplyTagChange(string oldName, string? newName)
    {
        var owner = OwnedWindows.OfType<TagManagerDialog>().FirstOrDefault() as Window ?? this;
        try
        {
            var plan = _store.PreviewTagChange(Profiles, oldName, newName);
            if (!plan.CanApply) return true;
            ForgetUndo(); // A20: an inventory-wide tag change isn't undone by Ctrl+Z; it ends the undo step.
            _store.Apply(plan);
            for (var index = 0; index < Profiles.Count; index++)
            {
                var profile = Profiles[index];
                if (!(profile.Tags ?? []).SequenceEqual(plan.After[index].Tags ?? [], StringComparer.Ordinal))
                    profile.Tags = plan.After[index].Tags;
            }
            RefreshProfileView();
            StatusText.Text = "Tags updated. A recovery point was saved.";
            ReportKeptNewerConnections(owner);
            return true;
        }
        catch (ArgumentException exception)
        {
            ChoiceDialog.ShowMessage(owner, "Tag could not be changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(owner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            ChoiceDialog.ShowMessage(owner, "Tag change could not be saved",
                "Check access and free disk space for the connections and recovery files, then try again.", ChoiceDialogKind.Warning);
        }
        return false;
    }

    private bool CanModifyProfiles()
    {
        if (_profilesLoaded) return true;
        ChoiceDialog.ShowMessage(DialogOwner, "Connections are unavailable",
            "RDPlex could not load the saved inventory. Restore a verified recovery point or repair the connection file before saving changes.",
            ChoiceDialogKind.Warning);
        return false;
    }
}
