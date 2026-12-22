using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace RDCM;

/// <summary>A group in Home's navigation: its whole path, the last part as its name, and how many connections it holds.</summary>
public sealed record HomeGroup(string Path, string Name, int Depth, int Count)
{
    private const double IndentWidth = 16;
    private const int DeepestIndent = 4;

    public Thickness Indent => new(Math.Clamp(Depth - 1, 0, DeepestIndent) * IndentWidth, 0, 0, 0);

    public string AccessibleName => $"{Name} group, {Count} connection{(Count == 1 ? "" : "s")}";
}

/// <summary>
/// Home and the list beside a session are one set of controls with two layouts. Home fills the window: sections, groups and
/// pinned views at the left, favourites as cards, and every connection as a table sorted by name. Beside a session it is the
/// narrow list, grouped as a tree. The shared parts (search, sections, tools, the list itself) move between the two, so the
/// search, the selection and every shortcut carry on.
/// </summary>
public partial class MainWindow
{
    /// <summary>Three pinned views and half of the next, which shows that there are more.</summary>
    private const double PinnedPaneHeight = 133;
    private const double FavouritesMinHeight = 520;
    private const double TwoCardRowsMinHeight = 800;
    private const double StackedHomeMaxWidth = 920;
    private const double NarrowHomeMaxWidth = 720;
    private const double TightHomeMaxWidth = 560;
    private const double HeadingShare = 0.35;
    private const double TightHeadingShare = 0.6;
    private const double StorageNoteMinWidth = 720;
    private const double SearchWidth = 280;
    private const double NarrowSearchWidth = 196;
    private const double StripIconWidth = 44;
    private const double StripEdge = 8;
    /// <summary>The tabs stand on the lower edge of the strip, so what is level with them has this above it.</summary>
    private const double StripTop = 6;
    // Empty strip that is always left between the tabs and the buttons, so the window can be dragged however many tabs are open.
    private const double StripGrip = 40;

    private bool _onHome;
    private bool _homeReady;
    private bool _switchingLayout;
    private string? _groupFilter;
    private bool _isStackedHome;
    private bool _isNarrowHome;
    private bool _isTightHome;
    private TitleBarFrame? _titleBar;

    /// <summary>Home is shown, rather than a session with the narrow list beside it.</summary>
    internal bool IsHomeShown => _onHome;

