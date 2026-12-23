using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Media;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using PasswordBox = System.Windows.Controls.PasswordBox;
using TextBox = System.Windows.Controls.TextBox;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace RDCM;

/// <summary>Command registry wiring: keyboard routing, the command palette, and the shortcut reference.</summary>
public partial class MainWindow
{
    private const string ConnectionsCategory = "Connections";
    private const string SessionsCategory = "Sessions";
    private const string ViewCategory = "View";
    private const string HelpCategory = "Help";

    private readonly CommandRegistry _commands = new();
    private CommandPalette? _palette;
    private string? _sessionStatus;
    private Guid _sessionStatusOf;

    /// <summary>The selected connection when exactly one is selected (A3); null for none or several.</summary>
    private ConnectionProfile? SelectedProfile =>
        ConnectionsList.SelectedItems.Count == 1 ? ConnectionsList.SelectedItem as ConnectionProfile : null;

    private WorkspaceTab? CurrentTab => WorkspaceTabs.SelectedItem is TabItem { Tag: WorkspaceTab tab } ? tab : null;

    private void RegisterCommands()
    {
        // Connections
        _commands.Add(new AppCommand
        {
            Id = "connection.new", Title = "New connection…", Category = ConnectionsCategory, Icon = "\uE710",
            Shortcut = new(Key.N, ModifierKeys.Control), Keywords = "add create connection profile",
            Execute = () => Add_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.addseveral", Title = "Add several connections…", Category = ConnectionsCategory, Icon = "\uECC8",
            Keywords = "add create many multiple list paste range pattern servers hosts bulk", Execute = AddSeveral
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.quick", Title = "Quick Connect…", Category = ConnectionsCategory, Icon = "\uE945",
            Shortcut = new(Key.N, ModifierKeys.Control | ModifierKeys.Shift), AllowInTextInput = false,
            Keywords = "temporary private unsaved connection", Execute = ShowQuickConnect
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.templates", Title = "Manage connection templates…", Category = ConnectionsCategory, Icon = "\uE8A5",
            Keywords = "defaults reusable port group username tags local resources display", Execute = ShowTemplates
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.applytemplate", Title = "Apply a template to selected connections…", Category = ConnectionsCategory,
            Icon = "\uE8A5", Keywords = "template copy defaults bulk multiple group username tags local resources display",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Count > 0, Execute = ShowTemplates
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.connect", Title = "Connect to selected connection", ReferenceTitle = "Connect", Category = ConnectionsCategory,
            Icon = "\uE768", Shortcut = new(Key.Enter, ModifierKeys.Control), ShortcutText = "Enter or Ctrl+Enter",
            ShowInPalette = false, CanExecute = () => SelectedProfile is not null,
            UnavailableReason = SingleSelectionReason, MultiSelection = MultiSelectionBehaviour.SingleOnly,
            Execute = () => Connect_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.connectselected", Title = "Connect to selected connections", ReferenceTitle = "Connect all selected", Category = ConnectionsCategory,
            Icon = "\uE768", Shortcut = new(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift),
            Keywords = "open all several many tabs bulk", CanExecute = () => SelectedProfiles.Count > 0,
            UnavailableReason = () => ProfileSelection.AllSelectedReason(SelectedProfiles.Count),
            MultiSelection = MultiSelectionBehaviour.AllSelected, Execute = ConnectSelected
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.edit", Title = "Edit selected connection…", ReferenceTitle = "Edit", Category = ConnectionsCategory, Icon = "\uE70F",
            Shortcut = new(Key.F2), Keywords = "change rename properties",
            UnavailableReason = SingleSelectionReason, MultiSelection = MultiSelectionBehaviour.SingleOnly,
            CanExecute = () => SelectedProfile is not null, Execute = () => Edit_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.bulkedit", Title = "Edit selected connections together…", Category = ConnectionsCategory,
            Keywords = "bulk multiple many group tags username local resources move",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Count > 1,
            // Go to… explains the command while one connection is selected; with none it stays hidden, like Edit.
            UnavailableReason = () => SelectedProfiles.Count == 1 ? ProfileSelection.AllSelectedReason(1, minimum: 2) : null,
            Execute = BulkEditSelected
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.move", Title = "Move selected connections to group…", Category = ConnectionsCategory,
            Icon = "", Keywords = "group folder organise organize nested parent child bulk multiple",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Count > 0, Execute = MoveSelectedToGroup
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.duplicate", Title = "Duplicate selected connection…", Category = ConnectionsCategory,
            Icon = "\uF413", Keywords = "copy clone", CanExecute = () => SelectedProfile is not null,
            UnavailableReason = SingleSelectionReason, MultiSelection = MultiSelectionBehaviour.SingleOnly,
            Execute = DuplicateSelected
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.copyaddress", Title = "Copy address of selected connections", ReferenceTitle = "Copy address", Category = ConnectionsCategory,
            Icon = "\uE8C8", Shortcut = new(Key.C, ModifierKeys.Control), AllowInTextInput = false,
            Keywords = "copy clipboard host port computer name address paste",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Count > 0, Execute = CopySelectedAddresses
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.check", Title = "Check connection to selected connections", Category = ConnectionsCategory,
            Icon = "\uE9D9", Keywords = "reachable reachability online offline ping port name lookup resolve test diagnose",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Count is > 0 and <= ConnectionCheckBatch.MaxConnections,
            UnavailableReason = () => SelectedProfiles.Count > ConnectionCheckBatch.MaxConnections
                ? ConnectionCheckBatch.TooMany(SelectedProfiles.Count) : null,
            Execute = CheckSelectedConnections
        });
        _commands.Add(new AppCommand
        {
            // A13: hidden unless a selected connection has a MAC address, like the list's menu item.
            Id = "connection.wake", Title = "Wake selected connections", Category = ConnectionsCategory,
            Icon = "\uE7E8", Keywords = "wake on lan wol magic packet power on turn on start sleep asleep computer",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Any(profile => profile.WakeOnLan is not null), Execute = WakeSelectedConnections
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.favorite", Title = "Add or remove selected connection from favourites", ReferenceTitle = "Add or remove favourite",
            Category = ConnectionsCategory, Icon = "\uE734", Shortcut = new(Key.D, ModifierKeys.Control),
            Keywords = "star pin favorite", CanExecute = () => SelectedProfile is not null,
            UnavailableReason = SingleSelectionReason, MultiSelection = MultiSelectionBehaviour.SingleOnly,
            Execute = () => ToggleFavorite(SelectedProfile!)
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.remove", Title = "Remove selected connection…", ReferenceTitle = "Remove", Category = ConnectionsCategory,
            Icon = "\uE74D", Shortcut = new(Key.Delete), AllowInTextInput = false, Keywords = "delete bulk multiple",
            MultiSelection = MultiSelectionBehaviour.AllSelected,
            CanExecute = () => SelectedProfiles.Count > 0, Execute = () => Remove_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.import", Title = "Import connections…", Category = ConnectionsCategory, Icon = "\uE8B5",
            Keywords = "json load", Execute = () => Import_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.export", Title = "Export connections…", Category = ConnectionsCategory, Icon = "\uEDE1",
            Keywords = "json save backup csv spreadsheet inventory selected group subset",
            Execute = () => Export_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.restore", Title = "Restore connections…", Category = ConnectionsCategory, Icon = "\uE777",
            Keywords = "backup recover undo import recovery point", Execute = () => RestoreProfiles_Click(this, new RoutedEventArgs())
        });
        _commands.Add(new AppCommand
        {
            // A20: text fields keep their own Ctrl+Z; elsewhere it undoes the last profile change while the file still matches.
            Id = "connection.undo", Title = "Undo last connection change", ReferenceTitle = "Undo last change", Category = ConnectionsCategory, Icon = "",
            Shortcut = new(Key.Z, ModifierKeys.Control), AllowInTextInput = false, Keywords = "revert back restore mistake",
            CanExecute = () => _undo is not null, Execute = UndoLastProfileChange
        });
        _commands.Add(new AppCommand
        {
            Id = "workspace.backup", Title = "Back up workspace…", Category = ConnectionsCategory, Icon = "\uE74E",
            Keywords = "export portable configuration", ShowInReference = false, Execute = () => ShowWorkspaceBackup()
        });
        _commands.Add(new AppCommand
        {
            Id = "connection.clearsearch", Title = "Clear connection search", ReferenceTitle = "Clear search", Category = ConnectionsCategory,
            ShortcutText = "Esc", ShowInPalette = false
        });

        // Sessions
        _commands.Add(new AppCommand
        {
            Id = "session.next", Title = "Next session tab", ReferenceTitle = "Next tab", Category = SessionsCategory, Icon = "\uE76C",
            Shortcut = new(Key.Tab, ModifierKeys.Control), CanExecute = () => Tabs.Count > (CurrentTab is null ? 0 : 1),
            Execute = () => SelectTabByOffset(1)
        });
        _commands.Add(new AppCommand
        {
            Id = "session.previous", Title = "Previous session tab", ReferenceTitle = "Previous tab", Category = SessionsCategory, Icon = "\uE76B",
            Shortcut = new(Key.Tab, ModifierKeys.Control | ModifierKeys.Shift), CanExecute = () => Tabs.Count > (CurrentTab is null ? 0 : 1),
            Execute = () => SelectTabByOffset(-1)
        });
        // B12: move the current tab one place; the session stays as it is.
        _commands.Add(new AppCommand
        {
            Id = "session.moveleft", Title = "Move tab left", Category = SessionsCategory, Icon = "\uE76B",
            ActsOnCurrentSession = true,
            Shortcut = new(Key.PageUp, ModifierKeys.Control | ModifierKeys.Shift), Keywords = "reorder order position drag",
            CanExecute = () => CurrentTab is { } tab && Tabs.IndexOf(tab) > 0,
            Execute = () => { if (CurrentTab is { } tab) MoveTab(tab, Tabs.IndexOf(tab) - 1); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.moveright", Title = "Move tab right", Category = SessionsCategory, Icon = "\uE76C",
            ActsOnCurrentSession = true,
            Shortcut = new(Key.PageDown, ModifierKeys.Control | ModifierKeys.Shift), Keywords = "reorder order position drag",
            CanExecute = () => CurrentTab is { } tab && Tabs.IndexOf(tab) is var index && index >= 0 && index < Tabs.Count - 1,
            Execute = () => { if (CurrentTab is { } tab) MoveTab(tab, Tabs.IndexOf(tab) + 1); }
        });
        // B16: the current session in a window of its own, and back.
        _commands.Add(new AppCommand
        {
            Id = "session.newwindow", Title = "Move to new window", Category = SessionsCategory, Icon = "\uE8A7",
            ActsOnCurrentSession = true, Keywords = "session separate window detach undock pop out monitor",
            CanExecute = () => CurrentTab is { SeparateWindow: null } tab && SeparateWindowUnavailableReason(tab) is null,
            Execute = () => { if (CurrentTab is { } tab) MoveToSeparateWindow(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.backtotabs", Title = "Move back to tabs", Category = SessionsCategory, Icon = "\uE73F",
            ActsOnCurrentSession = true, Keywords = "session separate window attach dock tab",
            CanExecute = () => CurrentTab is { SeparateWindow: not null } tab && MoveUnavailableReason(tab) is null,
            Execute = () => { if (CurrentTab is { } tab) MoveBackToTabs(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.goto", Title = "Go to session tab 1 to 8, or 9 for the last", ReferenceTitle = "Go to tab 1 to 8, or the last", Category = SessionsCategory,
            ShortcutText = "Ctrl+1…9", ShowInPalette = false
        });
        for (var number = 1; number <= 8; number++)
        {
            var index = number - 1;
            _commands.Add(new AppCommand
            {
                Id = $"session.goto.{number}", Title = $"Go to session tab {number}", Category = SessionsCategory,
                Shortcut = new(Key.D0 + number, ModifierKeys.Control), ShowInPalette = false, ShowInReference = false,
                CanExecute = () => index < Tabs.Count,
                Execute = () => SelectTabFromKeyboard(() => WorkspaceTabs.SelectedItem = Tabs[index].Container)
            });
        }
        // O22: as in browsers, 9 is the last tab however many there are.
        _commands.Add(new AppCommand
        {
            Id = "session.goto.9", Title = "Go to last session tab", Category = SessionsCategory,
            Shortcut = new(Key.D9, ModifierKeys.Control), ShowInPalette = false, ShowInReference = false, CanExecute = () => Tabs.Count > 0,
            Execute = () => SelectTabFromKeyboard(() => WorkspaceTabs.SelectedItem = Tabs[^1].Container)
        });
        _commands.Add(new AppCommand
        {
            Id = "session.list", Title = "Show all open sessions…", Category = SessionsCategory, Icon = "",
            Keywords = "tabs overflow list switch find state", ShowInReference = false,
            CanExecute = () => Tabs.Count > 0, Execute = ShowSessionList
        });
        _commands.Add(new AppCommand
        {
            Id = "session.saveasconnection", Title = "Save Quick Connect session as connection…", Category = SessionsCategory, Icon = "\uE74E",
            ActsOnCurrentSession = true,
            Keywords = "keep add new connection profile remember temporary private",
            CanExecute = () => CurrentTab is { PendingClose: false, Identity.IsTransient: true },
            Execute = () => { if (CurrentTab is { } tab) SaveSessionAsConnection(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.reopen", Title = "Reopen closed session tab", ReferenceTitle = "Reopen closed tab", Category = SessionsCategory, Icon = "\uE7A7",
            Shortcut = new(Key.T, ModifierKeys.Control | ModifierKeys.Shift),
            Keywords = "undo close restore recently closed tab again",
            CanExecute = () => NextClosedProfile() is not null, Execute = ReopenClosedTab
        });
        _commands.Add(new AppCommand
        {
            Id = "session.reconnect", Title = "Reconnect current session", Category = SessionsCategory, Icon = "\uE72C",
            ActsOnCurrentSession = true,
            Keywords = "retry refresh", CanExecute = () => CurrentTab is { PendingClose: false } tab && CanReconnect(tab.Snapshot?.State ?? RdpSessionState.Created),
            Execute = () => { if (CurrentTab is { } tab) ReconnectTab(tab); }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.fullscreen", Title = "Full screen current session", Category = SessionsCategory, Icon = "",
            ActsOnCurrentSession = true,
            Keywords = "fullscreen maximize maximise monitor ctrl+alt+break",
            CanExecute = () => CurrentTab is { } tab && FullScreenUnavailableReason(tab) is null,
            UnavailableReason = () => CurrentTab is { } tab ? FullScreenUnavailableReason(tab) : null,
            // After the palette has closed, so the control's full screen doesn't open behind it.
            Execute = () =>
            {
                if (CurrentTab is { } tab)
                {
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => EnterFullScreen(tab)));
                }
            }
        });
        _commands.Add(new AppCommand
        {
            Id = "session.disconnect", Title = "Disconnect current session", Category = SessionsCategory, Icon = "\uE73B",
            ActsOnCurrentSession = true,
            Keywords = "cancel stop", CanExecute = () => CurrentTab is { } tab && CanDisconnect(tab.Snapshot?.State ?? RdpSessionState.Created),
            Execute = () => CurrentTab?.Session.DisconnectSession()
        });
        _commands.Add(new AppCommand
        {
            Id = "session.close", Title = "Close current session tab", ReferenceTitle = "Close tab", Category = SessionsCategory, Icon = "\uE711",
            ActsOnCurrentSession = true,
            Shortcut = new(Key.W, ModifierKeys.Control), ShowInReference = false, CanExecute = () => CurrentTab is not null,
            Execute = () => CloseTab(CurrentTab!, confirm: true)
        });
        // O22: Windows' own key for closing a tab. The shortcut list has both keys in one line.
        _commands.Add(new AppCommand
        {
            Id = "session.close.f4", Title = "Close current session tab", ReferenceTitle = "Close tab", Category = SessionsCategory, Icon = "\uE711",
            Shortcut = new(Key.F4, ModifierKeys.Control), ShortcutText = "Ctrl+W or Ctrl+F4", ShowInPalette = false,
            CanExecute = () => CurrentTab is not null, Execute = () => CloseTab(CurrentTab!, confirm: true)
        });
        RegisterRecoveryCommands();
        // Reference only (B4): the Remote Desktop control handles these keys, when Settings lets it, and reports them; RDCM never routes them.
        _commands.Add(new AppCommand
        {
            Id = "session.release.left", Title = "From a windowed remote desktop, move focus to the connection list", ReferenceTitle = "Go to connection list",
            Category = SessionsCategory, ShortcutText = SessionFocusRelease.LeftKeys, ShowInPalette = false
        });
        _commands.Add(new AppCommand
        {
            Id = "session.release.right", Title = "From a windowed remote desktop, move focus to the session tab", ReferenceTitle = "Go to session tab",
            Category = SessionsCategory, ShortcutText = SessionFocusRelease.RightKeys, ShowInPalette = false
        });

        // View
        _commands.Add(new AppCommand
        {
            Id = "view.palette", Title = "Go to…", ReferenceTitle = "Open Go to…", Category = ViewCategory, Icon = "\uE721",
            Shortcut = new(Key.P, ModifierKeys.Control | ModifierKeys.Shift), ShowInPalette = false,
            Execute = () => ShowCommandPalette()
        });
        _commands.Add(new AppCommand
        {
            Id = "view.search", Title = "Search connections", Category = ViewCategory, Icon = "\uE721",
            Shortcut = new(Key.F, ModifierKeys.Control), Keywords = "find filter", Execute = FocusSearch
        });
        _commands.Add(new AppCommand
        {
            Id = "view.filters", Title = "Add connection filters…", Category = ViewCategory, Icon = "\uE71C",
            Keywords = "group tag environment favourite recent search", Execute = ShowConnectionFilters
        });
        _commands.Add(new AppCommand
        {
            Id = "view.saved", Title = "Manage saved views…", Category = ViewCategory, Icon = "\uE728",
            Keywords = "save current search filters", Execute = ShowSavedViews
        });
        _commands.Add(new AppCommand
        {
            Id = "view.tags", Title = "Manage tags…", Category = ViewCategory, Icon = "\uE8EC",
            Keywords = "rename delete tag classification", Execute = ShowTags
        });
        _commands.Add(new AppCommand
        {
            Id = "view.workspaceCheck", Title = "Check workspace…", Category = ViewCategory, Icon = "\uE9D5",
            Keywords = "health duplicates invalid unused tags empty groups saved views stale cleanup tidy",
            Execute = CheckWorkspace
        });
        _commands.Add(new AppCommand
        {
            Id = "view.sidebar", Title = "Show or hide the connection list", ReferenceTitle = "Show or hide the list", Category = ViewCategory, Icon = "\uE90C",
            Shortcut = new(Key.B, ModifierKeys.Control), Keywords = "panel toggle",
            CanExecute = () => !_onHome, UnavailableReason = () => _onHome ? "Home always shows the connections." : null,
            Execute = () => SetSidebarCollapsed(ProfileSidebar.Visibility == Visibility.Visible)
        });
        _commands.Add(new AppCommand
        {
            Id = "view.home", Title = "Go to Home", Category = ViewCategory, Icon = "\uE80F",
            Shortcut = new(Key.D0, ModifierKeys.Control), Keywords = "connections favourites start tab", Execute = ShowHome
        });
        _commands.Add(new AppCommand
        {
            Id = "view.all", Title = "Show all connections", Category = ViewCategory, Icon = "\uE80A",
            Keywords = "filter list", Execute = () => ShowListMode(ConnectionListMode.All)
        });
        _commands.Add(new AppCommand
        {
            Id = "view.favorites", Title = "Show favourite connections", Category = ViewCategory, Icon = "\uE734",
            Keywords = "filter favorites starred", Execute = () => ShowListMode(ConnectionListMode.Favorites)
        });
        _commands.Add(new AppCommand
        {
            Id = "view.recent", Title = "Show recent connections", Category = ViewCategory, Icon = "\uE81C",
            Keywords = "filter history", Execute = () => ShowListMode(ConnectionListMode.Recent)
        });
        _commands.Add(new AppCommand
        {
            Id = "view.compact", Title = "Turn compact connection list on or off", Category = ViewCategory,
            Icon = "\uE8FD", Keywords = "density dense", Execute = () => CompactListToggle.IsChecked = !IsCompactList
        });
        _commands.Add(new AppCommand
        {
            Id = "view.settings", Title = "Settings…", Category = ViewCategory, Icon = "",
            Shortcut = new(Key.OemComma, ModifierKeys.Control), Keywords = "preferences options appearance theme density compact",
            Execute = ShowSettings
        });
        foreach (var appearance in new[] { "System", "Light", "Dark" })
        {
            _commands.Add(new AppCommand
            {
                Id = $"view.appearance.{appearance.ToLowerInvariant()}",
                Title = $"Appearance: {appearance}", Category = ViewCategory, Icon = "\uE790",
                Keywords = "theme colour color mode settings",
                CanExecute = () => !string.Equals(_settings.Appearance, appearance, StringComparison.Ordinal),
                Execute = () => SetAppearance(appearance)
            });
        }

        // Help
        _commands.Add(new AppCommand
        {
            Id = "help.shortcuts", Title = "Keyboard shortcuts", Category = HelpCategory, Icon = "\uE765",
            Shortcut = new(Key.F1), Keywords = "keys help reference hotkeys", Execute = ShowShortcutReference
        });
    }

    /// <summary>
    /// The modifier keys a shortcut is matched with. Always the keyboard's state in the app; checks substitute it because a
    /// synthetic key event can't hold Ctrl down, and then still go through this handler.
    /// </summary>
    internal Func<ModifierKeys> ShortcutModifiers { get; set; } = () => Keyboard.Modifiers;

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Keys typed into a remote desktop belong to the remote computer, never to RDCM's shortcuts.
        // Keys in an open dropdown or menu (a popup) belong to that popup: Esc closes it, Delete doesn't remove.
        var source = e.OriginalSource as DependencyObject;
        if (IsInsideSessionHost(source) || IsInsidePopup(source))
        {
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && (CancelWorkspaceCheck() || ClearDiscoverySearch())) e.Handled = true;
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Enter && e.OriginalSource is TextBox { AcceptsReturn: true })
        {
            return;
        }
        var inTextInput = e.OriginalSource is TextBoxBase or PasswordBox;
        if (_commands.FindByShortcut(key, ShortcutModifiers(), inTextInput) is not { } command)
        {
            // With one session Ctrl+Tab has nowhere to go; WPF's own tab control would leave it for Home.
            if (key == Key.Tab && ShortcutModifiers().HasFlag(ModifierKeys.Control)) e.Handled = true;
            return;
        }
        command.Execute();
        e.Handled = true;
    }

    private void ShowQuickConnect()
    {
        var dialog = new QuickConnectDialog { Owner = DialogOwner };
        if (dialog.ShowDialog() == true)
        {
            OpenQuickConnect(dialog.Endpoint);
        }
    }

    private static bool IsInsideSessionHost(DependencyObject? element) => SessionKeyRouting.IsFromSessionHost(element);

    private bool IsInsidePopup(DependencyObject? element)
    {
        if (element is Visual visual && PresentationSource.FromVisual(visual)?.RootVisual is { } root &&
            !ReferenceEquals(root, this))
        {
            return true;
        }
        for (; element is not null; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is System.Windows.Controls.ComboBox { IsDropDownOpen: true })
            {
                return true;
            }
        }
        return false;
    }

    private void SelectTabByOffset(int offset)
    {
        // From Home, the next session is the first and the previous one the last.
        var current = CurrentTab is { } tab ? Tabs.IndexOf(tab) : offset > 0 ? -1 : 0;
        SelectTabFromKeyboard(() => WorkspaceTabs.SelectedItem = Tabs[(current + offset + Tabs.Count) % Tabs.Count].Container);
    }

    /// <summary>
    /// Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+1 to 9 leave keyboard focus on the tab they select when it was in the tabs, as
    /// Go to… does, rather than on the first button of the tab's toolbar, where WPF would put it (and a typed Space or Enter
    /// would open the connection security details). They don't send the keyboard into the session: Ctrl+Tab typed there
    /// belongs to the remote desktop, so a keyboard user could go no further, and not every host lets Ctrl+Alt+Left or Right
    /// bring the keyboard back. A click on a tab sends it (<see cref="FocusSessionAfterTabClick"/>).
    /// </summary>
    private void SelectTabFromKeyboard(Action select)
    {
        var inTabs = WorkspaceTabs.IsKeyboardFocusWithin;
        select();
        if (inTabs && WorkspaceTabs.SelectedItem is TabItem selected)
        {
            selected.Focus();
        }
    }

    /// <summary>
    /// B12: moves a tab to another place in the strip and says where. The selected tab never leaves the strip's items:
    /// the tabs it passes move instead, so the selection, keyboard focus and its session's windows stay as they are. (The
    /// strip keeps its own items, rather than a bound list, so each tab stays the logical parent of its session view and
    /// events from the view, such as a right-click for the tab menu, still pass through the tab.)
    /// </summary>
    private void MoveTab(WorkspaceTab tab, int to)
    {
        var from = Tabs.IndexOf(tab);
        if (from < 0 || to < 0 || to >= Tabs.Count || to == from) return;
        Tabs.Move(from, to);
        var items = WorkspaceTabs.Items;
        // Home is the strip's first item.
        var home = items.IndexOf(HomeTab) + 1;
        if (ReferenceEquals(WorkspaceTabs.SelectedItem, tab.Container))
        {
            var step = to > from ? 1 : -1;
            for (var index = from + step; index != to + step; index += step)
            {
                var passed = items[index + home];
                items.RemoveAt(index + home);
                items.Insert(index + home - step, passed);
            }
        }
        else
        {
            items.Remove(tab.Container);
            items.Insert(to + home, tab.Container);
        }
        StatusText.Text = $"Moved {SessionLabel(tab)} to position {to + 1} of {Tabs.Count}.";
    }

    private const string TabDragFormat = "RDCM.WorkspaceTab";
    private (WorkspaceTab Tab, System.Windows.Point Start)? _tabDragStart;

    /// <summary>
    /// B12: drag a tab's header onto another tab's header to move it there. Within the strip only: the session below is
    /// its own window, so a drag can't cross it. A press on the header's buttons (Close) never starts a drag.
    /// </summary>
    private void AllowTabDrag(WorkspaceTab tab)
    {
        var item = tab.Container;
        item.AllowDrop = true;
        item.PreviewMouseLeftButtonDown += (_, args) => _tabDragStart =
            args.OriginalSource is DependencyObject source && IsWithinButton(source, item) ? null : (tab, args.GetPosition(item));
        item.PreviewMouseLeftButtonUp += (_, _) => _tabDragStart = null;
        item.MouseLeave += (_, _) => _tabDragStart = null;
        item.PreviewMouseMove += (_, args) =>
        {
            if (_tabDragStart is not { } start || start.Tab != tab || args.LeftButton != MouseButtonState.Pressed) return;
            var moved = args.GetPosition(item) - start.Start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _tabDragStart = null;
            DragDrop.DoDragDrop(item, new System.Windows.DataObject(TabDragFormat, tab), System.Windows.DragDropEffects.Move);
            EndTabDrag(tab);
        };
        // Only tab drags are handled here; files dropped on a tab still reach the window's import.
        item.DragOver += (_, args) =>
        {
            if (!args.Data.GetDataPresent(TabDragFormat)) return;
            args.Effects = DraggedTab(args) is { } source && source != tab
                ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
            args.Handled = true;
        };
        item.Drop += (_, args) =>
        {
            if (!args.Data.GetDataPresent(TabDragFormat)) return;
            if (DraggedTab(args) is { } source) DropTab(source, tab);
            args.Handled = true;
        };
    }

    /// <summary>
    /// The press that started the drag selected the tab, and for a tab that wasn't selected WPF then moved focus to the first
    /// button of its toolbar (where Space or Enter would open the connection security details); the drag takes the release a
    /// click ends with. So a drag ends like a click on the tab (<see cref="FocusSessionAfterTabClick"/>), moved or not: a
    /// connected session gets the keyboard, otherwise the tab keeps it.
    /// </summary>
    private void EndTabDrag(WorkspaceTab tab) => FocusSessionAfterTabClick(tab);

    private WorkspaceTab? DraggedTab(System.Windows.DragEventArgs args) =>
        args.Data.GetDataPresent(TabDragFormat) && args.Data.GetData(TabDragFormat) is WorkspaceTab tab && Tabs.Contains(tab) ? tab : null;

    /// <summary>B12: a tab dropped on another tab's header takes that tab's place.</summary>
    private void DropTab(WorkspaceTab source, WorkspaceTab target) => MoveTab(source, Tabs.IndexOf(target));

    private static bool IsWithinButton(DependencyObject element, DependencyObject stop)
    {
        for (var current = element; current is not null && !ReferenceEquals(current, stop);
             current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase) return true;
        }
        return false;
    }

    private void FocusSearch()
    {
        if (ProfileSidebar.Visibility != Visibility.Visible)
        {
            SetSidebarCollapsed(false);
            UpdateLayout();
        }
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void ShowListMode(ConnectionListMode mode)
    {
        if (ProfileSidebar.Visibility != Visibility.Visible)
        {
            SetSidebarCollapsed(false);
        }
        SetListMode(mode);
    }

    private void DuplicateSelected()
    {
        if (SelectedProfile is not { } source)
        {
            return;
        }
        AddFromEditor(new ProfileDialog(source, Profiles.ToList(), duplicate: true));
    }

    /// <summary>
    /// A22: keeps a Quick Connect tab's computer, port and user name as a new connection, only when the user saves the
    /// editor. The open tab stays a private Quick Connect session.
    /// </summary>
    private void SaveSessionAsConnection(WorkspaceTab tab)
    {
        if (tab.Identity.IsTransient && !tab.PendingClose)
        {
            AddFromEditor(ProfileDialog.ForQuickConnectSession(tab.Identity, Profiles.ToList()));
        }
    }

    /// <summary>Shows an editor for a new connection and adds what it saves, selected and undoable.</summary>
    private void AddFromEditor(ProfileDialog dialog)
    {
        dialog.Owner = DialogOwner;
        if (dialog.ShowDialog() != true)
        {
            OpenRequestedProfile(dialog);
            return;
        }

        var before = CaptureBeforeChange();
        Profiles.Add(dialog.Profile);
        if (!SaveProfiles())
        {
            Profiles.Remove(dialog.Profile);
            return;
        }
        RefreshProfileView();
        ConnectionsList.SelectedItem = dialog.Profile;
        ConnectionsList.ScrollIntoView(dialog.Profile);
        OfferUndo($"added “{dialog.Profile.Name}”", before, dialog.ConnectAfterSave ? null : $"Saved {dialog.Profile.Name}");
        if (dialog.ConnectAfterSave)
        {
            OpenTab(dialog.Profile);
        }
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e) => DuplicateSelected();

    private void ShortcutReference_Click(object sender, RoutedEventArgs e) => ShowShortcutReference();

    private void ShowShortcutReference()
    {
        new ShortcutReferenceDialog(_commands.Commands) { Owner = DialogOwner }.ShowDialog();
    }

    private void CommandPalette_Click(object sender, RoutedEventArgs e) => ShowCommandPalette();

    /// <param name="sessions">Open in Sessions mode: every open tab with its state, filtered as you type (B19).</param>
    private void ShowCommandPalette(string initialText = "", bool sessions = false)
    {
        if (_palette is not null)
        {
            if (sessions) _palette.ShowSessions();
            _palette.Activate();
            return;
        }

        var palette = new CommandPalette(BuildPaletteItems(), Profiles.Count, initialText, ReadPaletteSessions, PaletteContext()?.Name)
            { Owner = this };
        if (sessions) palette.ShowSessions();
        palette.PlaceOver((FrameworkElement)Content);
        palette.Closed += (_, _) =>
        {
            _palette = null;
            if (palette.ChosenSessionId is { } sessionId)
            {
                Dispatcher.BeginInvoke(() => ActivatePaletteSession(sessionId), System.Windows.Threading.DispatcherPriority.Input);
            }
            else if (palette.ChosenItem is { } item)
            {
                // Run after the palette is gone so dialogs are owned by, and focus returns to, the main window.
                Dispatcher.BeginInvoke(item.Execute, System.Windows.Threading.DispatcherPriority.Input);
            }
        };
        _palette = palette;
        palette.Show();
    }

    /// <summary>C8: Go to…'s current item: one session, or the selected connections.</summary>
    private sealed record PaletteTarget(string Name, Guid? SessionId, IReadOnlyList<Guid> ProfileIds);

    // C8: whether keyboard focus was last in the session area, not counting the Go to… button, so opening Go to… by
    // its button still knows.
    private bool _sessionAreaFocused;

    private void TrackSessionAreaFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is Visual target && !ReferenceEquals(target, CommandPaletteButton))
            _sessionAreaFocused = WorkspaceTabs.IsAncestorOf(target);
    }

