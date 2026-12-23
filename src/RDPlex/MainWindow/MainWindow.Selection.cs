using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using DragEventArgs = System.Windows.DragEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;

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

    private bool _hasSeveralSelected;

    /// <summary>Several connections are selected, so their rows on Home offer nothing for one of them alone.</summary>
    public bool HasSeveralSelected
    {
        get => _hasSeveralSelected;
        private set
        {
            if (_hasSeveralSelected == value) return;
            _hasSeveralSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSeveralSelected)));
        }
    }

    private bool _selecting;

    /// <summary>Selects these connections in one step: the buttons for all of them, one of which can have the keyboard, stay while it happens.</summary>
    private void SelectTogether(IEnumerable<ConnectionProfile> profiles)
    {
        _selecting = true;
        try
        {
            ConnectionsList.SelectedItems.Clear();
            foreach (var profile in profiles) ConnectionsList.SelectedItems.Add(profile);
        }
        finally
        {
            _selecting = false;
        }
        UpdateSelectionCommands();
        // The list itself doesn't show that it has the keyboard; a row or the search box does.
        if (!ConnectionsList.IsKeyboardFocused) return;
        if (ConnectionsList.SelectedItem is null) SearchBox.Focus();
        else FocusSelectedConnection();
    }

    /// <summary>While several connections are selected, what can be done with all of them takes the place of the list's own tools.</summary>
    private void ShowSelectionTools(int count)
    {
        HasSeveralSelected = count > 1;
        if (count > 1)
        {
            AutomationProperties.SetName(ConnectSelectedButton, $"Connect to all {count} selected connections");
            AutomationProperties.SetName(EditSelectedButton, $"Edit {count} selected connections together");
            AutomationProperties.SetName(MoreSelectedButton, $"More actions for {count} selected connections");
        }
        if (SelectionTools.Visibility == Visibility.Visible == count > 1) return;
        var focused = SelectionTools.IsKeyboardFocusWithin || ViewTools.IsKeyboardFocusWithin;
        SelectionTools.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ViewTools.Visibility = count > 1 ? Visibility.Collapsed : Visibility.Visible;
        if (!focused) return;
        if (count > 0) FocusSelectedConnection();
        else ConnectionsList.Focus();
    }

    /// <summary>I12: the keyboard goes to the search box, as whenever the last chosen row goes.</summary>
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => SelectTogether([]);

    private void MoreSelected_Click(object sender, RoutedEventArgs e) => OpenListMenu(MoreSelectedButton, Rect.Empty);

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
        var dialog = new BulkEditDialog(selected, Profiles.Select(profile => profile.Group)) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true || dialog.Edit is not { IsEmpty: false } edit) return;
        var ids = selected.Select(profile => profile.Id).ToArray();
        ReviewBulkChange(() => _store.PreviewBulkEdit(Profiles, ids, edit), "Edit unavailable");
    }

    private void MoveToGroup_Click(object sender, RoutedEventArgs e) => MoveSelectedToGroup();

    private void ConnectSelected_Click(object sender, RoutedEventArgs e) => ConnectSelected();

    private void ConnectSelected()
    {
        var selected = SelectedProfilesOnScreen;
        ConnectProfiles(selected, selected.Count == 1 ? selected[0].Name : $"{selected.Count} selected connections");
    }

    /// <summary>Every selected connection in the list's order (its groups, Recent's order), which Profiles doesn't follow.</summary>
    private IReadOnlyList<ConnectionProfile> SelectedProfilesOnScreen
    {
        get
        {
            var chosen = ConnectionsList.SelectedItems.OfType<ConnectionProfile>().ToHashSet();
            return ConnectionsList.Items.OfType<ConnectionProfile>().Where(chosen.Contains).ToList();
        }
    }

    /// <summary>A4 test seam: replaces the confirmation; gets the number of new tabs and returns true to open them.</summary>
    internal Func<int, bool>? BulkConnectPrompt { get; set; }

    /// <summary>
    /// A4: opens a tab for each connection that has none, in the order given, then shows the first one's tab. Above
    /// <see cref="ProfileSelection.BulkConnectLimit"/> new tabs it asks once; each Production connection still asks in
    /// <see cref="OpenTab(ConnectionProfile)"/> (A15), and a declined one is counted as not connected.
    /// </summary>
    private void ConnectProfiles(IReadOnlyList<ConnectionProfile> profiles, string what)
    {
        if (profiles.Count == 0) return;
        if (IsDemo)
        {
            // The demo shows one simulated session in its own window and never opens tabs.
            OpenTab(profiles[0]);
            return;
        }
        WorkspaceTab? TabOf(ConnectionProfile profile) => Tabs.FirstOrDefault(tab => tab.Identity.ProfileId == profile.Id);
        var fresh = profiles.Where(profile => TabOf(profile) is null).ToList();
        if (ProfileSelection.NeedsBulkConfirmation(fresh.Count) && !ConfirmBulkConnect(fresh.Count, what))
        {
            StatusText.Text = $"Didn't connect to {what}.";
            return;
        }
        foreach (var profile in fresh) OpenTab(profile);
        if (profiles.Select(TabOf).FirstOrDefault(tab => tab is not null) is { } first)
        {
            WorkspaceTabs.SelectedItem = first.Container;
        }
        var opened = fresh.Count(profile => TabOf(profile) is not null);
        var summary = ProfileSelection.BulkConnectSummary(what, opened, profiles.Count - fresh.Count, fresh.Count - opened);
        // After the shown tab's "Connecting to…", which it reports as its host loads, so the summary is what's announced.
        Dispatcher.BeginInvoke(() => StatusText.Text = summary, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private bool ConfirmBulkConnect(int count, string what)
    {
        if (BulkConnectPrompt is { } prompt) return prompt(count);
        var dialog = CreateBulkConnectDialog(count, what);
        dialog.Owner = DialogOwner;
        return dialog.ShowDialog() == true && dialog.SelectedChoice == 0;
    }

    /// <summary>A4: Open first, Cancel last and the default, so Enter or Esc never opens the tabs.</summary>
    internal static ChoiceDialog CreateBulkConnectDialog(int count, string what) => new(
        $"Open {count} tabs?",
        $"Connecting to {what} opens {count} new tabs at once, each with its own session. Connections that are already " +
        "open aren't opened again.",
        [
            new DialogChoice($"Open {count} tabs", $"Open {count} new tabs"),
            new DialogChoice("Cancel", "Don't connect", IsDefault: true, IsCancel: true)
        ],
        ChoiceDialogKind.Warning);

    /// <summary>
    /// A4: a group header's menu (right-click, Shift+F10 or the Menu key on the header) connects to the group's
    /// connections as the list shows them, subgroups included. Rows keep the connection menu.
    /// </summary>
    private void ConnectionsList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A13: an edit since the selection changed can add or remove a MAC address.
        UpdateWakeMenuItem();
        if (e.OriginalSource is not DependencyObject source ||
            GroupHeaderOf(source) is not { } header ||
            header.TemplatedParent is not FrameworkElement { DataContext: CollectionViewGroup { Name: string name } group })
        {
            return;
        }
        e.Handled = true;
        var leaf = GroupPath.Leaf(name);
        var count = GroupMembers(group).Count();
        if (header.ContextMenu is not { } menu)
        {
            var item = new MenuItem { Header = "Connect to all in group" };
            UiAssist.SetIcon(item, "\uE768");
            // The group as of this opening, so a refreshed list never connects an earlier set.
            item.Click += (sender, _) =>
            {
                if (((MenuItem)sender).Tag is CollectionViewGroup { Name: string current } target)
                    ConnectProfiles([.. GroupMembers(target)], $"the {GroupPath.Leaf(current)} group");
            };
            menu = new ContextMenu { PlacementTarget = header, Items = { item } };
            header.ContextMenu = menu;
        }
        var connect = (MenuItem)menu.Items[0];
        connect.Tag = group;
        connect.IsEnabled = count > 0;
        AutomationProperties.SetName(connect, $"Connect to all {count} connection{(count == 1 ? "" : "s")} in the {leaf} group");
        menu.Placement = e.CursorLeft < 0 ? PlacementMode.Bottom : PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>The group header an element is in; a row never has one, as headers sit beside their group's rows.</summary>
    private static ToggleButton? GroupHeaderOf(DependencyObject? element)
    {
        for (; element is Visual and not GroupItem; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ToggleButton { TemplatedParent: Expander } header) return header;
        }
        return null;
    }

    private static IEnumerable<ConnectionProfile> GroupMembers(CollectionViewGroup group) =>
        group.Items.SelectMany(item => item switch
        {
            CollectionViewGroup child => GroupMembers(child),
            ConnectionProfile profile => [profile],
            _ => []
        });

    private void CopyAddress_Click(object sender, RoutedEventArgs e) => CopySelectedAddresses();

    /// <summary>A21 test seam: replaces the clipboard, so checks never touch the user's.</summary>
    internal Action<string> ClipboardWriter { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>A21: the selected connections' addresses as the list shows them, one per line in the order on screen.</summary>
    private void CopySelectedAddresses()
    {
        var selected = SelectedProfilesOnScreen;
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
        var dialog = new MoveToGroupDialog(selected, GroupPath.Tree(Profiles.Select(profile => profile.Group))) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true || dialog.Group is not { } group) return;
        var ids = selected.Select(profile => profile.Id).ToArray();
        ReviewBulkChange(() => _store.PreviewMoveToGroup(Profiles, ids, group), "Move unavailable");
    }

    /// <summary>A17: the data format of connections dragged from the list: their ids.</summary>
    internal const string ProfileDragFormat = "RDCM.ConnectionProfiles";

    private (ConnectionProfile Profile, Point Start, bool Deferred)? _profileDragStart;
    private System.Windows.Controls.Control? _dropTarget;

    internal bool IsProfileDragPending => _profileDragStart is not null;

    /// <summary>A17: a drag takes the whole selection, in list order, when it starts on a selected connection.</summary>
    internal IReadOnlyList<ConnectionProfile> DragSelection(ConnectionProfile pressed) =>
        ConnectionsList.SelectedItems.Contains(pressed) ? SelectedProfilesOnScreen : [pressed];

    /// <summary>
    /// A17: a press on a connection may start a drag. On one of several selected connections the press keeps the
    /// selection, so all of them can be dragged; a release without a drag then selects just that one, as a click does.
    /// </summary>
    private void ConnectionsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _profileDragStart = null;
        // A row's name and address are Runs (A19), so the press can come from a content element, not a visual.
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(ConnectionsList, source) is not ListBoxItem { DataContext: ConnectionProfile profile } item ||
            IsWithinButton(source, item)) return;
        var defer = item.IsSelected && ConnectionsList.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None &&
                    e.ClickCount < 2;
        _profileDragStart = (profile, e.GetPosition(ConnectionsList), defer);
        if (!defer) return;
        item.Focus();
        e.Handled = true;
    }

    private void ConnectionsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_profileDragStart is { Deferred: true, Profile: var profile })
        {
            // Setting the item that is already SelectedItem changes nothing, so clear the others first in that case.
            if (ReferenceEquals(ConnectionsList.SelectedItem, profile)) ConnectionsList.UnselectAll();
            ConnectionsList.SelectedItem = profile;
        }
        _profileDragStart = null;
    }

    // A press released outside the list never reaches the release handler; it mustn't start a drag later.
    private void ConnectionsList_MouseLeave(object sender, MouseEventArgs e) => _profileDragStart = null;

    private void ConnectionsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_profileDragStart is not { } start) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _profileDragStart = null;
            return;
        }
        var moved = e.GetPosition(ConnectionsList) - start.Start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _profileDragStart = null;
        var ids = DragSelection(start.Profile).Select(profile => profile.Id).ToArray();
        try
        {
            DragDrop.DoDragDrop(ConnectionsList, new DataObject(ProfileDragFormat, ids), DragDropEffects.Move);
        }
        finally
        {
            SetDropTarget(null);
        }
    }

    private void ConnectionsList_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ProfileDragFormat)) return;
        var target = DropTarget(e);
        e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        SetDropTarget(target?.Header);
        e.Handled = true;
    }

    private void ConnectionsList_DragLeave(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ProfileDragFormat)) SetDropTarget(null);
    }

    /// <summary>A17: a drop on a group header opens the Move to group review once the drag has finished.</summary>
    private void ConnectionsList_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ProfileDragFormat)) return;
        e.Handled = true;
        var target = DropTarget(e);
        SetDropTarget(null);
        if (target is { Group: var group, Ids: var ids }) ReviewDroppedMove(ids, group);
    }

    private void ReviewDroppedMove(HashSet<Guid> ids, string group) => Dispatcher.BeginInvoke(() =>
    {
        if (!CanModifyProfiles()) return;
        ReviewBulkChange(() => _store.PreviewMoveToGroup(Profiles, ids, group), "Move unavailable");
    });

    /// <summary>A17: the group header under the pointer and its group; null, and the drop is refused, where nothing would move.</summary>
    private (ToggleButton Header, string Group, HashSet<Guid> Ids)? DropTarget(DragEventArgs e) =>
        e.OriginalSource is DependencyObject source && GroupHeaderOf(source) is { } header &&
        HeaderGroup(header) is { } group && MovableIds(e, group) is { } ids
            ? (header, group, ids) : null;

    /// <summary>The dragged connections still in this list, when at least one of them isn't already in the group; otherwise null.</summary>
    private HashSet<Guid>? MovableIds(DragEventArgs e, string group)
    {
        if (DroppedIds(e) is not { Count: > 0 } ids) return null;
        var path = GroupPath.Normalize(group);
        return Profiles.Any(profile => ids.Contains(profile.Id) &&
            !string.Equals(GroupPath.Normalize(profile.Group), path, StringComparison.Ordinal)) ? ids : null;
    }

    private HashSet<Guid>? DroppedIds(DragEventArgs e) =>
        e.Data.GetData(ProfileDragFormat) is Guid[] ids ? ids.Where(id => Profiles.Any(profile => profile.Id == id)).ToHashSet() : null;

    private static string? HeaderGroup(ToggleButton header) =>
        header.TemplatedParent is Expander { DataContext: CollectionViewGroup { Name: string group } } ? group : null;

    private void SetDropTarget(System.Windows.Controls.Control? target)
    {
        if (ReferenceEquals(_dropTarget, target)) return;
        if (_dropTarget is not null) UiAssist.SetIsDropTarget(_dropTarget, false);
        _dropTarget = target;
        if (target is not null) UiAssist.SetIsDropTarget(target, true);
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
            var review = new ProfileReviewDialog(preview()) { Owner = DialogOwner };
            if (review.ShowDialog() == true && review.Plan is { CanApply: true } plan)
            {
                ApplyBulkChange(plan);
            }
        }
        catch (ArgumentException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, unavailableTitle, exception.Message, ChoiceDialogKind.Warning);
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, unavailableTitle,
                "The current connections could not be read or verified. Check file access and try again.", ChoiceDialogKind.Warning);
        }
    }

    private void ApplyBulkChange(ProfileChangePlan plan)
    {
        // The list must still be the one that was reviewed; otherwise nothing is written.
        if (Profiles.Count != plan.Before.Count || Profiles.Where((profile, index) => profile.Id != plan.Before[index].Id).Any())
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed",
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
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (NotSupportedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connection change could not be saved", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connection change could not be saved",
                "RDPlex could not save the connections and their recovery point. Check file access and free disk space, then try again.",
                ChoiceDialogKind.Error);
            return;
        }

        _profilesLoaded = true;
        _workspaceProfilesSkipped = false;
        var changed = plan.ChangedIds.ToHashSet();
        if (plan.Kind == ProfileChangeKind.BulkRemove)
        {
            // Open sessions stay connected, as with Remove. Favourites and Recent drop the removed profiles.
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
            var removed = $"Removed {changed.Count} connection(s). A recovery point was saved; open sessions stay connected.";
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
                // As the editor's Save: open sessions keep their settings and offer a reconnect.
                foreach (var tab in Tabs.Where(tab => tab.Identity.ProfileId == current.Id && tab.Session is { HasActiveSession: true }))
                {
                    tab.ProfileChanged = true;
                    reconnect++;
                }
            }
            var selected = Profiles.Where(profile => changed.Contains(profile.Id)).ToArray();
            RefreshProfileView();
            UpdateRecentRanks();
            SelectTogether(selected);
            var moved = plan is { Kind: ProfileChangeKind.MoveToGroup, TargetGroup: { } target } ? target : null;
            OfferUndo(plan is { Kind: ProfileChangeKind.ApplyTemplate, TemplateName: { } template }
                    ? $"Applied template “{template}” to {changed.Count} connection(s). A recovery point was saved."
                    : moved is null ? $"changed {changed.Count} connection(s)" : $"moved {changed.Count} connection(s) to “{moved}”", before,
                (moved is null
                    ? $"Changed {changed.Count} connection(s). A recovery point was saved."
                    : $"Moved {changed.Count} connection(s) to “{moved}”. A recovery point was saved.") +
                (reconnect > 0 ? " Open sessions keep their settings; reconnect to apply." : ""));
        }
        ReportKeptNewerConnections(this);
    }
}
