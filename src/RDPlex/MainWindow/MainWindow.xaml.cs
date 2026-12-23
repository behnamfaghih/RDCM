using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Forms.Integration;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace RDCM;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private const double SidebarMinWidth = 240;
    private const double SidebarMaxWidth = 440;

    private readonly ProfileStore _store;
    private readonly AppSettingsStore _settingsStore;
    private readonly TemplateStore _templateStore;
    private readonly ListCollectionView _profileView;
    private readonly List<StartupNotice> _startupNotices = [];
    private AppSettings _settings = new();
    private int _nextPrivateSessionNumber;

    private readonly ProfileCollection _profiles = [];
    public ObservableCollection<ConnectionProfile> Profiles => _profiles;
    public ObservableCollection<WorkspaceTab> Tabs { get; } = [];
    public ICollectionView ProfileView => _profileView;

    /// <summary>Session indicator per profile id, consumed by the connection list.</summary>
    public IReadOnlyDictionary<Guid, string> SessionIndicators { get; private set; } =
        new Dictionary<Guid, string>();

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainWindow() : this(new ProfileStore(), new AppSettingsStore())
    {
    }

    /// <summary>Uses the given stores (for example isolated test data instead of the user's profile folder).</summary>
    public MainWindow(ProfileStore store, AppSettingsStore settingsStore)
    {
        _store = store;
        _settingsStore = settingsStore;
        _templateStore = new TemplateStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(store.FilePath))!, "templates.json"));
        _savedViewStore = new SavedViewStore(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(store.FilePath))!, "savedviews.json"));
        InitializeComponent();
        StorageNote.ToolTip = $"Connections are stored locally in {DataLocation.DisplayFolder}. RDPlex never stores passwords: " +
            "Windows signs you in, and Windows may remember the sign-in in Credential Manager.";
        ThemeManager.TrackWindow(this);
        LoadSettings();
        InitializeDiagnosticLog();
        RestoreWindowPlacement();
        WindowPlacer.Track(this);
        WindowFocus.Track(this, () => (WorkspaceTabs.SelectedItem as TabItem)?.Content as SessionView, () => WorkspaceTabs.SelectedItem as TabItem);
        ApplySidebar();
        InitializeStrip();
        ThemeManager.Apply(_settings.Appearance);
        SystemParameters.StaticPropertyChanged += SystemParameters_StaticPropertyChanged;
        InitializePreferences();
        DataContext = this;
        _profileView = (ListCollectionView)CollectionViewSource.GetDefaultView(Profiles);
        _profileView.Filter = FilterProfile;
        InitializeHome();
        LoadProfiles();
        LoadSavedViews();
        UpdateRecentRanks();
        UpdateWorkspace();
        UpdateSelectionCommands();
        RegisterCommands();
        InitializeCommandBar();
        InitializeFirstRunWelcome();
        _profiles.CollectionChanged += (_, _) => UpdateFirstRunWelcome();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        PreviewGotKeyboardFocus += TrackSessionAreaFocus;
        WorkspaceTabs.GotKeyboardFocus += WorkspaceTabs_GotKeyboardFocus;
        Loaded += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            ShowStartupNotices();
            ReopenLastSessions();
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        // WPF does not raise live-region events by itself; announce status changes explicitly.
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            .AddValueChanged(StatusText, AnnounceStatus);
    }

    private void AnnounceStatus(object? sender, EventArgs e)
    {
        ClearStatusActionIfReplaced();
        // The foreground palette has its own announcements. Tab status may contain connection details.
        if (_palette is null)
        {
            System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(StatusText)?
                .RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }
    }

    private sealed record StartupNotice(string Title, string Message, ChoiceDialogKind Kind, string? Details);

    // Problems found while loading are shown once the window is visible, so dialogs have an owner.
    private void ShowStartupNotices()
    {
        var notices = _startupNotices.ToList();
        _startupNotices.Clear();
        foreach (var notice in notices)
        {
            ChoiceDialog.ShowMessage(DialogOwner, notice.Title, notice.Message, notice.Kind, notice.Details);
        }
    }

    private void ShowError(string title, string message, Exception exception, string? context = null)
    {
        AppLog.Error($"{title}. {context}", exception);
        ChoiceDialog.ShowMessage(DialogOwner, title, message, ChoiceDialogKind.Error,
            context is null ? exception.Message : $"{exception.Message}{Environment.NewLine}{context}");
    }

    private void LoadSettings()
    {
        try
        {
            _settings = _settingsStore.Load();
            if (_settingsStore.UnrecognisedField is { } field)
            {
                _startupNotices.Add(new StartupNotice(
                    "Preferences include newer details",
                    "Some preferences were saved by a newer version of RDPlex, and this version doesn't recognise them. When RDPlex next saves your preferences, it keeps the current file unchanged under a new name in the same folder.",
                    ChoiceDialogKind.Information,
                    $"File: {_settingsStore.FilePath}{Environment.NewLine}First unrecognised preference: {ProfileStore.DescribeField(field)}" +
                    $"{Environment.NewLine}After the next successful save, find the original at {_settingsStore.PendingNewerDataPath}"));
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Warning("Settings could not be loaded; defaults are used.", exception);
            var details = exception switch
            {
                JsonException when _settingsStore.PreservedInvalidPath is { } copy =>
                    $"RDPlex verified a copy of the damaged preferences at {copy}.",
                JsonException => "RDPlex couldn't preserve the damaged preferences. It will leave the original in place.",
                NotSupportedException => "The preferences use an unsupported format. RDPlex will leave the original in place.",
                _ => "RDPlex couldn't read the preferences file. Check file access and reopen RDPlex."
            };
            _startupNotices.Add(new StartupNotice(
                "Preferences couldn't be loaded",
                "RDPlex is using default preferences. Your connections are not affected.",
                ChoiceDialogKind.Warning,
                details));
        }
    }

    private void LoadProfiles()
    {
        try
        {
            var savedProfiles = _store.Load();
            var validProfiles = savedProfiles.Where(IsUsableProfile).ToList();
            var duplicateIds = validProfiles.GroupBy(profile => profile.Id)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            validProfiles.RemoveAll(profile => duplicateIds.Contains(profile.Id));
            foreach (var profile in validProfiles.Where(profile => string.IsNullOrWhiteSpace(profile.Group)))
            {
                profile.Group = "Ungrouped";
            }

            _profiles.ReplaceAll(validProfiles.OrderBy(p => p.Group).ThenBy(p => p.Name).ToArray());
            _profilesLoaded = true;

            var invalidCount = savedProfiles.Count - validProfiles.Count;
            _workspaceProfilesSkipped = invalidCount != 0;
            if (invalidCount > 0)
            {
                _startupNotices.Add(new StartupNotice(
                    "Some connections were skipped",
                    $"{invalidCount} saved connection{(invalidCount == 1 ? " is" : "s are")} invalid and {(invalidCount == 1 ? "was" : "were")} not loaded.",
                    ChoiceDialogKind.Warning,
                    $"File: {_store.FilePath}{Environment.NewLine}Saving changes in RDPlex removes skipped entries from this file. To repair them, edit the file before making changes."));
            }
            if (_store.RecoveredFromBackup)
            {
                StatusText.Text = "Connections were recovered from the backup file.";
                _startupNotices.Add(new StartupNotice(
                    "Connections recovered from backup",
                    "The connections file was damaged, so RDPlex loaded your connections from its backup copy.",
                    ChoiceDialogKind.Information,
                    $"Damaged file: {_store.PreservedCorruptPath}{Environment.NewLine}It is kept as a separate copy when connections are next saved."));
            }
            if (_store.UnrecognisedField is { } field)
            {
                _startupNotices.Add(new StartupNotice(
                    "Connections include newer details",
                    "Some connection details were saved by a newer version of RDPlex, and this version doesn't recognise them. When you next change your connections, RDPlex keeps the current file unchanged under a new name in the same folder.",
                    ChoiceDialogKind.Information,
                    $"File: {_store.FilePath}{Environment.NewLine}First unrecognised detail: {ProfileStore.DescribeField(field)}"));
            }
        }
        catch (NotSupportedException exception)
        {
            AppLog.Error("The connections file uses a newer format.", exception);
            _startupNotices.Add(new StartupNotice(
                "Connections need a newer version of RDPlex",
                "The connections file was saved in a newer format. RDPlex started with an empty connection list and won't change the file.",
                ChoiceDialogKind.Error,
                $"File: {_store.FilePath}{Environment.NewLine}{exception.Message}"));
        }
        catch (JsonException exception)
        {
            AppLog.Error("The connections file could not be parsed.", exception);
            _startupNotices.Add(new StartupNotice(
                "Connections couldn't be loaded",
                "The connections file is damaged and no usable backup was found. RDPlex started with an empty connection list.",
                ChoiceDialogKind.Error,
                $"File: {_store.FilePath}{Environment.NewLine}{exception.Message}"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Error("The connections file could not be read.", exception);
            _startupNotices.Add(new StartupNotice(
                "Connections couldn't be loaded",
                exception is UnauthorizedAccessException
                    ? "Access to the connections file was denied. RDPlex started with an empty connection list."
                    : "The connections file couldn't be read. RDPlex started with an empty connection list.",
                ChoiceDialogKind.Error,
                $"File: {_store.FilePath}{Environment.NewLine}{exception.Message}"));
        }

        UpdateConnectionCount();
    }

    private static bool IsUsableProfile(ConnectionProfile? profile) =>
        profile is not null && ProfileValidation.Validate(profile, []) is null;

    private bool FilterProfile(object item) =>
        item is ConnectionProfile profile && (!_onHome || _groupFilter is null || GroupPath.IsWithin(profile.Group, _groupFilter)) &&
        MatchesListSearch(_searchQuery, profile);

    private bool MatchesListSearch(SearchQuery query, ConnectionProfile profile)
    {
        var favourite = (_listMode == ConnectionListMode.Favorites || query.UsesFavourites) && _favoriteIds.Contains(profile.Id);
        var recent = (_listMode == ConnectionListMode.Recent || query.UsesRecents) && _recentRanks.ContainsKey(profile.Id);
        if ((_listMode == ConnectionListMode.Favorites && !favourite) || (_listMode == ConnectionListMode.Recent && !recent))
        {
            return false;
        }

        return ConnectionSearch.Matches(query, profile, favourite, recent);
    }

    private SearchQuery _searchQuery = SearchQuery.Empty;

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ProfileDialog(existingProfiles: Profiles.ToList(), templates: TemplatesForNewProfile()) { Owner = DialogOwner };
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

        _profileView.Refresh();
        ConnectionsList.SelectedItem = dialog.Profile;
        UpdateConnectionCount();
        OfferUndo($"added “{dialog.Profile.Name}”", before, dialog.ConnectAfterSave ? null : $"Saved {dialog.Profile.Name}");
        if (dialog.ConnectAfterSave)
        {
            OpenTab(dialog.Profile);
        }
    }

    /// <summary>The editor's Open it: selects the saved profile the form duplicated and opens that profile in the editor.</summary>
    private void OpenRequestedProfile(ProfileDialog dialog)
    {
        if (dialog.OpenRequested is not { } existing || !Profiles.Contains(existing))
        {
            return;
        }
        ConnectionsList.SelectedItem = existing;
        ConnectionsList.ScrollIntoView(existing);
        EditProfile(existing, null);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } current)
        {
            EditProfile(current, null);
        }
    }

    /// <summary>
    /// Edits a saved profile through the normal editor and save. From a failed tab's Edit… (<paramref name="failedTab"/>),
    /// Save &amp; connect tries again in that tab; Cancel or a failed save never connects.
    /// </summary>
    private void EditProfile(ConnectionProfile current, WorkspaceTab? failedTab)
    {
        var matchingTabs = Tabs.Where(tab => tab.Identity.ProfileId == current.Id).ToList();
        var activeTabs = matchingTabs.Where(tab => tab.Session is { HasActiveSession: true }).ToList();
        // From either entry point: no check or wait for these tabs may answer or connect while the editor is open.
        foreach (var tab in matchingTabs)
        {
            StopRecovery(tab);
        }
        var dialog = new ProfileDialog(current, Profiles.ToList()) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true)
        {
            OpenRequestedProfile(dialog);
            return;
        }

        var changedConnection = current.Name != dialog.Profile.Name || current.Host != dialog.Profile.Host ||
            current.Port != dialog.Profile.Port || current.Username != dialog.Profile.Username ||
            current.Group != dialog.Profile.Group || current.Notes != dialog.Profile.Notes ||
            (current.LocalResources ?? RdpLocalResources.Defaults) != (dialog.Profile.LocalResources ?? RdpLocalResources.Defaults);
        var tagsOnly = !changedConnection &&
            !(current.Tags ?? []).SequenceEqual(dialog.Profile.Tags ?? [], StringComparer.Ordinal);
        var reconnect = dialog.ConnectAfterSave;
        if (activeTabs.Count > 0 && !dialog.ConnectAfterSave && !tagsOnly)
        {
            var choice = new ChoiceDialog(
                $"Save changes to “{current.Name}”?",
                $"It has an open session to {activeTabs[0].Identity.Address}. Save keeps that session as it is; Save and reconnect uses the new settings now.",
                [
                    new("Save", "Save, and keep the open session unchanged", true),
                    new("Save and reconnect", "Save and reconnect with the new settings"),
                    new("Cancel", "Cancel connection changes")
                ],
                ChoiceDialogKind.Information) { Owner = DialogOwner };
            if (choice.ShowDialog() != true || choice.SelectedChoice == 2)
            {
                return;
            }
            reconnect = choice.SelectedChoice == 1;
        }

        var before = CaptureBeforeChange();
        var oldValues = CopyProfile(current);
        ApplyProfileValues(dialog.Profile, current);
        if (!SaveProfiles())
        {
            CopyProfile(oldValues, current);
            return;
        }

        _profileView.Refresh();
        // A13: a failed tab's panel offers Wake and reconnect from the saved MAC address, so it follows the edit.
        foreach (var tab in matchingTabs)
        {
            ShowRecovery(tab);
        }
        if (reconnect)
        {
            var reconnectTargets = (activeTabs.Count > 0 ? activeTabs : matchingTabs).ToList();
            if (failedTab is not null && Tabs.Contains(failedTab) && !reconnectTargets.Contains(failedTab))
            {
                reconnectTargets.Add(failedTab);
            }
            if (reconnectTargets.Count == 0)
            {
                OpenTab(current);
            }
            foreach (var tab in reconnectTargets)
            {
                ReconnectTab(tab);
            }
        }
        else if (activeTabs.Count > 0 && !tagsOnly)
        {
            foreach (var tab in activeTabs)
            {
                tab.ProfileChanged = true;
            }
        }
        UpdateConnectionCount();
        UpdateRecentRanks();
        OfferUndo($"updated “{current.Name}”", before, activeTabs.Count > 0 && !reconnect && !tagsOnly
            ? $"Saved {current.Name}. Connection changed; reconnect to apply."
            : $"Updated {current.Name}");
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        // A3: several selected connections go through the review and a recovery point.
        if (ConnectionsList.SelectedItems.Count > 1)
        {
            BulkRemoveSelected();
            return;
        }
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        var matchingTabs = Tabs.Where(tab => tab.Identity.ProfileId == profile.Id).ToList();
        var activeTabs = matchingTabs.Where(tab => tab.Session.HasActiveSession).ToList();
        var removeAndDisconnect = false;
        if (activeTabs.Count > 0)
        {
            var choice = new ChoiceDialog(
                $"Remove “{profile.Name}”?",
                activeTabs.Count == 1
                    ? "It has an open session. Remove keeps that session open; Remove and disconnect ends it."
                    : $"It has {activeTabs.Count} open sessions. Remove keeps them open; Remove and disconnect ends them.",
                [
                    new("Remove", "Remove the saved connection, and keep its sessions open", true),
                    new("Remove and disconnect", "Remove and disconnect its sessions"),
                    new("Cancel", "Cancel connection removal")
                ]) { Owner = DialogOwner };
            if (choice.ShowDialog() != true || choice.SelectedChoice == 2)
            {
                return;
            }
            removeAndDisconnect = choice.SelectedChoice == 1;
        }
        else
        {
            var confirm = new ChoiceDialog(
                "Remove connection",
                $"Remove the saved connection “{profile.Name}”? No active session uses this connection.",
                [
                    new("Remove", "Remove the saved connection", true),
                    new("Cancel", "Keep the saved connection")
                ]) { Owner = DialogOwner };
            if (confirm.ShowDialog() != true || confirm.SelectedChoice != 0)
            {
                return;
            }
        }

        var before = CaptureBeforeChange();
        var index = Profiles.IndexOf(profile);
        Profiles.Remove(profile);
        if (!SaveProfiles())
        {
            Profiles.Insert(Math.Clamp(index, 0, Profiles.Count), profile);
            return;
        }

        if (removeAndDisconnect)
        {
            foreach (var tab in matchingTabs)
            {
                CloseTab(tab, confirm: false);
            }
        }

        _profileView.Refresh();
        var preferencesSaved = RemoveProfileReferences(profile.Id);
        UpdateConnectionCount();
        UpdateWorkspace();
        // A failed preferences save keeps its message; Ctrl+Z still undoes the removal.
        OfferUndo($"removed “{profile.Name}”", before, preferencesSaved ? $"Removed {profile.Name}" : null);
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is { } profile)
        {
            OpenTab(profile);
        }
    }

    private void ConnectionsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left &&
            e.OriginalSource is DependencyObject source &&
            !IsWithinButton(source) &&
            ItemsControl.ContainerFromElement(ConnectionsList, source) is ListBoxItem &&
            SelectedProfile is { } profile)
        {
            OpenTab(profile);
        }
    }

    private static bool IsWithinButton(DependencyObject? element)
    {
        // A row's name and address are Runs (A19): a content element has a logical parent, not a visual one.
        for (; element is not null and not ListBoxItem;
             element = element is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                 ? System.Windows.Media.VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is System.Windows.Controls.Primitives.ButtonBase)
            {
                return true;
            }
        }
        return false;
    }

    private void ConnectionsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // I2: the Enter that came here from the search box, still held down, neither connects nor opens and closes a group.
        if (e is { Key: Key.Enter, IsRepeat: true }) e.Handled = true;
    }

    private void ConnectionsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
            e.OriginalSource is ListBoxItem)
        {
            if (SelectedProfile is { } profile)
            {
                OpenTab(profile);
            }
            else if (ProfileSelection.SingleOnlyReason(ConnectionsList.SelectedItems.Count) is { } reason)
            {
                // A3: Connect needs one connection; several selected explain why Enter didn't connect (A4: and what does).
                StatusText.Text = $"{reason} Press {_commands.Get("connection.connectselected").DisplayShortcut} to connect to all of them.";
            }
            e.Handled = true;
        }
    }

    private void OpenTab(ConnectionProfile profile)
    {
        var existing = Tabs.FirstOrDefault(tab => tab.Identity.ProfileId == profile.Id);
        if (existing is not null)
        {
            WorkspaceTabs.SelectedItem = existing.Container;
            return;
        }

        // A15: every saved-profile entry point (Connect, Enter, double-click, Go to…, recent, favourites, after saving)
        // starts its connection here, so this one gate asks before any connection to a Production profile.
        if (!ConfirmProductionConnection(profile))
        {
            StatusText.Text = $"Didn't connect to {profile.Name}";
            return;
        }
        OpenTab(SessionIdentity.Capture(profile), profile.Display);
    }

    /// <summary>A15 test seam: replaces the confirmation dialog; returns true to connect.</summary>
    internal Func<ConnectionProfile, bool>? ProductionPrompt { get; set; }

    /// <summary>A15: true to go ahead. Asks only for a Production profile while the Settings option is on.</summary>
    private bool ConfirmProductionConnection(ConnectionProfile profile)
    {
        if (!ProductionConfirmation.IsRequired(profile.Environment, _settings.ConfirmProductionConnections))
        {
            return true;
        }
        if (ProductionPrompt is { } prompt)
        {
            return prompt(profile);
        }
        var dialog = ProductionConfirmation.Create(profile.Name, profile.Address);
        dialog.Owner = DialogOwner;
        return dialog.ShowDialog() == true && dialog.SelectedChoice == ProductionConfirmation.ConnectChoice;
    }

    private void OpenQuickConnect(QuickConnectEndpoint endpoint)
    {
        var existing = Tabs.FirstOrDefault(tab => !tab.PendingClose && tab.Identity.MatchesQuickConnect(endpoint));
        if (existing is not null)
        {
            WorkspaceTabs.SelectedItem = existing.Container;
            existing.Container.Focus();
            return;
        }
        OpenTab(SessionIdentity.ForQuickConnect(endpoint));
    }

    /// <param name="display">A saved profile's display preferences (B2), the new tab's starting choices; none for Quick Connect.</param>
    private void OpenTab(SessionIdentity identity, ProfileDisplay? display = null)
    {
        if (IsDemo)
        {
            ShowDemoSession(identity);
            return;
        }
        // Before the control exists, so even its first diagnostic entry is redacted (a Quick Connect target is new here).
        ProtectDiagnosticIdentities(sessions: [identity]);
        var session = new EmbeddedRdpControl(identity);
        // Before the control's window exists, so the first connection already uses them.
        var startResolution = RemoteDisplayOptions.ResolutionFor(display);
        var startScale = RemoteDisplayOptions.ScaleFor(display);
        session.SetResolution(startResolution);
        session.SetScale(startScale);
        session.SetWindowsKeys(display?.WindowsKeys ?? WindowsKeyTarget.FullScreen);
        session.SetMonitors(display?.Monitors ?? FullScreenMonitors.Current);
        session.SetArrowKeysLeaveSession(() => _settings.ArrowKeysLeaveSession);
        var windowsFormsHost = new SessionHost
        {
            Child = session,
            Focusable = true
        };
        var view = new SessionView();
        view.AttachSession(session, windowsFormsHost);
        view.SetEnvironment(identity.Environment);
        var tab = new WorkspaceTab(identity, session)
        {
            View = view,
            Host = windowsFormsHost,
            PrivateSessionNumber = identity.IsTransient ? ++_nextPrivateSessionNumber : 0,
            StartFullScreenPending = display?.StartFullScreen == true
        };
        session.SessionChanged += snapshot => Dispatcher.BeginInvoke(new Action(() => ApplySnapshot(tab, snapshot)));

        tab.Container = new TabItem
        {
            Header = CreateTabHeader(tab, identity),
            Content = view,
            Tag = tab,
            ToolTip = WorkspaceTab.Describe(identity)
        };
        // B18: built as it opens, so it says how long the session has been connected, and reset as it closes. The
        // description screen readers get is set on its own (WPF would otherwise use the last tooltip shown).
        // Events from its page pass through the tab too, because the page is its logical child; there it isn't the tab that's pointed at.
        tab.Container.ToolTipOpening += (_, args) =>
        {
            if (tab.Container.Content is UIElement { IsMouseOver: true }) args.Handled = true;
            else tab.Container.ToolTip = SessionToolTip(tab);
        };
        tab.Container.ToolTipClosing += (_, _) => tab.Container.ToolTip = WorkspaceTab.Describe(tab.Identity);
        AutomationProperties.SetHelpText(tab.Container, WorkspaceTab.Describe(identity));
        tab.Container.MouseUp += (_, args) =>
        {
            if (args.ChangedButton == MouseButton.Middle && args.OriginalSource is System.Windows.Media.Visual source && tab.Container.IsAncestorOf(source))
            {
                CloseTab(tab, confirm: true);
                args.Handled = true;
            }
        };
        // Only a click on the tab itself: events from its session view pass through the tab too (B12), but the view is only
        // its logical child, never part of the tab's visuals.
        tab.Container.MouseLeftButtonUp += (_, args) =>
        {
            if (args.OriginalSource is System.Windows.Media.Visual source && tab.Container.IsAncestorOf(source))
            {
                FocusSessionAfterTabClick(tab);
            }
        };
        AutomationProperties.SetName(tab.Container, WorkspaceTab.AutomationName(identity, tab.Status));
        tab.Container.ContextMenu = CreateSessionContextMenu(tab);
        AllowTabDrag(tab);

        view.StatusTextBlock.SetBinding(TextBlock.TextProperty, new Binding(nameof(WorkspaceTab.Status)) { Source = tab });

        view.SetIdentity(SessionLabel(tab), identity);
        view.MoreButton.Click += (_, _) => ShowSessionMenu(tab, view.MoreButton);
        view.ProfileChangedChip.Click += (_, _) => ReconnectTab(tab);

        view.AppControlsButton.Tag = tab;
        view.AppControlsButton.Click += FocusApplication_Click;
        tab.AppControlsButton = view.AppControlsButton;

        // B16: shown only while the session is in a window of its own.
        view.MoveBackButton.Click += (_, _) => MoveBackToTabs(tab);

        WireFullScreenButton(tab, view.FullScreenButton);
        session.FullScreenChanged += _ => Dispatcher.BeginInvoke(new Action(() => OnFullScreenChanged(tab)));
        WireFocusRelease(tab);

        view.PanelPrimaryButton.Tag = tab;
        view.PanelPrimaryButton.Click += ReconnectTab_Click;
        view.PanelCancelButton.Tag = tab;
        view.PanelCancelButton.Click += DisconnectTab_Click;
        view.PanelCloseButton.Tag = tab;
        view.PanelCloseButton.Click += CloseTab_Click;
        view.StatusMessage += message => StatusText.Text = message;
        WireRecovery(tab);

        var resolutionPicker = view.ResolutionPicker;
        resolutionPicker.ItemsSource = RemoteDisplayOptions.Resolutions;
        resolutionPicker.DisplayMemberPath = nameof(RemoteResolution.Label);
        resolutionPicker.SelectedItem = startResolution;
        resolutionPicker.Tag = tab;
        resolutionPicker.SelectionChanged += ResolutionPicker_SelectionChanged;
        tab.ResolutionPicker = resolutionPicker;

        var scalePicker = view.ScalePicker;
        scalePicker.ItemsSource = RemoteDisplayOptions.Scales;
        scalePicker.DisplayMemberPath = nameof(RemoteScale.Label);
        scalePicker.SelectedItem = startScale;
        scalePicker.Tag = tab;
        scalePicker.SelectionChanged += ScalePicker_SelectionChanged;
        tab.ScalePicker = scalePicker;

        session.DisplayError += (message, notify) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (notify)
            {
                StatusText.Text = $"{SessionLabel(tab)}: {message}";
            }
            resolutionPicker.SelectedItem = session.RequestedResolution;
            scalePicker.SelectedItem = session.RequestedScale;
        }));

        tab.ProfileChangedLabel = view.ProfileChangedChip;

        Tabs.Add(tab);
        WorkspaceTabs.Items.Add(tab.Container);
        WorkspaceTabs.SelectedItem = tab.Container;
        UpdateWorkspace();
        ApplySnapshot(tab, session.Snapshot);
    }

    /// <summary>
    /// What a screen reader calls the tab's own controls, with the tab's private-safe label: as it opens, and again when it
    /// reconnects after its connection was renamed.
    /// </summary>
    private static void NameSessionControls(WorkspaceTab tab)
    {
        var label = SessionLabel(tab);
        if (tab.HeaderCloseButton is { } close) AutomationProperties.SetName(close, $"Close {label} session tab");
        if (tab.FullScreenButton is { } fullScreen) AutomationProperties.SetName(fullScreen, $"Show {label} session full screen");
        tab.NamePlaceholder?.Invoke(label);
        if (tab.View is not { } view) return;
        AutomationProperties.SetHelpText(view.StatusTextBlock, $"{label} session status");
        AutomationProperties.SetName(view.MoreButton, $"More commands for {label}");
        AutomationProperties.SetName(view.AppControlsButton, $"Release keyboard from {label} remote desktop");
        AutomationProperties.SetName(view.MoveBackButton, $"Move back to tabs: {label}");
        AutomationProperties.SetName(view.PanelCancelButton, $"Cancel connecting to {label}");
        AutomationProperties.SetName(view.PanelCloseButton, $"Close tab: {label}");
        AutomationProperties.SetName(view.ResolutionPicker, $"Resolution for {label} remote session");
        AutomationProperties.SetName(view.ScalePicker, $"DPI scale for {label} remote session");
        AutomationProperties.SetName(view.CancelCheckButton, $"Cancel check of the connection to {label}");
        AutomationProperties.SetName(view.CheckConnectionButton, $"Check connection to {label}");
        AutomationProperties.SetName(view.WaitSwitch, $"Reconnect {label} when it's available");
        AutomationProperties.SetName(view.WakeButton, $"Wake and reconnect {label} when it's available");
        AutomationProperties.SetName(view.EditProfileButton, $"Edit connection {label}");
    }

    /// <summary>Applies a session snapshot to the tab. Snapshots arrive in order; older ones are ignored.</summary>
    private void ApplySnapshot(WorkspaceTab tab, RdpSessionSnapshot snapshot)
    {
        if (!Tabs.Contains(tab) || (tab.Snapshot is { } current && snapshot.Sequence < current.Sequence))
        {
            return;
        }

        var previousState = tab.Snapshot?.State;
        var previousServerAuthentication = tab.Snapshot?.ServerAuthentication;
        tab.Snapshot = snapshot;
        TrackConnectionStart(tab, snapshot.State);
        if (snapshot.Identity != tab.Identity)
        {
            tab.UpdateIdentity(snapshot.Identity);
            tab.View?.SetIdentity(SessionLabel(tab), snapshot.Identity);
            NameSessionControls(tab);
            tab.Container.ContextMenu = CreateSessionContextMenu(tab);
        }
        tab.Status = snapshot.Message;
        tab.View?.Apply(snapshot);
        tab.SeparateWindow?.SetLabel(SessionLabel(tab));
        UpdateRecovery(tab, snapshot.State);
        UpdateSessionControls(tab);
        UpdateSessionIndicators();
        if (tab.PendingClose && !snapshot.NativeDialogOpen && !tab.Session.IsNativeDialogOpen && !tab.Session.HasActiveSession)
        {
            // Deferred close: the sign-in dialog has closed and the session has ended, so releasing the control is safe.
            Dispatcher.BeginInvoke(() =>
            {
                if (Tabs.Contains(tab))
                {
                    tab.PendingClose = false;
                    CloseTab(tab, confirm: false);
                }
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        if (_closeAfterNativeDialogs && snapshot.NativeDialogOpen)
        {
            // Exit is waiting for sign-in windows; a session that opens a new one is ended as the user already chose.
            tab.Session.DisconnectSession();
        }
        if (_closeAfterNativeDialogs && !Tabs.Any(item => item.Session.IsNativeDialogOpen))
        {
            _closeAfterNativeDialogs = false;
            _allowClose = true;
            Dispatcher.BeginInvoke(Close, System.Windows.Threading.DispatcherPriority.Background);
        }
        var attempted = RecordLastAttempt(snapshot, previousState);
        if (snapshot.Identity.ProfileId is Guid profileId && snapshot.State == RdpSessionState.Connected &&
            previousState is not (RdpSessionState.Connected or RdpSessionState.AutoReconnecting))
        {
            // A session restored by auto-reconnect isn't a new connection. This also saves the last attempt.
            RecordRecentConnection(profileId);
        }
        else if (attempted)
        {
            SavePreferences();
        }
        if (snapshot.State != RdpSessionState.Connected)
        {
            // The connection a queued "start in full screen" belonged to ended or is reconnecting; a later one doesn't inherit it.
            tab.StartFullScreenQueued = null;
        }
        if (tab.StartFullScreenPending && snapshot.State == RdpSessionState.Connected &&
            previousState is not (RdpSessionState.Connected or RdpSessionState.AutoReconnecting))
        {
            // B2: once, on the tab's first connection, and only if the tab is selected now; later connections stay as the user left them.
            tab.StartFullScreenPending = false;
            if (IsShown(tab))
            {
                var queued = snapshot.Sequence;
                tab.StartFullScreenQueued = queued;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => StartInFullScreen(tab, queued)));
            }
            else
            {
                StatusText.Text = BackgroundStartMessage(tab);
            }
        }
        if (WorkspaceTabs.SelectedItem == tab.Container)
        {
            ShowSessionStatus(tab);
        }
        else if (previousState != snapshot.State &&
                 (snapshot.State is RdpSessionState.Failed or RdpSessionState.AutoReconnecting ||
                  (snapshot.State == RdpSessionState.Disconnected && snapshot.EndReason == RdpEndReason.RemoteEnded)))
        {
            // Without this, a failure or interruption in a background tab is only visible as a small dot in its header.
            ShowBackgroundSessionStatus(tab, PublicStatus(tab, snapshot));
        }
        if (snapshot.ServerAuthentication is { IsWeakened: true } weakened && weakened != previousServerAuthentication)
        {
            StatusText.Text = weakened.Effective == ServerAuthenticationMode.Off
                ? "The computer's identity isn't checked. Open Security for details."
                : "RDPlex couldn't confirm that the computer's identity is checked. Open Security for details.";
        }
    }

    /// <summary>State, name, environment and close. The name gives way when the strip is short of room (<see cref="SessionTabsPanel"/>).</summary>
    private TabHeaderPanel CreateTabHeader(WorkspaceTab tab, SessionIdentity identity)
    {
        var header = new TabHeaderPanel { VerticalAlignment = VerticalAlignment.Center };
        tab.HeaderMark = new SessionMark { Margin = new Thickness(0, 0, 8, 0) };
        header.Children.Add(tab.HeaderMark);

        tab.HeaderLabel = new TabName
        {
            FullName = identity.Name,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
        header.Children.Add(tab.HeaderLabel);

        // A15: the environment as text after the name (collapsed when none).
        tab.HeaderBadge = new EnvironmentBadge { Environment = identity.Environment, ShowsDot = false, Margin = new Thickness(8, 0, 0, 0) };
        header.Children.Add(tab.HeaderBadge);

        var closeButton = new Button
        {
            Style = (Style)FindResource("TabCloseButton"),
            Margin = new Thickness(8, 0, 0, 0),
            Tag = tab,
            ToolTip = "Close tab (Ctrl+W)"
        };
        closeButton.Click += CloseTab_Click;
        tab.HeaderCloseButton = closeButton;
        header.Children.Add(closeButton);
        return header;
    }

    private void ResolutionPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { Tag: WorkspaceTab tab, SelectedItem: RemoteResolution resolution })
        {
            if (!tab.Session.SetResolution(resolution))
            {
                ((ComboBox)sender).SelectedItem = tab.Session.RequestedResolution;
            }
        }
    }

    private void ScalePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { Tag: WorkspaceTab tab, SelectedItem: RemoteScale scale })
        {
            if (!tab.Session.SetScale(scale))
            {
                ((ComboBox)sender).SelectedItem = tab.Session.RequestedScale;
            }
        }
    }

    private void CloseTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkspaceTab tab })
        {
            CloseTab(tab, confirm: true);
        }
    }

    private void CloseTab(WorkspaceTab tab, bool confirm)
    {
        if (tab.PendingClose)
        {
            StatusText.Text = $"{SessionLabel(tab)} closes when the Windows Security window closes";
            return;
        }
        if (confirm && tab.Session is { HasActiveSession: true })
        {
            var choice = new ChoiceDialog(
                "Close remote session",
                tab.Identity.IsTransient ? $"Closing “{SessionLabel(tab)}” disconnects its remote session."
                    : $"Closing “{tab.Identity.Name}” disconnects {tab.Identity.Address}.",
                [
                    new("Disconnect & close", "Disconnect and close this remote session tab"),
                    new("Cancel", "Keep this remote session tab open", true)
                ]) { Owner = DialogOwner };
            if (choice.ShowDialog() != true || choice.SelectedChoice != 0)
            {
                return;
            }
        }

        StopRecovery(tab);
        if (tab.Session is { IsNativeDialogOpen: true })
        {
            // Releasing the control while its Windows Security dialog is open blocks inside the control.
            // Cancel instead; ApplySnapshot finishes closing once the dialog has closed and the session has ended.
            tab.PendingClose = true;
            tab.Session.DisconnectSession();
            UpdateSessionControls(tab);
            UpdateSessionIndicators();
            StatusText.Text = $"{SessionLabel(tab)} closes when the Windows Security window closes";
            return;
        }

        tab.Session?.Dispose();
        tab.Host?.Dispose();
        if (ReferenceEquals(WorkspaceTabs.SelectedItem, tab.Container))
        {
            // The session beside it, or Home when it was the last one.
            var index = Tabs.IndexOf(tab);
            WorkspaceTabs.SelectedItem = index + 1 < Tabs.Count ? Tabs[index + 1].Container : index > 0 ? Tabs[index - 1].Container : HomeTab;
        }
        Tabs.Remove(tab);
        WorkspaceTabs.Items.Remove(tab.Container);
        CloseSeparateWindow(tab);
        RememberClosedTab(tab.Identity);
        UpdateWorkspace();
        StatusText.Text = $"Closed {SessionLabel(tab)} session";
    }

    private const int ClosedTabsKept = 10;

    /// <summary>B17: saved connections whose tabs were closed, newest first. Kept in memory only, never saved.</summary>
    private readonly List<Guid> _closedProfileIds = [];

    private void RememberClosedTab(SessionIdentity identity)
    {
        // Quick Connect sessions are private and have no saved connection to reopen.
        if (identity.ProfileId is not { } id)
        {
            return;
        }
        _closedProfileIds.Remove(id);
        _closedProfileIds.Insert(0, id);
        if (_closedProfileIds.Count > ClosedTabsKept)
        {
            _closedProfileIds.RemoveRange(ClosedTabsKept, _closedProfileIds.Count - ClosedTabsKept);
        }
    }

    /// <summary>B17: the most recently closed saved connection that still exists and has no open tab.</summary>
    private ConnectionProfile? NextClosedProfile() =>
        _closedProfileIds
            .Select(id => Profiles.FirstOrDefault(profile => profile.Id == id))
            .FirstOrDefault(profile => profile is not null && Tabs.All(tab => tab.Identity.ProfileId != profile.Id));

    /// <summary>
    /// B17: reopens it through the usual entry point (Production confirmation included). It leaves the list only once its
    /// tab is open, so No, or an error, keeps it. The new tab's own status names the connection.
    /// </summary>
    private void ReopenClosedTab()
    {
        if (NextClosedProfile() is not { } profile)
        {
            return;
        }
        OpenTab(profile);
        if (Tabs.Any(tab => tab.Identity.ProfileId == profile.Id))
        {
            _closedProfileIds.Remove(profile.Id);
        }
    }

    private void ReconnectTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkspaceTab tab })
        {
            ReconnectTab(tab);
        }
    }

    private void ReconnectTab(WorkspaceTab tab)
    {
        // A check or wait for this tab ends here, so it can never start a second connection.
        StopRecovery(tab);
        var saved = SavedProfile(tab);
        // A15: a tab opened before its profile was labelled Production asks once on a manual reconnect; a tab
        // already confirmed (or opened while the option was off) reconnects without asking again.
        if (saved is not null && !ProfileEnvironment.IsProduction(tab.Identity.Environment) && !ConfirmProductionConnection(saved))
        {
            StatusText.Text = $"Didn't reconnect to {saved.Name}";
            return;
        }
        if (saved is not null)
        {
            tab.ProfileChanged = false;
            tab.ReconnectTarget?.ReconnectWithIdentity(SessionIdentity.Capture(saved));
        }
        else
        {
            tab.ReconnectTarget?.ReconnectWithIdentity(null);
        }
    }

    private void DisconnectTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkspaceTab tab })
        {
            tab.Session.DisconnectSession();
        }
    }

    private void FullScreenTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WorkspaceTab tab })
        {
            EnterFullScreen(tab);
        }
    }

    /// <summary>Connects a session toolbar's Full screen button to its tab, named by the tab's private-safe label.</summary>
    private void WireFullScreenButton(WorkspaceTab tab, Button button)
    {
        button.Tag = tab;
        button.Click += FullScreenTab_Click;
        tab.FullScreenButton = button;
        NameSessionControls(tab);
    }

    /// <summary>
    /// Shows a connected session in the Remote Desktop control's own full screen. Its tab is selected first, so the control
    /// is laid out in the visible tab; when full screen isn't available the status bar says why.
    /// </summary>
    private void EnterFullScreen(WorkspaceTab tab)
    {
        if (!Tabs.Contains(tab))
        {
            return;
        }
        if (FullScreenUnavailableReason(tab) is { } reason)
        {
            StatusText.Text = $"{SessionLabel(tab)}: {reason}";
            return;
        }
        if (IsShown(tab))
        {
            EnterFullScreenNow(tab);
            return;
        }
        WorkspaceTabs.SelectedItem = tab.Container;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => EnterFullScreenNow(tab)));
    }

    /// <summary>
    /// B2 "Start in full screen": the tab has just connected for the first time. Only the selected tab goes full screen,
    /// through the same path as the Full screen command (S6); a tab that connected in the background stays in its tab.
    /// The request runs only for the connection it was queued for, and only if the tab is still selected.
    /// </summary>
    private void StartInFullScreen(WorkspaceTab tab, long queued)
    {
        if (tab.StartFullScreenQueued != queued)
        {
            return;
        }
        tab.StartFullScreenQueued = null;
        if (!Tabs.Contains(tab) || tab.PendingClose || tab.Snapshot?.State != RdpSessionState.Connected)
        {
            return;
        }
        if (!IsShown(tab))
        {
            StatusText.Text = BackgroundStartMessage(tab);
            return;
        }
        EnterFullScreen(tab);
    }

    private string BackgroundStartMessage(WorkspaceTab tab) =>
        $"{SessionLabel(tab)} connected in a background tab, so it didn't start full screen.";

    private void EnterFullScreenNow(WorkspaceTab tab)
    {
        if (!Tabs.Contains(tab) || !IsShown(tab))
        {
            return;
        }
        var problem = tab.FullScreenTarget is { } target
            ? target.EnterFullScreen(tab.PendingClose)
            : SessionFullScreen.ControlNotReadyReason;
        if (problem is not null)
        {
            StatusText.Text = $"{SessionLabel(tab)}: {problem}";
        }
        UpdateSessionControls(tab);
    }

    /// <summary>
    /// The session entered or left the control's own full screen. When it left because the session ended (for example
    /// the connection dropped), the tab shows its state panel and keyboard focus comes back to RDCM.
    /// </summary>
    private void OnFullScreenChanged(WorkspaceTab tab)
    {
        if (!Tabs.Contains(tab))
        {
            return;
        }
        UpdateSessionControls(tab);
        if (tab.FullScreenTarget is not { } fullScreen)
        {
            return;
        }
        if (fullScreen.IsFullScreen)
        {
            // R1-D4: once the control has moved keyboard focus into its own full-screen window.
            if (tab.Session is { } entered)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => entered.ActivateFullScreenWindow(new System.Windows.Interop.WindowInteropHelper(HostWindow(tab)).Handle)));
            }
            return;
        }
        if (fullScreen.Snapshot.State == RdpSessionState.Connected)
        {
            StatusText.Text = fullScreen.FullScreenExitReason is { } why
                ? $"{SessionLabel(tab)}: {why}"
                : $"{SessionLabel(tab)} is back in its tab.";
            if (tab.Session is { } session)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => ReturnToTab(tab, session)));
            }
            return;
        }
        if (IsShown(tab) && tab.View is { } view)
        {
            var target = view.FocusTargetWhenSessionHides;
            System.Windows.Input.FocusManager.SetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(target), target);
            HostWindow(tab).Activate();
            target.Focus();
        }
    }

    /// <summary>
    /// R1-D4: the session left full screen and is still connected. RDCM becomes the active window again, with keyboard
    /// focus in the session, when the tab is still selected and the foreground is RDCM's own (never another program's).
    /// </summary>
    private void ReturnToTab(WorkspaceTab tab, EmbeddedRdpControl session)
    {
        // Never past a modal dialog, and not while the tab or RDCM is closing (as for a focus release).
        if (!Tabs.Contains(tab) || session.IsFullScreen || tab.PendingClose || _allowClose ||
            System.Windows.Interop.ComponentDispatcher.IsThreadModal ||
            !SessionFullScreen.ReturnsToTabAfterLeaving(session.Snapshot.State == RdpSessionState.Connected,
                IsShown(tab), EmbeddedRdpControl.ForegroundIsOwn()))
        {
            return;
        }
        var activated = session.ActivateMainWindow(new System.Windows.Interop.WindowInteropHelper(HostWindow(tab)).Handle);
        session.FocusRemoteDesktop();
        AppLog.Information($"Session {tab.Identity.SessionId}: back in its tab; RDPlex {(activated ? "is" : "isn't")} the foreground window.");
    }

    /// <summary>
    /// Subscribes the tab to its session's focus releases. The notification arrives inside the native callback, so it only
    /// schedules <see cref="OnSessionFocusReleased"/>, which rechecks everything when the dispatcher delivers it (B4).
    /// </summary>
    private void WireFocusRelease(WorkspaceTab tab)
    {
        if (tab.FocusReleaseSource is { } source)
        {
            source.FocusReleased += (generation, target) =>
                Dispatcher.BeginInvoke(new Action(() => OnSessionFocusReleased(tab, generation, target)));
        }
    }

    /// <summary>
    /// B4 (TD-06): the session's control released keyboard focus (Ctrl+Alt+Left or Ctrl+Alt+Right in windowed mode). Runs
    /// after the native callback, so it rechecks the control generation, the tab, the session and RDCM now; otherwise
    /// focus stays where it is. Left goes to the connection list, right to the session's tab; both are named for Narrator.
    /// </summary>
    private void OnSessionFocusReleased(WorkspaceTab tab, int generation, FocusReleaseTarget target)
    {
        try
        {
            var reason = SessionFocusRelease.IgnoreReason(generation, tab.FocusReleaseSource, Tabs.Contains(tab),
                IsShown(tab), tab.PendingClose || _allowClose || _closeAfterNativeDialogs,
                HostWindow(tab).IsActive, System.Windows.Interop.ComponentDispatcher.IsThreadModal);
            if (reason is not null)
            {
                AppLog.Information($"Session {tab.Identity.SessionId}: keyboard focus release ignored because {reason}.");
                return;
            }
            if (target == FocusReleaseTarget.ConnectionList)
            {
                if (tab.SeparateWindow is not null)
                {
                    Activate();
                }
                if (FocusConnectionListAfterRelease())
                {
                    return;
                }
            }
            // B16: a session in a window of its own keeps focus in that window, on its toolbar.
            if (tab.SeparateWindow is not null || !tab.Container.Focus())
            {
                tab.AppControlsButton?.Focus();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            AppLog.Error($"Moving keyboard focus after a focus release failed (0x{exception.HResult:X8}).");
        }
    }

    /// <summary>
    /// Opens a collapsed sidebar and focuses the selected connection (the first when none is selected), or the search box
    /// when no connection is listed.
    /// </summary>
    private bool FocusConnectionListAfterRelease()
    {
        if (ProfileSidebar.Visibility != Visibility.Visible)
        {
            SetSidebarCollapsed(false);
            UpdateLayout();
        }
        if (ConnectionsList.Items.Count == 0)
        {
            return SearchBox.Focus();
        }
        ConnectionsList.SelectedItem ??= ConnectionsList.Items[0];
        FocusSelectedConnection();
        return true;
    }

    /// <summary>
    /// A click on a session's tab sends the keyboard to its remote desktop when it's connected, so what is typed next reaches
    /// the session just selected; otherwise the tab keeps focus (WPF would move it to the first button of the tab's toolbar).
    /// After the tab has handled the click, so its own focus change comes first. The keyboard routes leave focus on the tab
    /// (<see cref="SelectTabFromKeyboard"/>).
    /// </summary>
    private void FocusSessionAfterTabClick(WorkspaceTab tab) =>
        Dispatcher.InvokeAsync(() =>
        {
            // Never past a modal dialog (a sign-in prompt can open during a drag), nor while the tab or RDPlex is closing.
            if (!ReferenceEquals(WorkspaceTabs.SelectedItem, tab.Container) || tab.PendingClose || _allowClose ||
                System.Windows.Interop.ComponentDispatcher.IsThreadModal || Tabs.Any(other => other.Session.IsNativeDialogOpen))
            {
                return;
            }
            if (tab.SeparateWindow is null && tab.Session.Snapshot.State == RdpSessionState.Connected && !tab.Session.IsFullScreen)
            {
                tab.Session.FocusRemoteDesktop();
            }
            else
            {
                tab.Container.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);

    /// <summary>The toolbar's … button opens the tab's own menu.</summary>
    private static void ShowSessionMenu(WorkspaceTab tab, Button button)
    {
        if (tab.Container.ContextMenu is not { } menu) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.Closed += Reset;
        menu.IsOpen = true;

        void Reset(object? sender, RoutedEventArgs e)
        {
            menu.Closed -= Reset;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        }
    }

    private System.Windows.Controls.ContextMenu CreateSessionContextMenu(WorkspaceTab tab)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        var focus = CreateMenuItem("Focus remote desktop", $"Focus {SessionLabel(tab)} remote desktop",
            "\uE8B0", null, (_, _) => tab.Session.FocusRemoteDesktop());
        var fullScreen = CreateMenuItem("Full screen", $"Show {SessionLabel(tab)} session full screen",
            "\uE740", null, (_, _) => EnterFullScreen(tab));
        ToolTipService.SetShowOnDisabled(fullScreen, true);
        var reconnect = CreateMenuItem("Reconnect", $"Reconnect: {SessionLabel(tab)} session",
            "\uE72C", null, (_, _) => ReconnectTab(tab));
        var disconnect = CreateMenuItem("Disconnect", $"Disconnect {SessionLabel(tab)} session",
            "\uE73B", null, (_, _) => tab.Session.DisconnectSession());
        menu.Items.Add(focus);
        menu.Items.Add(fullScreen);
        menu.Items.Add(reconnect);
        menu.Items.Add(disconnect);
        System.Windows.Controls.MenuItem? saveAs = null;
        if (tab.Identity.IsTransient)
        {
            // A22: its accessible name doesn't read out the address.
            saveAs = CreateMenuItem("Save as connection…", "Save this Quick Connect session's computer, port and user name as a connection",
                "\uE74E", null, (_, _) => SaveSessionAsConnection(tab));
            menu.Items.Add(new Separator());
            menu.Items.Add(saveAs);
        }
        // B12: move the tab within the strip.
        var moveLeft = CreateMenuItem("Move tab left", $"Move {SessionLabel(tab)} tab left", "\uE76B", _commands.Get("session.moveleft").DisplayShortcut,
            (_, _) => MoveTab(tab, Tabs.IndexOf(tab) - 1));
        var moveRight = CreateMenuItem("Move tab right", $"Move {SessionLabel(tab)} tab right", "\uE76C", _commands.Get("session.moveright").DisplayShortcut,
            (_, _) => MoveTab(tab, Tabs.IndexOf(tab) + 1));
        // B16: the session in a window of its own, and back.
        var newWindow = CreateMenuItem("Move to new window", $"Move {SessionLabel(tab)} to a new window", "\uE8A7", null,
            (_, _) => MoveToSeparateWindow(tab));
        ToolTipService.SetShowOnDisabled(newWindow, true);
        var backToTabs = CreateMenuItem("Move back to tabs", $"Move {SessionLabel(tab)} back to tabs", "\uE73F", null,
            (_, _) => MoveBackToTabs(tab));
        ToolTipService.SetShowOnDisabled(backToTabs, true);
        menu.Items.Add(new Separator());
        menu.Items.Add(moveLeft);
        menu.Items.Add(moveRight);
        menu.Items.Add(newWindow);
        menu.Items.Add(backToTabs);
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateMenuItem("Close", $"Close {SessionLabel(tab)} session tab",
            "\uE711", "Ctrl+W", (_, _) => CloseTab(tab, confirm: true)));
        menu.Opened += (_, _) =>
        {
            var state = tab.Snapshot?.State ?? RdpSessionState.Created;
            focus.IsEnabled = state == RdpSessionState.Connected;
            var fullScreenReason = FullScreenUnavailableReason(tab);
            fullScreen.IsEnabled = fullScreenReason is null;
            fullScreen.ToolTip = fullScreenReason ?? SessionFullScreen.Help;
            AutomationProperties.SetHelpText(fullScreen, fullScreenReason ?? SessionFullScreen.Help);
            reconnect.IsEnabled = CanReconnect(state) && !tab.PendingClose;
            // As the page of a session that failed says it.
            var again = state == RdpSessionState.Failed ? "Try again" : "Reconnect";
            reconnect.Header = again;
            AutomationProperties.SetName(reconnect, $"{again}: {SessionLabel(tab)} session");
            disconnect.IsEnabled = CanDisconnect(state);
            if (saveAs is not null) saveAs.IsEnabled = !tab.PendingClose;
            moveLeft.IsEnabled = Tabs.IndexOf(tab) > 0;
            moveRight.IsEnabled = Tabs.IndexOf(tab) is var index && index >= 0 && index < Tabs.Count - 1;
            moveLeft.Visibility = moveRight.Visibility = tab.SeparateWindow is null ? Visibility.Visible : Visibility.Collapsed;
            var separateReason = SeparateWindowUnavailableReason(tab);
            newWindow.Visibility = tab.SeparateWindow is null ? Visibility.Visible : Visibility.Collapsed;
            newWindow.IsEnabled = separateReason is null;
            newWindow.ToolTip = separateReason;
            AutomationProperties.SetHelpText(newWindow, separateReason ?? string.Empty);
            var backReason = MoveUnavailableReason(tab);
            backToTabs.Visibility = tab.SeparateWindow is null ? Visibility.Collapsed : Visibility.Visible;
            backToTabs.IsEnabled = backReason is null;
            backToTabs.ToolTip = backReason;
            AutomationProperties.SetHelpText(backToTabs, backReason ?? string.Empty);
        };
        return menu;
    }

    private static bool CanReconnect(RdpSessionState state) =>
        state is RdpSessionState.Connected or RdpSessionState.Disconnected or RdpSessionState.Failed;

    private static bool CanDisconnect(RdpSessionState state) =>
        state is RdpSessionState.Created or RdpSessionState.Connecting or RdpSessionState.Connected
            or RdpSessionState.Reconnecting or RdpSessionState.AutoReconnecting;

    /// <summary>Why the tab can't go full screen now (closing, not connected, or no ready control), or null when it can.</summary>
    private static string? FullScreenUnavailableReason(WorkspaceTab tab) =>
        tab.PendingClose ? SessionFullScreen.ClosingReason
        : tab.FullScreenTarget is { } target ? target.FullScreenUnavailableReason(closing: false)
        : SessionFullScreen.UnavailableReason(tab.Snapshot?.State ?? RdpSessionState.Created, false, controlReady: false, active: false);

    /// <summary>The tab's name for labels and messages: a temporary tab's private label, never its address.</summary>
    private static string SessionLabel(WorkspaceTab tab) =>
        tab.Identity.IsTransient ? $"Private Quick Connect {tab.PrivateSessionNumber}" : tab.Identity.Name;

    /// <summary>A session's own line in the status bar, remembered with its session so that a later change replaces only this line.</summary>
    private void ShowSessionStatus(WorkspaceTab tab)
    {
        _sessionStatusOf = tab.Identity.SessionId;
        StatusText.Text = _sessionStatus = $"{SessionLabel(tab)}: {(tab.Snapshot is { } snapshot ? PublicStatus(tab, snapshot) : tab.Status)}";
    }

    /// <summary>What the status bar says about a session: its message, or only its state when the message could name a private address.</summary>
    private static string PublicStatus(WorkspaceTab tab, RdpSessionSnapshot snapshot) =>
        // A failure in the words of the session's own page, which a check or a wait changes. They are fixed and never name an address.
        snapshot.State == RdpSessionState.Failed && tab.View is { } view ? view.StateTitle.Text
        : tab.Identity.IsTransient ? SessionIndicator.Describe(SessionIndicator.For(snapshot.State))
        // What Windows reported can be several lines long.
        : snapshot is { State: RdpSessionState.Failed, Failure: { } failure }
            ? RdpFailureClassifier.Describe(failure.Category, snapshot.EndReason, snapshot.Identity.Port).Title
        : snapshot.Message;

    private static System.Windows.Controls.MenuItem CreateMenuItem(
        string text,
        string automationName,
        string icon,
        string? gesture,
        RoutedEventHandler action)
    {
        var item = new System.Windows.Controls.MenuItem { Header = text, InputGestureText = gesture ?? "" };
        UiAssist.SetIcon(item, icon);
        AutomationProperties.SetName(item, automationName);
        item.Click += action;
        return item;
    }

    private void FocusApplication_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Control control)
        {
            control.Focus();
        }
    }

    private static void UpdateSessionControls(WorkspaceTab tab)
    {
        var state = tab.Snapshot?.State ?? RdpSessionState.Created;
        if (tab.HeaderMark is not null) tab.HeaderMark.State = SessionIndicator.For(state);
        if (tab.FullScreenButton is not null)
        {
            var fullScreenReason = FullScreenUnavailableReason(tab);
            tab.FullScreenButton.IsEnabled = fullScreenReason is null;
            tab.FullScreenButton.ToolTip = fullScreenReason ?? SessionFullScreen.Help;
            AutomationProperties.SetHelpText(tab.FullScreenButton, fullScreenReason ?? SessionFullScreen.Help);
        }
        var canSetDisplay = state is RdpSessionState.Created or RdpSessionState.Connecting
            or RdpSessionState.Connected;
        if (tab.ResolutionPicker is not null)
        {
            tab.ResolutionPicker.IsEnabled = canSetDisplay;
        }
        if (tab.ScalePicker is not null)
        {
            tab.ScalePicker.IsEnabled = canSetDisplay;
        }
    }

    private void UpdateSessionIndicators()
    {
        SessionIndicators = Tabs
            .Where(tab => tab.Identity.ProfileId.HasValue)
            .GroupBy(tab => tab.Identity.ProfileId.GetValueOrDefault())
            .ToDictionary(group => group.Key,
                group => SessionIndicator.Combine(group.Select(tab => tab.Snapshot?.State ?? RdpSessionState.Created)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SessionIndicators)));

        UpdateSessionSummary();
        _palette?.RefreshSessions();
    }

    /// <summary>
    /// WPF falls back to the tab control itself when the focused control becomes unavailable, for example the Disconnect
    /// button after it is pressed. The selected session tab is the useful place: its accessible name says which session
    /// it is and its state, and Tab and the arrow keys continue from there.
    /// </summary>
    private void WorkspaceTabs_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!ReferenceEquals(e.NewFocus, WorkspaceTabs))
        {
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(Keyboard.FocusedElement, WorkspaceTabs) && WorkspaceTabs.SelectedItem is TabItem { IsEnabled: true } item)
            {
                item.Focus();
            }
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void WorkspaceTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender == WorkspaceTabs && WorkspaceTabs.SelectedItem is TabItem { Tag: WorkspaceTab tab } item)
        {
            ShowSessionStatus(tab);
            item.BringIntoView();
        }
        if (sender == WorkspaceTabs && ReferenceEquals(e.Source, WorkspaceTabs) && _homeReady)
        {
            ShowConnections(home: ReferenceEquals(WorkspaceTabs.SelectedItem, HomeTab));
            UpdateSessionSummary();
            _palette?.RefreshSessions();
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_profileView is null || _activatingSavedView) return;
        var previous = _searchQuery;
        _searchQuery = SearchQuery.Parse(SearchBox.Text);
        // Typing additional characters often leaves the same rows. Keep the realized groups and focus in that case.
        if (Profiles.Any(profile => MatchesListSearch(previous, profile) != MatchesListSearch(_searchQuery, profile)))
            _profileView.Refresh();
        RefreshProfileView(refresh: false);
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var enter = e.Key == Key.Enter && ShortcutModifiers() == ModifierKeys.None;
        if (!enter && e.Key is not (Key.Down or Key.Up) || ConnectionsList.Items.Count == 0)
        {
            return;
        }

        e.Handled = true;
        // I2: an Enter still held down, from a dialog that just closed for example, isn't meant for the search box.
        if (enter && e.IsRepeat) return;
        if (enter && !_searchQuery.IsEmpty && ConnectionsList.Items.Count == 1 &&
            ConnectionsList.Items[0] is ConnectionProfile only && IsInView(only))
        {
            ConnectionsList.SelectedItem = only;
            OpenTab(only);
            return;
        }
        GoToList(last: e.Key == Key.Up);
    }

    /// <summary>From the search box to a row that can be seen: a chosen one, or the first or last. With none it's the collapsed group they are in.</summary>
    private void GoToList(bool last)
    {
        if (ConnectionsList.SelectedItems.OfType<ConnectionProfile>().FirstOrDefault(profile => CollapsedGroupOf(profile) is null) is { } chosen)
        {
            FocusConnection(chosen);
            return;
        }
        var rows = ConnectionsList.Items.OfType<ConnectionProfile>();
        if ((last ? rows.Reverse() : rows).FirstOrDefault(profile => CollapsedGroupOf(profile) is null) is { } row)
        {
            ConnectionsList.SelectedItem = row;
            FocusConnection(row);
            return;
        }
        if (rows.FirstOrDefault() is not { } hidden || CollapsedGroupOf(hidden) is not { } group) return;
        GroupHeader(ConnectionsList, group)?.Focus();
        StatusText.Text = ConnectionsList.Items.Count == 1
            ? $"“{hidden.Name}” is in the collapsed group “{GroupPath.Leaf(group)}”. Open the group to see it."
            : "These connections are in collapsed groups. Open a group to see them.";
    }

    /// <summary>The outermost collapsed group that hides a connection's row, or null.</summary>
    private string? CollapsedGroupOf(ConnectionProfile profile) => _profileView.GroupDescriptions
        .Select((level, index) => level.GroupNameFromItem(profile, index, System.Globalization.CultureInfo.CurrentCulture) as string)
        .FirstOrDefault(name => name is not null && _collapsedGroups.Contains(name));

    private static System.Windows.Controls.Primitives.ToggleButton? GroupHeader(DependencyObject root, string group)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is System.Windows.Controls.Primitives.ToggleButton { TemplatedParent: Expander { DataContext: System.Windows.Data.CollectionViewGroup { Name: string name } } } header &&
                string.Equals(name, group, StringComparison.OrdinalIgnoreCase)) return header;
            if (GroupHeader(child, group) is { } found) return found;
        }
        return null;
    }

    /// <summary>I2: a connection's row is on screen now, without scrolling: its group is open, and the list and the window have room for it.</summary>
    private bool IsInView(ConnectionProfile profile)
    {
        if (CollapsedGroupOf(profile) is not null) return false;
        ConnectionsList.UpdateLayout();
        if (ConnectionsList.ItemContainerGenerator.ContainerFromItem(profile) is not ListBoxItem { IsVisible: true, ActualHeight: > 0 } row) return false;
        var middle = new System.Windows.Point(row.ActualWidth / 2, row.ActualHeight / 2);
        for (var around = System.Windows.Media.VisualTreeHelper.GetParent(row); around is not null; around = System.Windows.Media.VisualTreeHelper.GetParent(around))
        {
            if (around is ScrollContentPresenter or System.Windows.Controls.ListBox or Window &&
                !new Rect(((UIElement)around).RenderSize).Contains(row.TranslatePoint(middle, (UIElement)around))) return false;
        }
        return true;
    }

    private void FocusSelectedConnection()
    {
        if (ConnectionsList.SelectedItem is { } selected) FocusConnection(selected);
    }

    /// <summary>
    /// Focuses a connection's row. The list virtualizes rows, so one off screen is scrolled into view first; focusing the
    /// list itself instead would make Enter and Down act on the wrong item.
    /// </summary>
    private void FocusConnection(object profile, bool retry = true)
    {
        ConnectionsList.ScrollIntoView(profile);
        ConnectionsList.UpdateLayout();
        if (ConnectionsList.ItemContainerGenerator.ContainerFromItem(profile) is ListBoxItem item)
        {
            item.Focus();
        }
        else if (retry)
        {
            Dispatcher.BeginInvoke(() => FocusConnection(profile, retry: false), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void ConnectionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_selecting) UpdateSelectionCommands();
    }

    private void UpdateSelectionCommands()
    {
        // A3: single-connection commands need exactly one selection; Remove and Edit together act on every selected one.
        var selected = SelectedProfile;
        var count = ConnectionsList.SelectedItems.Count;
        var enabled = selected is not null;
        if (ConnectionsList.ContextMenu is not null)
        {
            foreach (var item in ConnectionsList.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>())
            {
                item.IsEnabled = item.Tag switch
                {
                    "single" => enabled,
                    "selection" => count > 0,
                    "multiple" => count > 1,
                    _ => item.IsEnabled
                };
                // What can't be done with this many isn't listed: the commands for several, or the ones for one.
                if (item.Tag is "single" or "multiple") item.Visibility = count > 1 == item.Tag is "multiple" ? Visibility.Visible : Visibility.Collapsed;
            }
            AutomationProperties.SetName(ListRemoveMenuItem,
                count > 1 ? $"Remove {count} selected connections" : "Remove selected connection");
            UpdateWakeMenuItem();
            ConnectSelectedMenuItem.Header = count > 1 ? $"Connect to all {count} selected" : "Connect to all selected";
            AutomationProperties.SetName(ConnectSelectedMenuItem,
                count > 1 ? $"Connect to all {count} selected connections" : "Connect to all selected connections");
        }
        ShowSelectionTools(count);
        UpdateSelectionAnnouncement(count);
        var isFavorite = selected is not null && _favoriteIds.Contains(selected.Id);
        FavoriteMenuItem.Header = isFavorite ? "Remove from favourites" : "Add to favourites";
        UiAssist.SetIcon(FavoriteMenuItem, isFavorite ? "\uE735" : "\uE734");
        AutomationProperties.SetName(FavoriteMenuItem,
            isFavorite ? "Remove selected connection from favourites" : "Add selected connection to favourites");
    }

    private void ConnectionsList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source)
        {
            return;
        }

        var item = ItemsControl.ContainerFromElement(ConnectionsList, source) as ListBoxItem;
        if (item is not null)
        {
            // A3: right-clicking a selected row keeps the whole selection; another row becomes the only selection.
            if (!item.IsSelected)
            {
                ConnectionsList.SelectedItem = ConnectionsList.ItemContainerGenerator.ItemFromContainer(item);
            }
            item.Focus();
        }
    }

    private void UpdateConnectionCount() => RefreshProfileView();

    private void UpdateWorkspace()
    {
        UpdateFirstRunWelcome();
        UpdateProfileEmptyState();
        UpdateSessionIndicators();
    }

    /// <summary>The first-run actions take their titles, Narrator names and shortcuts from the command registry.</summary>
    private void InitializeFirstRunWelcome()
    {
        foreach (var button in FirstRunActions.Children.OfType<Button>())
        {
            var command = _commands.Get((string)button.Tag);
            AutomationProperties.SetName(button, command.Title);
            if (command.DisplayShortcut is { } shortcut)
            {
                AutomationProperties.SetAcceleratorKey(button, shortcut);
                button.ToolTip = $"{command.Title} ({shortcut})";
            }
        }
    }

    /// <summary>
    /// Shows the welcome (C1) on Home exactly while no profile exists. Nothing is stored: it follows the profile list.
    /// When it hides with focus inside, focus moves to the connection list instead of a collapsed button.
    /// </summary>
    private void UpdateFirstRunWelcome()
    {
        var visibility = Profiles.Count == 0 && _onHome ? Visibility.Visible : Visibility.Collapsed;
        if (visibility == Visibility.Visible) FirstRunRestore.Visibility = CanRestoreConnections() ? Visibility.Visible : Visibility.Collapsed;
        if (FirstRunWelcome.Visibility == visibility)
        {
            return;
        }
        var hadFocus = visibility == Visibility.Collapsed &&
                       (FirstRunWelcome.IsKeyboardFocusWithin ||
                        FocusManager.GetFocusedElement(this) is System.Windows.Media.Visual focused && FirstRunWelcome.IsAncestorOf(focused));
        FirstRunWelcome.Visibility = visibility;
        ConnectionsPage.Visibility = visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (hadFocus)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (FirstRunWelcome.Visibility == Visibility.Visible) return;
                if (!ConnectionsList.IsVisible)
                {
                    MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                }
                else if (ConnectionsList.SelectedItem is not null)
                {
                    FocusSelectedConnection();
                }
                else
                {
                    ConnectionsList.Focus();
                }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>There were connections here before: a recovery point, or a file that couldn't be read.</summary>
    private bool CanRestoreConnections()
    {
        if (!_profilesLoaded) return true;
        try
        {
            return _store.GetRecoveryPoints().Count > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Restore says what is wrong with the folder.
            return true;
        }
    }

    private void FirstRunAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id } && _commands.Get(id) is { } command && command.CanExecute())
        {
            command.Execute();
        }
    }

    private void RefreshProfileView(bool refresh = true)
    {
        // A9: a new deepest "Parent/Child" group adds a tree level; removing it drops the level.
        UpdateGroupLevels();
        if (refresh)
        {
            _searchQuery = SearchQuery.Parse(SearchBox.Text);
            _profileView.Refresh();
        }
        UpdateSearchHighlights();
        // The view's count is the filtered count, so the profiles are filtered only once per refresh.
        var filtered = _profileView.Count;
        var narrowed = !_searchQuery.IsEmpty || _listMode != ConnectionListMode.All || (_onHome && _groupFilter is not null);
        // Beside a session the sections already show how many there are.
        ConnectionCountText.Visibility = narrowed || _onHome ? Visibility.Visible : Visibility.Collapsed;
        ConnectionCountText.Text = narrowed ? $"{filtered} of {Profiles.Count}" : $"{Profiles.Count}";
        AutomationProperties.SetName(ConnectionCountText, narrowed
            ? $"Showing {filtered} of {Profiles.Count} connections"
            : Profiles.Count == 1 ? "1 saved connection" : $"{Profiles.Count} saved connections");
        UpdateSectionCounts();
        UpdateSavedViewIndicator();
        UpdateProfileEmptyState();
        UpdateHome();
    }

    private void UpdateProfileEmptyState()
    {
        if (_searchQuery.Error is { } error)
        {
            ShowProfileEmptyState("\uE721", "Check the search filters", error, "Clear search", accent: false);
            return;
        }
        if (Profiles.Count == 0)
        {
            ShowProfileEmptyState("\uE7F4", "No connections yet",
                "Create a connection to start your remote desktop workspace.", "New connection", accent: true);
            return;
        }

        if (_profileView.Count > 0)
        {
            ProfileEmptyState.Visibility = Visibility.Collapsed;
            return;
        }

        if (!_searchQuery.IsEmpty)
        {
            ShowProfileEmptyState("\uE721", "No matching connections",
                _searchQuery.Hint ?? "Try another search or remove a filter.", "Clear search", accent: false);
        }
        else if (_listMode == ConnectionListMode.Favorites)
        {
            ShowProfileEmptyState("\uE734", "No favourites yet",
                "Right-click a connection and choose Add to favourites, or press Ctrl+D.", "Show all", accent: false);
        }
        else
        {
            ShowProfileEmptyState("\uE81C", "No recent connections",
                "Connections you open successfully appear here.", "Show all", accent: false);
        }
    }

    private void ShowProfileEmptyState(string icon, string title, string message, string action, bool accent)
    {
        ProfileEmptyIcon.Text = icon;
        ProfileEmptyTitle.Text = title;
        var messageChanged = ProfileEmptyMessage.Text != message;
        ProfileEmptyMessage.Text = message;
        ProfileEmptyAction.Content = action;
        if (accent)
        {
            ProfileEmptyAction.Style = (Style)FindResource("AccentButton");
        }
        else
        {
            ProfileEmptyAction.ClearValue(StyleProperty);
        }
        ProfileEmptyState.Visibility = Visibility.Visible;
        if (messageChanged) System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(ProfileEmptyMessage)?
            .RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void ProfileEmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (Profiles.Count == 0 && _searchQuery.Error is null)
        {
            Add_Click(sender, e);
        }
        else if (ClearDiscoverySearch())
        {
            SearchBox.Focus();
        }
        else
        {
            SetListMode(ConnectionListMode.All);
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        ClearDiscoverySearch();
        SearchBox.Focus();
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e) =>
        SetSidebarCollapsed(ProfileSidebar.Visibility == Visibility.Visible);

    /// <summary>Shows or hides the narrow list beside a session. Home always shows the connections.</summary>
    private void SetSidebarCollapsed(bool collapsed)
    {
        if (collapsed) KeepSidebarWidth();
        var focusWasInSidebar = !_onHome && ProfileSidebar.IsKeyboardFocusWithin;
        _settings.SidebarCollapsed = collapsed;
        ApplySidebar();
        if (collapsed && focusWasInSidebar)
        {
            SidebarToggleButton.Focus();
        }
    }

    /// <summary>The width the user gave the list by dragging its edge.</summary>
    private void KeepSidebarWidth()
    {
        if (ProfileColumn.ActualWidth > 0) _settings.SidebarWidth = Math.Clamp(ProfileColumn.ActualWidth, SidebarMinWidth, SidebarMaxWidth);
    }

    private void ApplySidebar()
    {
        var collapsed = _settings.SidebarCollapsed;
        ProfileColumn.MinWidth = collapsed ? 0 : Math.Min(AppSettings.DefaultSidebarWidth, SidebarMinWidth * TextScale.WindowFactor);
        ProfileColumn.MaxWidth = SidebarMaxWidth;
        ProfileColumn.Width = new GridLength(collapsed ? 0 : _settings.SidebarWidth);
        ProfileSidebar.Visibility = collapsed && !_onHome ? Visibility.Collapsed : Visibility.Visible;
        SidebarSplitter.Visibility = collapsed || _onHome ? Visibility.Collapsed : Visibility.Visible;

        var action = collapsed ? "Show" : "Hide";
        SidebarToggleButton.ToolTip = $"{action} connections (Ctrl+B)";
        AutomationProperties.SetName(SidebarToggleButton, $"{action} connections");
    }

    private bool SaveProfiles()
    {
        if (!CanModifyProfiles()) return false;
        try
        {
            ForgetUndo();
            _store.Save(Profiles);
            _workspaceProfilesSkipped = false;
            // In-place edits were protected when applied (ApplyProfileValues); this drops values no longer in use.
            QueueDiagnosticRedaction();
            ReportKeptNewerConnections(this);
            return true;
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (NotSupportedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Couldn't save connections", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Couldn't verify a recovery copy",
                "Your changes were kept off disk. Check the connection recovery files before saving again.", ChoiceDialogKind.Warning);
        }
        catch (IOException exception)
        {
            ShowError("Couldn't save connections",
                "Your change wasn't saved because the connections file couldn't be written. Check that the file isn't open elsewhere and that the disk has space.",
                exception, $"File: {_store.FilePath}");
        }
        catch (UnauthorizedAccessException exception)
        {
            ShowError("Couldn't save connections",
                "Your change wasn't saved because access to the connections file was denied.",
                exception, $"File: {_store.FilePath}");
        }

        return false;
    }

    // Shown once, when a save keeps a file with newer details aside. Callers' status messages can't hide it.
    private void ReportKeptNewerConnections(Window owner)
    {
        if (_store.PreservedNewerDataPath is not { } kept) return;
        ChoiceDialog.ShowMessage(owner, "Previous connections file kept",
            _store.PreservedBackupHadDroppedDetails
                ? "RDPlex saved your change. The connections backup had multi-line notes, display preferences, environment labels, administrative session choices, RD Gateways, maximum reconnect attempts or Wake-on-LAN settings that your connections no longer have; an older version of RDPlex (formerly RDCM) may have saved over them. RDPlex kept that backup unchanged under a new name in the same folder and didn't merge it. Compare it with your connections and re-enter any details you need."
                : "RDPlex saved your change. The previous file had details from a newer version of RDPlex, so RDPlex kept it unchanged under a new name in the same folder.",
            ChoiceDialogKind.Information, $"Kept file: {kept}");
    }

    /// <summary>True for RDCM's own saved-data files, which an export must never replace, however the path reaches them.</summary>
    internal bool IsWorkspaceFile(string path)
    {
        return WorkspaceFileWrite.IsProtectedDestination(path,
            [_store.FilePath, _settingsStore.FilePath, _templateStore.WorkspaceFilePath, _savedViewStore.WorkspaceFilePath],
            _store.RecoveryFolder);
    }

    private static ConnectionProfile CopyProfile(ConnectionProfile source) => source.Copy();

    private static void CopyProfile(ConnectionProfile source, ConnectionProfile target)
    {
        target.Name = source.Name;
        target.Host = source.Host;
        target.Port = source.Port;
        target.Username = source.Username;
        target.Group = source.Group;
        target.Notes = source.Notes;
        target.LocalResources = source.LocalResources;
        target.Tags = source.Tags;
        target.Display = source.Display;
        target.Environment = source.Environment;
        target.AdminSession = source.AdminSession;
        target.Gateway = source.Gateway;
        target.ReconnectAttempts = source.ReconnectAttempts;
        target.WakeOnLan = source.WakeOnLan;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (DeferCloseForWorkspaceBackup(e)) return;
        // Each closing pass decides afresh whether to wait for sign-in windows.
        _closeAfterNativeDialogs = false;
        if (!_allowClose && Tabs.Any(tab => tab.Session is { HasActiveSession: true }))
        {
            var activeCount = Tabs.Count(tab => tab.Session is { HasActiveSession: true });
            var choice = new ChoiceDialog(
                "Remote sessions are still active",
                $"Disconnect {activeCount} active remote session(s) and exit RDPlex?",
                [
                    new("Disconnect all & exit", "Disconnect all active remote sessions and exit", false),
                    new("Cancel", "Cancel exit and keep sessions open", true)
                ]) { Owner = DialogOwner };
            if (choice.ShowDialog() != true || choice.SelectedChoice != 0)
            {
                e.Cancel = true;
                return;
            }
        }

        KeepSidebarWidth();
        _settings.MainWindow = WindowPlacementService.Capture(this) ?? _settings.MainWindow;
        // B11: the saved connections with tabs, in tab order, for the next start; Quick Connect tabs aren't kept. After an
        // unexpected error none are, so a session that crashes RDCM doesn't do it again at every start. When the
        // connections couldn't be loaded, the list from the last good start is kept.
        if (!_settings.ReopenSessionsAtStartup || IsDemo || _closingAfterFatalError)
        {
            _settings.LastSessions = null;
        }
        else if (_profilesLoaded)
        {
            _settings.LastSessions = AppSettings.NormalizeSessions(
                Tabs.Where(tab => !tab.PendingClose).Select(tab => tab.Identity.ProfileId).OfType<Guid>());
        }
        if (!TrySaveSettings(out var error) && error is not null)
        {
            AppLog.Warning("Saving preferences on close failed.", error);
            ChoiceDialog.ShowMessage(DialogOwner, "Preferences weren't saved", SettingsSaveMessage(error, closing: true),
                ChoiceDialogKind.Warning);
        }

        // Checked last, after any dialog above: a connecting session may have opened its sign-in window meanwhile.
        if (Tabs.Any(tab => tab.Session is { IsNativeDialogOpen: true }))
        {
            // Releasing a control while its Windows Security dialog is open blocks inside the control. The user has
            // chosen to disconnect everything, so end every session and close once every dialog has gone (see ApplySnapshot).
            e.Cancel = true;
            _closeAfterNativeDialogs = true;
            foreach (var tab in Tabs.Where(tab => tab.Session.HasActiveSession))
            {
                tab.Session.DisconnectSession();
            }
            StatusText.Text = "RDPlex closes when the Windows Security window closes";
            return;
        }

        SystemParameters.StaticPropertyChanged -= SystemParameters_StaticPropertyChanged;
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(TextBlock.TextProperty, typeof(TextBlock))
            .RemoveValueChanged(StatusText, AnnounceStatus);
        _allowClose = true;
        foreach (var tab in Tabs.ToList())
        {
            StopRecovery(tab);
            tab.Session?.Dispose();
            tab.Host?.Dispose();
            CloseSeparateWindow(tab);
        }
    }

    private bool _allowClose;
    private bool _closeAfterNativeDialogs;
}