    /// <summary>
    /// C8: the item Go to… offers actions for: the current session when focus was last in the session area, otherwise the
    /// selected connections, otherwise the current session. A Quick Connect session is named by its private label.
    /// </summary>
    private PaletteTarget? PaletteContext()
    {
        var tab = CurrentTab is { PendingClose: false } current ? current : null;
        if (tab is not null && _sessionAreaFocused) return ForSession(tab);
        var selected = SelectedProfiles;
        if (selected.Count > 0)
            return new(selected.Count == 1 ? selected[0].Name : $"{selected.Count} selected connections", null,
                [.. selected.Select(profile => profile.Id)]);
        return tab is null ? null : ForSession(tab);

        static PaletteTarget ForSession(WorkspaceTab tab) => new(SessionLabel(tab), tab.Identity.SessionId, []);
    }

    /// <summary>C8: whether Go to…'s item is still the current one, so an action never runs on a different item.</summary>
    private bool IsCurrentTarget(PaletteTarget target) => target.SessionId is { } sessionId
        ? CurrentTab?.Identity.SessionId == sessionId
        : SelectedProfiles.Select(profile => profile.Id).SequenceEqual(target.ProfileIds);

    private List<PaletteItem> BuildPaletteItems()
    {
        var context = PaletteContext();
        // C8: the item's own entry leads its actions, so Enter in a fresh Go to… only opens or shows it.
        var ownSession = context switch
        {
            { SessionId: { } id } => id,
            { ProfileIds: [var only] } => Tabs.FirstOrDefault(tab => tab.Identity.ProfileId == only && !tab.PendingClose &&
                tab.Snapshot?.State != RdpSessionState.Disposed)?.Identity.SessionId,
            _ => null
        };
        var items = new List<PaletteItem>();
        for (var index = 0; index < Tabs.Count; index++)
        {
            var tab = Tabs[index];
            if (tab.Snapshot?.State == RdpSessionState.Disposed) continue;

            var identity = tab.Identity;
            var profile = identity.ProfileId is { } id ? Profiles.FirstOrDefault(item => item.Id == id) : null;
            var sessionId = identity.SessionId;
            var session = ReadPaletteSession(tab, index + 1, ReferenceEquals(tab, CurrentTab));
            items.Add(new PaletteItem(PaletteItemKind.Session, session.Name, $"Tab {session.TabNumber}", "\uE737",
                $"Open session · {session.StateLabel}", null, () => ActivatePaletteSession(sessionId),
                identity.IsTransient ? [session.StateLabel] : [identity.Address, identity.Username, identity.Group], IsSuggested: true)
            {
                SearchProfile = profile,
                SearchSession = identity.IsTransient ? null : identity,
                IsFavourite = profile is not null && _favoriteIds.Contains(profile.Id),
                IsRecent = profile is not null && _recentRanks.ContainsKey(profile.Id),
                IsContextAction = sessionId == ownSession
            });
        }

        var open = Tabs.Select(tab => tab.Identity.ProfileId).ToHashSet();
        var recent = RecentProfiles.Select(profile => profile.Id).ToHashSet();
        var ordered = RecentProfiles
            .Concat(Profiles.Where(profile => _favoriteIds.Contains(profile.Id)))
            .Concat(Profiles)
            .DistinctBy(profile => profile.Id)
            .Where(profile => !open.Contains(profile.Id));
        foreach (var profile in ordered)
        {
            var label = recent.Contains(profile.Id) ? "Recent · Connect" : "Connect";
            var address = ConnectionSearch.Address(profile);
            var subtitle = string.IsNullOrWhiteSpace(profile.Username)
                ? $"{address} · {profile.Group}"
                : $"{address} · {profile.Username} · {profile.Group}";
            string[] details = [address, string.Join(" / ", GroupPath.Segments(profile.Group)), profile.Username];
            var target = profile;
            // C8: the one selected connection's own entry (Connect) is the first of its actions.
            var isSelected = context is { ProfileIds: [var only] } && only == profile.Id;
            items.Add(new PaletteItem(PaletteItemKind.Connection, profile.Name, subtitle, "\uE7F4", label, null,
                () =>
                {
                    if (Profiles.Contains(target))
                    {
                        ConnectionsList.SelectedItem = target;
                        OpenTab(target);
                    }
                },
                [],
                IsSuggested: isSelected || recent.Contains(profile.Id) || _favoriteIds.Contains(profile.Id))
            {
                SearchProfile = profile,
                Details = [.. details.Where(detail => !string.IsNullOrWhiteSpace(detail))],
                IsFavourite = _favoriteIds.Contains(profile.Id),
                IsRecent = _recentRanks.ContainsKey(profile.Id),
                IsContextAction = isSelected
            });
        }

        foreach (var command in _commands.Commands.Where(command => command.ShowInPalette))
        {
            // A command that can't run is hidden unless it explains why; then it is listed with the reason, not suggested.
            var available = command.CanExecute();
            var unavailable = available ? null : command.UnavailableReason?.Invoke();
            if (!available && unavailable is null)
            {
                continue;
            }
            var target = command;
            var isAction = context is not null && (context.SessionId is not null
                ? command.ActsOnCurrentSession
                : command.MultiSelection != MultiSelectionBehaviour.NotSelectionBased);
            items.Add(new PaletteItem(PaletteItemKind.Command, command.Title, unavailable, command.Icon, command.Category,
                command.DisplayShortcut,
                () =>
                {
                    if (isAction && !IsCurrentTarget(context!))
                    {
                        StatusText.Text = $"Nothing was done: Go to… listed this for {context!.Name}, which is no longer current.";
                    }
                    else if (target.CanExecute())
                    {
                        target.Execute();
                    }
                    else if (target.UnavailableReason?.Invoke() is { } reason)
                    {
                        StatusText.Text = reason;
                    }
                },
                [command.Category, command.Keywords], IsSuggested: available)
            {
                IsContextAction = isAction
            });
        }
        foreach (var view in _savedViews)
        {
            items.Add(new PaletteItem(PaletteItemKind.SavedView, view.Name, view.ListLabel, "\uE728", "Open saved view",
                null, () => OpenSavedView(view), ["saved view"], IsSuggested: false));
        }
        return items;
    }