    /// <summary>Home's table would cut names and addresses side by side, so the address goes under the name.</summary>
    public bool IsStackedHome
    {
        get => _isStackedHome;
        private set
        {
            if (_isStackedHome == value) return;
            _isStackedHome = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsStackedHome)));
        }
    }

    /// <summary>Home is too narrow for the table's group column.</summary>
    public bool IsNarrowHome
    {
        get => _isNarrowHome;
        private set
        {
            if (_isNarrowHome == value) return;
            _isNarrowHome = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNarrowHome)));
        }
    }

    /// <summary>Home has no room for one line of controls, which only happens with very large text: its header takes two.</summary>
    public bool IsTightHome
    {
        get => _isTightHome;
        private set
        {
            if (_isTightHome == value) return;
            _isTightHome = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTightHome)));
        }
    }

    public bool IsLargeText => TextScale.IsLarge;

    /// <summary>Windows' text size changed while RDPlex runs: what the text's size decides is laid out again.</summary>
    private void FollowTextSize()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLargeText)));
        foreach (var section in ConnectionSections.Children.OfType<RadioButton>()) UiAssist.SetIconOnly(section, !_onHome && IsLargeText);
        if (!_onHome && !_settings.SidebarCollapsed) KeepSidebarWidth();
        ApplySidebar();
        UpdateHome();
        UpdateStrip();
    }

    private void StatusBar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        // The status itself comes first.
        StorageNote.Visibility = e.NewSize.Width / TextScale.WindowFactor >= StorageNoteMinWidth ? Visibility.Visible : Visibility.Collapsed;

    private void InitializeHome()
    {
        ConnectionsPage.SizeChanged += (_, _) => UpdateHome();
        _homeReady = true;
        ShowConnections(home: true);
    }

    /// <summary>The tabs are the title bar on Windows 11; the strip leaves room for Windows' buttons there.</summary>
    private void InitializeStrip()
    {
        _titleBar = new TitleBarFrame(this, () => StripBackground.ActualHeight);
        _titleBar.Changed += UpdateStrip;
        StripActions.SizeChanged += (_, _) => UpdateStrip();
        // The button that lists the open sessions follows them at once, not at the next key or click.
        Tabs.CollectionChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
        StripBackground.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged) _titleBar.Update();
        };
        UpdateStrip();
    }

    private void UpdateStrip()
    {
        var buttons = _titleBar?.ButtonsWidth ?? 0;
        if (_titleBar?.IsActive == true) Background = System.Windows.Media.Brushes.Transparent;
        else ClearValue(BackgroundProperty);
        StripBackground.Margin = new Thickness(0, 0, buttons, 0);
        // Below Windows' own title bar they are level with the buttons after the tabs.
        StripActions.Margin = new Thickness(0, _titleBar?.IsActive == true ? 0 : StripTop, buttons + StripEdge, 0);
        // On one line with Windows' own buttons, which keep to the top of the strip.
        StripActions.Height = _titleBar is { ButtonsHeight: > 0 and var height } ? Math.Max(height, StripActions.MinHeight) : double.NaN;
        StripActions.VerticalAlignment = _titleBar?.IsActive == true ? VerticalAlignment.Top : VerticalAlignment.Center;
        // Windows' own title bar has the icon already.
        StripIcon.Visibility = _titleBar?.IsActive == true ? Visibility.Visible : Visibility.Collapsed;
        Resources["TabStripInset"] = new Thickness(_titleBar?.IsActive == true ? StripIconWidth : StripEdge, 0, buttons + StripEdge + StripActions.ActualWidth + StripGrip, 0);
    }

    private void ShowHome()
    {
        SelectTabFromKeyboard(() => WorkspaceTabs.SelectedItem = HomeTab);
        if (!WorkspaceTabs.IsKeyboardFocusWithin) SearchBox.Focus();
    }

    /// <summary>Lays the connections out for Home or for beside a session.</summary>
    internal void ShowConnections(bool home)
    {
        if (!_homeReady || (_onHome == home && HomeSearch.Child is not null | PaneSearch.Child is not null)) return;
        var hadFocus = ProfileSidebar.IsKeyboardFocusWithin;
        var focused = Keyboard.FocusedElement as UIElement;
        var rowFocused = focused is ListBoxItem && ConnectionsList.IsAncestorOf(focused);
        if (!_onHome && PaneSearch.Child is not null && !_settings.SidebarCollapsed) KeepSidebarWidth();
        _onHome = home;
        _switchingLayout = true;
        try
        {
            MovePart(SearchField, home ? HomeSearch : PaneSearch);
            MovePart(ConnectionSections, home ? HomeSections : PaneSections);
            MovePart(PinnedViewsScroller, home ? HomePins : PanePins);
            // On Home the navigation scrolls as a whole; in the narrow list many pinned views would push the connections out.
            PinnedViewsScroller.MaxHeight = home ? double.PositiveInfinity : PinnedPaneHeight * TextScale.WindowFactor;
            MovePart(ListStatus, home ? HomeStatus : PaneStatus);
            MovePart(ListTools, home ? HomeTools : PaneTools);
            PlaceSelectionCount();
            ConnectionSections.Columns = home ? 1 : 3;
            foreach (var section in ConnectionSections.Children.OfType<RadioButton>())
            {
                section.SetResourceReference(StyleProperty, home ? "NavSection" : "PaneSection");
                UiAssist.SetIconOnly(section, !home && IsLargeText);
            }
            foreach (var button in ListButtons) UiAssist.SetIconOnly(button, !home);
            HomeNavigation.Visibility = HomeHeader.Visibility = ListHeader.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
            PaneHeader.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
            FavouritesPanel.Visibility = Visibility.Collapsed;
            ConnectionsPage.Margin = home ? new Thickness(32, 24, 32, 20) : default;
            ListCard.BorderThickness = new Thickness(home ? 1 : 0);
            if (home) ListCard.SetResourceReference(Border.BackgroundProperty, "CardBackground");
            else ListCard.Background = System.Windows.Media.Brushes.Transparent;
            ConnectionsList.Padding = home ? new Thickness(0, 4, 0, 4) : new Thickness(8, 0, 8, 8);
            ConnectionsList.ItemContainerStyle = (Style)FindResource(home ? "HomeRow" : "PaneRow");
            ConnectionsList.ItemTemplate = (DataTemplate)FindResource(home ? "HomeRowTemplate" : "PaneRowTemplate");
            Grid.SetColumnSpan(ProfileSidebar, home ? 3 : 1);
            SidebarToggleButton.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
            CheckSection();
            ApplySidebar();
        }
        finally
        {
            _switchingLayout = false;
        }
        ApplyListMode();
        UpdateFirstRunWelcome();
        if (ConnectionsList.SelectedItem is { } selected) ConnectionsList.ScrollIntoView(selected);
        if (!hadFocus) return;
        // The parts moved, and the rows were made again; keep the keyboard where it was.
        if (ProfileSidebar.Visibility != Visibility.Visible) (WorkspaceTabs.SelectedItem as TabItem)?.Focus();
        else if (rowFocused) FocusSelectedConnection();
        else if (focused is not { IsVisible: true } || !focused.Focus()) SearchBox.Focus();
    }

    /// <summary>The number of selected connections stands beside what can be done with them; where there is no room, in the line with the list's count.</summary>
    private void PlaceSelectionCount()
    {
        var beside = _onHome && !IsTightHome;
        MovePart(SelectionCountText, beside ? HomeSelection : PaneSelection);
        SelectionCountText.SetResourceReference(StyleProperty, beside ? "BodyStrongText" : "CaptionText");
    }

    /// <summary>The list's buttons with a word, which keep only their icon where there is little room.</summary>
    private Button[] ListButtons => [ConnectionFiltersButton, SavedViewsButton, ConnectSelectedButton, EditSelectedButton];

    private static void MovePart(UIElement part, Decorator host)
    {
        if (ReferenceEquals(host.Child, part)) return;
        if (System.Windows.Media.VisualTreeHelper.GetParent(part) is Decorator from) from.Child = null;
        else if (LogicalTreeHelper.GetParent(part) is Decorator before) before.Child = null;
        host.Child = part;
    }

    /// <summary>The chosen section. A group chosen on Home takes its place there; the narrow list has no groups to choose.</summary>
    private void CheckSection()
    {
        var chosen = _onHome && _groupFilter is not null ? null : SectionFor(_listMode);
        foreach (var section in ConnectionSections.Children.OfType<RadioButton>()) section.IsChecked = ReferenceEquals(section, chosen);
    }

    private RadioButton SectionFor(ConnectionListMode mode) => mode switch
    {
        ConnectionListMode.Favorites => ShowFavoritesButton,
        ConnectionListMode.Recent => ShowRecentButton,
        _ => ShowAllButton
    };

    /// <summary>Home's own parts: the groups, the favourites that fit and the list's heading.</summary>
    private void UpdateHome()
    {
        if (!_homeReady || !_onHome || _profileView is null) return;
        var width = ConnectionsPage.ActualWidth / TextScale.WindowFactor;
        IsStackedHome = width is > 0 and < StackedHomeMaxWidth;
        IsNarrowHome = width is > 0 and < NarrowHomeMaxWidth;
        IsTightHome = width is > 0 and < TightHomeMaxWidth;
        // Import is in the … menu too; the page's title and the search need its room more.
        ImportButton.Visibility = IsNarrowHome ? Visibility.Collapsed : Visibility.Visible;
        HomeSearch.Width = IsTightHome ? double.NaN : (IsNarrowHome ? NarrowSearchWidth : SearchWidth) * TextScale.WindowFactor;
        HomeSearch.Margin = IsTightHome ? new Thickness(0, 12, 0, 0) : new Thickness(24, 0, 4, 0);
        Grid.SetRow(HomeSearch, IsTightHome ? 1 : 0);
        Grid.SetColumn(HomeSearch, IsTightHome ? 0 : 1);
        Grid.SetColumnSpan(HomeSearch, IsTightHome ? 5 : 1);
        UiAssist.SetIcon(NewButton, IsTightHome ? "\uE710" : null);
        foreach (var button in ListButtons.Append(NewButton)) UiAssist.SetIconOnly(button, IsTightHome);
        ListHeading.MaxWidth = ConnectionsPage.ActualWidth * (IsTightHome ? TightHeadingShare : HeadingShare);
        Grid.SetRow(HomeStatus, IsTightHome ? 1 : 0);
        Grid.SetColumn(HomeStatus, IsTightHome ? 0 : 1);
        Grid.SetColumnSpan(HomeStatus, IsTightHome ? 3 : 1);
        HomeStatus.Margin = IsTightHome ? default : new Thickness(12, 0, 12, 0);
        PlaceSelectionCount();
        UpdateHomeGroups();
        UpdateFavouriteCards();
        ListHeading.Text = _groupFilter is { } group ? group.Replace("/", " / ", StringComparison.Ordinal)
            : _listMode == ConnectionListMode.Favorites ? "Favourites"
            : _listMode == ConnectionListMode.Recent ? "Recent connections"
            : "All connections";
    }

    private void UpdateHomeGroups()
    {
        var groups = GroupPath.Tree(Profiles.Select(profile => profile.Group))
            .Select(node => new HomeGroup(node.Path, node.Name, node.Depth, node.Count)).ToArray();
        GroupsPanel.Visibility = groups.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _switchingLayout = true;
        try
        {
            if (GroupsList.ItemsSource is not HomeGroup[] shown || !shown.SequenceEqual(groups)) GroupsList.ItemsSource = groups;
            GroupsList.SelectedItem = _groupFilter is null ? null
                : groups.FirstOrDefault(group => string.Equals(group.Path, _groupFilter, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _switchingLayout = false;
        }
        if (_groupFilter is not null && GroupsList.SelectedItem is null) SetListMode(ConnectionListMode.All);
    }

    /// <summary>One row of favourites, or two in a tall window. A search, a section or a group shows the list alone.</summary>
    private void UpdateFavouriteCards()
    {
        var favourites = _listMode == ConnectionListMode.All && _groupFilter is null && _searchQuery.IsEmpty &&
                         ConnectionsPage.ActualHeight >= FavouritesMinHeight * (1 + TextScale.WindowFactor) / 2
            ? Profiles.Where(profile => _favoriteIds.Contains(profile.Id)).OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray()
            : [];
        var room = CardPanel.Columns(ConnectionsPage.ActualWidth) * (ConnectionsPage.ActualHeight >= TwoCardRowsMinHeight * TextScale.WindowFactor ? 2 : 1);
        var cards = favourites.Take(room).ToArray();
        if (FavouriteCards.ItemsSource is not ConnectionProfile[] shown || !shown.SequenceEqual(cards)) FavouriteCards.ItemsSource = cards;
        AllFavouritesButton.Visibility = favourites.Length > cards.Length ? Visibility.Visible : Visibility.Collapsed;
        FavouritesPanel.Visibility = cards.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void GroupsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switchingLayout || GroupsList.SelectedItem is not HomeGroup group) return;
        // A saved view has its own search; the group is chosen among all connections.
        if (_activeSavedView is not null) ClearDiscoverySearch();
        _groupFilter = group.Path;
        _listMode = ConnectionListMode.All;
        _switchingLayout = true;
        try { CheckSection(); }
        finally { _switchingLayout = false; }
        ApplyListMode();
    }

    /// <summary>The groups, and on Home the pinned views, are as tall as they are; the wheel scrolls the navigation around them.</summary>
    private void Navigation_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer { ScrollableHeight: > 0 } || (sender as FrameworkElement)?.Parent is not UIElement around) return;
        e.Handled = true;
        around.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sender });
    }

    private void GroupsList_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ProfileDragFormat)) return;
        var target = NavigationDropTarget(e);
        e.Effects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        SetDropTarget(target?.Item);
        e.Handled = true;
    }

    private void GroupsList_DragLeave(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ProfileDragFormat)) SetDropTarget(null);
    }

    private void GroupsList_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ProfileDragFormat)) return;
        e.Handled = true;
        var target = NavigationDropTarget(e);
        SetDropTarget(null);
        if (target is { Group: var group, Ids: var ids }) ReviewDroppedMove(ids, group);
    }

    private (Control Item, string Group, HashSet<Guid> Ids)? NavigationDropTarget(DragEventArgs e) =>
        e.OriginalSource is DependencyObject source &&
        ItemsControl.ContainerFromElement(GroupsList, source) is ListBoxItem { DataContext: HomeGroup group } item &&
        MovableIds(e, group.Path) is { } ids
            ? (item, group.Path, ids) : null;

    private void AllFavourites_Click(object sender, RoutedEventArgs e)
    {
        SetListMode(ConnectionListMode.Favorites);
        ShowFavoritesButton.Focus();
    }

    private void FavouriteCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ConnectionProfile profile }) OpenTab(profile);
    }

    /// <summary>A card has the list's menu, for its own connection.</summary>
    private void FavouriteCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { DataContext: ConnectionProfile profile }) return;
        SelectOnly(profile);
        UpdateWakeMenuItem();
    }

    private void RowConnect_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: ConnectionProfile profile }) OpenTab(profile);
    }

    /// <summary>The row's … button: the same menu as a right-click, for the selection when the row is part of it.</summary>
    private void RowMore_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: ConnectionProfile profile } button) return;
        if (!ConnectionsList.SelectedItems.Contains(profile)) SelectOnly(profile);
        // Placed from the list, not from the button: a menu takes its colours from what it is placed on, and the button is in a chosen row.
        OpenListMenu(ConnectionsList, new Rect(button.TranslatePoint(default, ConnectionsList), button.RenderSize));
    }

    /// <summary>The list's menu below a button. Empty means the target itself.</summary>
    private void OpenListMenu(UIElement target, Rect button)
    {
        if (ConnectionsList.ContextMenu is not { } menu) return;
        UpdateWakeMenuItem();
        menu.PlacementTarget = target;
        menu.PlacementRectangle = button;
        menu.Placement = PlacementMode.Bottom;
        menu.Closed += Reset;
        menu.IsOpen = true;

        void Reset(object? closed, RoutedEventArgs args)
        {
            menu.Closed -= Reset;
            menu.Placement = PlacementMode.MousePoint;
            menu.PlacementRectangle = Rect.Empty;
        }
    }

    private void SelectOnly(ConnectionProfile profile)
    {
        ConnectionsList.UnselectAll();
        ConnectionsList.SelectedItem = profile;
    }

    /// <summary>Home's order: by name, whatever the group.</summary>
    private sealed class NameOrderComparer : IComparer
    {
        public static readonly NameOrderComparer Instance = new();

        public int Compare(object? x, object? y) =>
            string.Compare((x as ConnectionProfile)?.Name, (y as ConnectionProfile)?.Name, StringComparison.CurrentCultureIgnoreCase);
    }
}