public sealed class WorkspaceTab(SessionIdentity identity, EmbeddedRdpControl session) : INotifyPropertyChanged
{
    private string _status = "Connecting...";
    private SessionIdentity _identity = identity;
    private bool _profileChanged;

    public EmbeddedRdpControl Session { get; } = session;

    /// <summary>Full screen for this tab: its session, or a synthetic session in checks (none when there is no control).</summary>
    internal IFullScreenTarget? FullScreenTarget { get; init; } = session;

    /// <summary>What keyboard focus release checks for this tab: its session, or a synthetic session in checks.</summary>
    public IFocusReleaseSource? FocusReleaseSource { get; init; } = session;

    /// <summary>What Try again and Reconnect when available reconnect: its session, or a scripted one in checks.</summary>
    public ISessionReconnectTarget? ReconnectTarget { get; init; } = session;

    /// <summary>The failure panel's check and wait (B5, B6). Never saved.</summary>
    internal TabRecovery Recovery { get; } = new();
    public SessionView? View { get; init; }
    public WindowsFormsHost? Host { get; init; }
    /// <summary>B16: the window of its own the session is in, or null while it's in its tab.</summary>
    internal SessionWindow? SeparateWindow { get; set; }
    internal int PrivateSessionNumber { get; init; }

    /// <summary>B2: the saved profile asks for full screen when this tab first connects. Never saved.</summary>
    internal bool StartFullScreenPending { get; set; }