    private IReadOnlyList<PaletteSession> ReadPaletteSessions()
    {
        var current = CurrentTab;
        var sessions = new List<PaletteSession>(Tabs.Count);
        for (var i = 0; i < Tabs.Count; i++)
        {
            var tab = Tabs[i];
            if (tab.Snapshot?.State != RdpSessionState.Disposed)
            {
                sessions.Add(ReadPaletteSession(tab, i + 1, ReferenceEquals(tab, current)));
            }
        }
        return sessions;
    }

    private static PaletteSession ReadPaletteSession(WorkspaceTab tab, int tabNumber, bool current)
    {
        var identity = tab.Identity;
        var snapshot = tab.Snapshot;
        var name = SessionLabel(tab);
        return new(identity.SessionId, name, snapshot?.State ?? RdpSessionState.Created, snapshot?.Failure?.Category,
            snapshot?.EndReason ?? RdpEndReason.None, tabNumber, current, identity.IsTransient, tab.PendingClose,
            !tab.PendingClose && snapshot?.NativeDialogOpen != true, tab.Recovery.Wait is not null, identity.Environment);
    }

    private void ActivatePaletteSession(Guid sessionId)
    {
        var tab = Tabs.FirstOrDefault(tab => tab.Identity.SessionId == sessionId);
        if (tab is null || tab.PendingClose || tab.Snapshot?.State == RdpSessionState.Disposed ||
            tab.Snapshot?.NativeDialogOpen == true || !WorkspaceTabs.Items.Contains(tab.Container))
        {
            return;
        }

        WorkspaceTabs.SelectedItem = tab.Container;
        tab.Container.Focus();
    }
}