    /// <summary>B2: the Connected snapshot a queued "start in full screen" belongs to; cleared when that connection ends. Never saved.</summary>
    internal long? StartFullScreenQueued { get; set; }

    /// <summary>Most recent session snapshot applied to the UI.</summary>
    public RdpSessionSnapshot? Snapshot { get; set; }

    /// <summary>The user closed the tab while the control's sign-in dialog was open; it closes once that dialog has closed.</summary>
    public bool PendingClose { get; set; }

    /// <summary>B18: when the tab's connection started (RDCM's clock), or null when it isn't connected. Never saved.</summary>
    public TimeSpan? ConnectedSince { get; set; }
    public TabItem Container { get; set; } = new();
    public TabName HeaderLabel { get; set; } = new();

    /// <summary>A15: the environment badge after the tab name.</summary>
    public EnvironmentBadge? HeaderBadge { get; set; }
    public SessionMark? HeaderMark { get; set; }
    public Button? HeaderCloseButton { get; set; }

    /// <summary>Puts the tab's label in the page that stands in for a session in its own window.</summary>
    internal Action<string>? NamePlaceholder { get; set; }
    public Button? FullScreenButton { get; set; }
    public Button? AppControlsButton { get; set; }
    public ComboBox? ResolutionPicker { get; set; }
    public ComboBox? ScalePicker { get; set; }
    public FrameworkElement? ProfileChangedLabel { get; set; }

    public SessionIdentity Identity
    {
        get => _identity;
        private set
        {
            _identity = value;
            HeaderLabel.FullName = value.Name;
            if (HeaderBadge is not null) HeaderBadge.Environment = value.Environment;
            View?.SetEnvironment(value.Environment);
            Container.ToolTip = Describe(value);
            AutomationProperties.SetHelpText(Container, Describe(value));
            UpdateAutomationName();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Identity)));
        }
    }

    /// <summary>The tab's screen reader name: session name, address and the current status.</summary>
    internal static string AutomationName(SessionIdentity identity, string status) =>
        ProfileEnvironment.AccessibleName(identity.Environment) is { Length: > 0 } environment
            ? $"{identity.Name} session tab, {environment}, {identity.Address}, {status}"
            : $"{identity.Name} session tab, {identity.Address}, {status}";

    private void UpdateAutomationName() => AutomationProperties.SetName(Container, AutomationName(_identity, _status));

    public static string Describe(SessionIdentity identity) =>
        string.Join(" · ", new[] { identity.Address, identity.Username, identity.Group, identity.AdminSession ? "administrative session" : null,
            identity.Gateway is { } gateway ? $"through RD Gateway {gateway.Address}" : null }
            .Where(part => !string.IsNullOrWhiteSpace(part)));

    public void UpdateIdentity(SessionIdentity identity) => Identity = identity;

    public bool ProfileChanged
    {
        get => _profileChanged;
        set
        {
            if (_profileChanged == value)
            {
                return;
            }
            _profileChanged = value;
            if (ProfileChangedLabel is not null)
            {
                ProfileChangedLabel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProfileChanged)));
            if (value)
            {
                Status = $"{Status} · Connection changed; reconnect to apply";
            }
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value)
            {
                return;
            }

            _status = value;
            UpdateAutomationName();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
