using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace RDCM;

public partial class ProfileDialog : Window
{
    private readonly IReadOnlyCollection<ConnectionProfile> _existingProfiles;
    private readonly (Control Input, TextBlock Error)[] _fields;
    private readonly PageNavigator _pages;
    private readonly PageItem _gatewayItem, _displayItem, _devicesItem, _advancedItem, _notesItem;
    private readonly IReadOnlyList<ConnectionTemplate> _templates;
    private readonly string _newName = "New connection";
    private string _initialValues = "";

    /// <summary>I1: a new connection is named after its computer until a name is typed; clearing the name turns that back on.</summary>
    private bool _nameFollowsComputer;
    private bool _fillingName;

    public ConnectionProfile Profile { get; private set; } = new();
    public bool ConnectAfterSave { get; private set; }

    /// <summary>False when the session is already open (A22), so saving never starts another one.</summary>
    private bool _connectOffered = true;

    /// <summary>The saved profile chosen with Open it; set only when this form closed without saving.</summary>
    public ConnectionProfile? OpenRequested { get; private set; }
    private ConnectionProfile? _duplicate;

    /// <param name="profile">The profile to edit, or the template for a duplicate; null for a new profile.</param>
    /// <param name="duplicate">Creates a new profile prefilled from <paramref name="profile"/>.</param>
    public ProfileDialog(
        ConnectionProfile? profile = null,
        IReadOnlyCollection<ConnectionProfile>? existingProfiles = null,
        bool duplicate = false,
        IReadOnlyList<ConnectionTemplate>? templates = null)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        _existingProfiles = existingProfiles ?? [];
        _fields =
        [
            (NameBox, NameError), (HostBox, HostError), (PortBox, PortError),
            (UsernameBox, UsernameError), (GroupBox, GroupError), (NotesBox, NotesError), (GatewayBox, GatewayError),
            (ReconnectAttemptsBox, ReconnectAttemptsError), (WakeMacBox, WakeMacError), (WakeBroadcastBox, WakeBroadcastError)
        ];
        _pages = new PageNavigator(this, PageList, PageScroller, ConnectionPage, GatewayPage, DisplayPage, DevicesPage, AdvancedPage, NotesPage);
        (_gatewayItem, _displayItem, _devicesItem, _advancedItem, _notesItem) = (_pages.Pages[1], _pages.Pages[2], _pages.Pages[3], _pages.Pages[4], _pages.Pages[5]);
        _templates = templates ?? [];

        GroupBox.ItemsSource = GroupsOf(_existingProfiles);
        GroupBox.Text = "General";
        TagsField.Input.ItemsSource = ProfileTags.Catalog(_existingProfiles);

        if (profile is not null)
        {
            if (duplicate)
            {
                Title = "Duplicate connection";
                SubheadingText.Text = "Creates a new connection. The original isn't changed.";
            }
            else
            {
                Title = "Edit connection";
                SubheadingText.Text = "Changes apply to new sessions. Open sessions keep their settings until reconnected.";
            }
            Profile = new ConnectionProfile
            {
                Id = duplicate ? Guid.NewGuid() : profile.Id,
                Name = duplicate ? ProfileValidation.CopyName(profile.Name, _existingProfiles) : profile.Name,
                Host = profile.Host,
                Port = profile.Port,
                Username = profile.Username,
                Group = profile.Group,
                Notes = profile.Notes,
                LocalResources = profile.LocalResources,
                Tags = profile.Tags,
                Display = profile.Display,
                Environment = profile.Environment,
                AdminSession = profile.AdminSession,
                Gateway = profile.Gateway,
                ReconnectAttempts = profile.ReconnectAttempts,
                WakeOnLan = profile.WakeOnLan
            };
            NameBox.Text = Profile.Name;
            HostBox.Text = Profile.Host;
            PortBox.Text = Profile.Port.ToString();
            UsernameBox.Text = Profile.Username;
            GroupBox.Text = Profile.Group;
            NotesBox.Text = Profile.Notes;
            foreach (var tag in Profile.Tags ?? []) TagsField.Tags.Add(tag);
        }
        else
        {
            if (_templates.Count > 0) TemplatePanel.Visibility = Visibility.Visible;
            _nameFollowsComputer = true;
            HostBox.TextChanged += (_, _) => NameAfterComputer();
            NameBox.TextChanged += (_, _) => { if (!_fillingName) _nameFollowsComputer = string.IsNullOrWhiteSpace(NameBox.Text); };
            // Not while the box is being emptied: a name typed in its place would land behind the computer's.
            NameBox.LostFocus += (_, _) => NameAfterComputer();
            // What is typed next takes the filled name's place.
            NameBox.GotFocus += (_, _) => { if (_nameFollowsComputer) NameBox.SelectAll(); };
            NameBox.PreviewMouseLeftButtonDown += (_, e) =>
            {
                // The first click only gives it the keyboard; otherwise it would take the selection away again.
                if (_nameFollowsComputer && !NameBox.IsKeyboardFocusWithin && NameBox.Focus()) e.Handled = true;
            };
            AutomationProperties.SetHelpText(NameBox, "The computer's name until you type another.");
        }

        SetResourcePreferences(Profile.LocalResources ?? RdpLocalResources.Defaults);
        SetDisplayPreferences(Profile.Display);
        EnvironmentBox.ItemsSource = ProfileEnvironment.Choices;
        EnvironmentBox.SelectedItem = ProfileEnvironment.ToChoice(Profile.Environment);
        AdminSessionBox.IsChecked = Profile.AdminSession;
        // B13: a new gateway shares its sign-in with the computer, as mstsc does by default.
        GatewayBox.Text = Profile.Gateway?.Address ?? "";
        GatewayBypassBox.IsChecked = Profile.Gateway?.BypassForLocalAddresses ?? false;
        GatewayShareBox.IsChecked = Profile.Gateway?.UseGatewaySignInForComputer ?? true;
        ReconnectAttemptsBox.Text = Profile.ReconnectAttempts?.ToString(CultureInfo.InvariantCulture) ?? "";
        // A13: the broadcast field is empty for 255.255.255.255 on port 9.
        WakeMacBox.Text = Profile.WakeOnLan?.MacAddress ?? "";
        WakeBroadcastBox.Text = Profile.WakeOnLan?.Destination ?? "";
        foreach (var (input, error) in _fields)
        {
            input.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
            {
                ClearError(input, error);
                UpdatePages();
            }));
        }
        TagsField.Input.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => UpdatePages()));
        TagsField.Changed += (_, _) => UpdatePages();
        foreach (var box in new[] { HostBox, PortBox, UsernameBox })
        {
            box.TextChanged += (_, _) => UpdateDuplicateWarning();
        }
        UpdateDuplicateWarning(announce: false);
        WakeBroadcastBox.LostFocus += (_, _) => UpdatePages();
        NameBox.TextChanged += (_, _) => UpdateHeader();
        HostBox.TextChanged += (_, _) => UpdateHeader();
        PortBox.TextChanged += (_, _) => UpdateHeader();
        EnvironmentBox.SelectionChanged += (_, _) => { ClearError(EnvironmentBox, EnvironmentError); UpdateHeader(); UpdatePages(); };
        foreach (var choice in new Selector[]
                 {
                     DisplayResolution, DisplayScale, DisplayWindowsKeys, DisplayMonitors,
                     ClipboardPreference, DrivePreference, PrinterPreference, MicrophonePreference
                 })
        {
            choice.SelectionChanged += (_, _) =>
            {
                ResourcesError.Text = "";
                UpdatePages();
            };
        }
        DisplayStartFullScreen.Click += (_, _) => UpdatePages();
        AdminSessionBox.Click += (_, _) => UpdatePages();
        UpdateHeader();
        UpdatePages();
        PreviewKeyDown += ProfileDialog_PreviewKeyDown;
        Closing += ProfileDialog_Closing;
        Loaded += (_, _) =>
        {
            _initialValues = CurrentValues();
            // A new connection starts with its computer; an existing one, or a copy of one, with its name.
            var first = Profile.Host.Length == 0 ? HostBox : NameBox;
            first.Focus();
            first.SelectAll();
        };
    }

    private void NameAfterComputer()
    {
        if (!_nameFollowsComputer) return;
        _fillingName = true;
        NameBox.Text = HostBox.Text.Trim();
        _fillingName = false;
    }

    // Uses the import review's identity (ProfileIdentity): same computer, port and username as another saved profile.
    // It only warns; saving a second profile for the same server stays possible.
    private void UpdateDuplicateWarning(bool announce = true)
    {
        ConnectionProfile? match = null;
        var host = HostBox.Text.Trim();
        if (ConnectionProfile.IsValidHost(host) &&
            int.TryParse(PortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535)
        {
            var candidate = new ConnectionProfile { Id = Profile.Id, Host = host, Port = port, Username = UsernameBox.Text.Trim() };
            match = ProfileIdentity.Find(candidate, _existingProfiles) is { Kind: DuplicateKind.Exact } found ? found.Existing : null;
        }
        if (ReferenceEquals(match, _duplicate) && (match is null) == (DuplicateWarning.Visibility != Visibility.Visible)) return;
        _duplicate = match;
        DuplicateWarning.Visibility = match is null ? Visibility.Collapsed : Visibility.Visible;
        DuplicateText.Text = match is null ? "" : $"Already saved as “{match.Name}”, with the same computer, port and username.";
        AutomationProperties.SetName(OpenDuplicateButton, match is null ? "Open it" : $"Open it: edit the saved connection {match.Name}");
        AutomationProperties.SetHelpText(OpenDuplicateButton,
            "Closes this form and opens the saved connection in the editor. Unsaved changes here are confirmed first.");
        if (announce && match is not null)
            UIElementAutomationPeer.CreatePeerForElement(DuplicateText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void OpenDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (_duplicate is not { } existing) return;
        OpenRequested = existing;
        // Closing asks before discarding unsaved edits; Keep editing leaves this form open and opens nothing.
        Close();
        if (IsVisible) OpenRequested = null;
    }

    /// <summary>The header follows the fields, so it always names the connection being edited.</summary>
    private void UpdateHeader()
    {
        var name = NameBox.Text.Trim();
        var host = HostBox.Text.Trim();
        var port = PortBox.Text.Trim();
        HeadingText.Text = name.Length > 0 ? name : _newName;
        AddressText.Text = host.Length == 0 ? "Enter a computer to connect to"
            : int.TryParse(port, out var number) ? ConnectionProfile.FormatAddress(host, number) : host;
        var environment = ProfileEnvironment.FromChoice(EnvironmentBox.SelectedItem);
        HeaderEnvironment.Environment = environment;
        EnvironmentHint.Text = ProfileEnvironment.IsProduction(environment)
            ? "RDPlex can ask before it connects to a Production computer."
            : environment is null ? "An optional label for the connection and its tabs." : "The label shows on the connection and its tabs.";
    }

    /// <summary>The groups in use, each once, for a field that offers them.</summary>
    internal static List<string> GroupsOf(IEnumerable<ConnectionProfile> connections) => connections
        .Select(connection => connection.Group?.Trim())
        .OfType<string>()
        .Where(group => group.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>A page is marked when it has settings other than the defaults, or a field to correct.</summary>
    private void UpdatePages()
    {
        // Without a gateway or a MAC address the rest of these has nothing to act on. It keeps what was set.
        GatewayBypassRow.IsEnabled = GatewayShareRow.IsEnabled = _gatewayItem.IsInUse = !string.IsNullOrWhiteSpace(GatewayBox.Text);
        // The box that is being emptied stays on until the user leaves it.
        WakeBroadcastField.IsEnabled = WakeBroadcastBox.IsFocused || new[] { WakeMacBox, WakeBroadcastBox }.Any(box => !string.IsNullOrWhiteSpace(box.Text));
        _displayItem.IsInUse = ReadDisplayPreferences() is not null;
        _devicesItem.IsInUse = ReadResourcePreferences() != RdpLocalResources.Defaults;
        _advancedItem.IsInUse = AdminSessionBox.IsChecked == true ||
            new[] { WakeMacBox, WakeBroadcastBox, ReconnectAttemptsBox }.Any(box => !string.IsNullOrWhiteSpace(box.Text));
        _notesItem.IsInUse = !string.IsNullOrWhiteSpace(NotesBox.Text);
        foreach (var page in _pages.Pages)
        {
            page.HasProblem = _fields.Any(field => field.Error.Text.Length > 0 && _pages.PageOf(field.Input) == page) ||
                page == _pages.Pages[0] && (EnvironmentError.Text.Length > 0 || TagsField.Error.Length > 0) || page == _devicesItem && ResourcesError.Text.Length > 0;
        }
    }

    private void TemplateButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = TemplateButton, Placement = PlacementMode.Bottom };
        foreach (var template in _templates)
        {
            // A text block, so an underscore in the name isn't an access key.
            var item = new System.Windows.Controls.MenuItem { Header = new TextBlock { Text = template.Name } };
            AutomationProperties.SetName(item, template.Name);
            item.Click += (_, _) => UseTemplate(template);
            menu.Items.Add(item);
        }
        TemplateButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    /// <summary>A8: copies the template's values into this new connection. What the template doesn't hold stays as typed.</summary>
    internal void UseTemplate(ConnectionTemplate template)
    {
        PortBox.Text = template.Port.ToString(CultureInfo.InvariantCulture);
        GroupBox.Text = template.Group;
        // A username is the sign-in name only; no credential is copied or stored.
        if (template.Username is { } username) UsernameBox.Text = username;
        if (template.Environment is { } environment) EnvironmentBox.SelectedItem = environment;
        var skipped = new List<string>();
        var copied = 0;
        var existing = 0;
        foreach (var tag in template.Tags ?? [])
        {
            if (TagsField.Tags.Contains(tag, ProfileTags.Comparer)) existing++;
            else if (TagsField.Insert(tag)) copied++;
            // Tags beyond a connection's limit aren't added; the status names them.
            else skipped.Add(tag);
        }
        if (template.LocalResources is { } resources)
        {
            var current = ReadResourcePreferences();
            SetResourcePreferences(new RdpLocalResources
            {
                Clipboard = Pick(resources.Clipboard, current.Clipboard),
                Drives = Pick(resources.Drives, current.Drives),
                Printers = Pick(resources.Printers, current.Printers),
                Microphone = Pick(resources.Microphone, current.Microphone)
            });
        }
        if (template.Display is not null) SetDisplayPreferences(template.Display);
        UpdatePages();
        var summary = $"From {template.Name}: port {template.Port}, group {template.Group}";
        if (template.DescribeExtras(copied, existing) is { Length: > 0 } extras) summary += $", {extras}";
        if (skipped.Count > 0) summary += $". Not added: {string.Join(", ", skipped)}. A connection can have up to {ProfileTags.MaxCount} tags.";
        TemplateStatus.Text = summary;
        UIElementAutomationPeer.CreatePeerForElement(TemplateStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        static RedirectionPreference Pick(RedirectionPreference fromTemplate, RedirectionPreference current) =>
            fromTemplate == RedirectionPreference.Default ? current : fromTemplate;
    }

    private string CurrentValues() => string.Join("\u001F",
        NameBox.Text, HostBox.Text, PortBox.Text, UsernameBox.Text, GroupBox.Text, NotesBox.Text,
        ReadResourcePreferences(), TagsField.Input.Text, string.Join("\u001F", TagsField.Tags), ReadDisplayPreferences(),
        EnvironmentBox.SelectedItem, AdminSessionBox.IsChecked, GatewayBox.Text, GatewayBypassBox.IsChecked, GatewayShareBox.IsChecked,
        ReconnectAttemptsBox.Text, WakeMacBox.Text, WakeBroadcastBox.Text);

    private void SetResourcePreferences(RdpLocalResources preferences)
    {
        var choices = Enum.GetValues<RedirectionPreference>();
        foreach (var (box, selection) in new[]
        {
            (ClipboardPreference, preferences.Clipboard), (DrivePreference, preferences.Drives),
            (PrinterPreference, preferences.Printers), (MicrophonePreference, preferences.Microphone)
        })
        {
            box.ItemsSource = choices;
            box.SelectedItem = selection;
        }
    }

    private RdpLocalResources ReadResourcePreferences() => new()
    {
        Clipboard = ReadPreference(ClipboardPreference),
        Drives = ReadPreference(DrivePreference),
        Printers = ReadPreference(PrinterPreference),
        Microphone = ReadPreference(MicrophonePreference)
    };

    /// <summary>
    /// B2: the toolbar's choices, selected from the saved preferences. A value this version doesn't offer (saved by a
    /// later one) is listed as saved, so saving the form keeps it unless the user picks another.
    /// </summary>
    private void SetDisplayPreferences(ProfileDisplay? display)
    {
        var resolutions = RemoteDisplayOptions.Resolutions.ToList();
        var resolution = RemoteDisplayOptions.ResolutionFor(display);
        if (display is not null && (resolution.Width, resolution.Height) != (display.Width, display.Height))
        {
            resolution = new RemoteResolution(
                string.Create(CultureInfo.CurrentCulture, $"{display.Width} × {display.Height} (saved)"), display.Width, display.Height);
            resolutions.Add(resolution);
        }
        var scales = RemoteDisplayOptions.Scales.ToList();
        var scale = RemoteDisplayOptions.ScaleFor(display);
        if (display is { Scale: not 0 } && scale.Percent != display.Scale)
        {
            scale = new RemoteScale(string.Create(CultureInfo.CurrentCulture, $"{display.Scale}% (saved)"), display.Scale);
            scales.Add(scale);
        }
        DisplayResolution.ItemsSource = resolutions;
        DisplayResolution.SelectedItem = resolution;
        DisplayScale.ItemsSource = scales;
        DisplayScale.SelectedItem = scale;
        DisplayStartFullScreen.IsChecked = display?.StartFullScreen == true;
        (DisplayWindowsKeys.ItemsSource, DisplayWindowsKeys.SelectedItem) = RemoteDisplayOptions.WindowsKeysFor(display);
        (DisplayMonitors.ItemsSource, DisplayMonitors.SelectedItem) = RemoteDisplayOptions.MonitorsFor(display);
    }

    private ProfileDisplay? ReadDisplayPreferences() => ProfileDisplay.From(
        DisplayResolution.SelectedItem as RemoteResolution ?? RemoteDisplayOptions.Resolutions[0],
        DisplayScale.SelectedItem as RemoteScale ?? RemoteDisplayOptions.Scales[0],
        DisplayStartFullScreen.IsChecked == true,
        (DisplayWindowsKeys.SelectedItem as WindowsKeyChoice)?.Target ?? WindowsKeyTarget.FullScreen,
        (DisplayMonitors.SelectedItem as MonitorChoice)?.Monitors ?? FullScreenMonitors.Current);

    private static RedirectionPreference ReadPreference(Selector box) =>
        box.SelectedItem is RedirectionPreference choice ? choice : (RedirectionPreference)(-1);

    /// <summary>Confirms before unsaved edits are thrown away by Cancel, Esc, or the title bar close button.</summary>
    private void ProfileDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (DialogResult == true || !IsLoaded || CurrentValues() == _initialValues)
        {
            return;
        }
        var choice = new ChoiceDialog(
            "Discard changes?",
            "This connection has changes that haven't been saved.",
            [
                new("Discard changes", "Close without saving changes"),
                new("Keep editing", "Return to the connection form", IsDefault: true, IsCancel: true)
            ]) { Owner = this };
        if (choice.ShowDialog() != true || choice.SelectedChoice != 0)
        {
            e.Cancel = true;
        }
    }

    private void ProfileDialog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleEditorKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    /// <summary>
    /// The form's own keys, before the focused field sees them. Ctrl+Enter saves and connects from every field, Notes
    /// included, and is handled here so Notes never adds a line for it; for an open Quick Connect session it only saves (A22).
    /// Plain Enter in Notes is left to the box, which adds a line (A14) instead of pressing the default Save button.
    /// </summary>
    internal bool HandleEditorKey(Key key, ModifierKeys modifiers)
    {
        if (key == Key.Enter && modifiers == ModifierKeys.Control)
        {
            Save(connect: true);
            return true;
        }
        return false;
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save(connect: false);

    private void SaveAndConnect_Click(object sender, RoutedEventArgs e) => Save(connect: true);

    private void Save(bool connect)
    {
        NameAfterComputer();
        var tagsValid = TagsField.Commit();
        ResourcesError.Text = "";
        foreach (var (input, error) in _fields)
        {
            ClearError(input, error);
        }
        ClearError(EnvironmentBox, EnvironmentError);
        var name = ReadEditedText(NameBox.Text, Profile.Name);
        var host = ReadEditedText(HostBox.Text, Profile.Host);
        var group = ReadEditedText(GroupBox.Text, Profile.Group);

        if (group.Length == 0)
        {
            group = "General";
        }
        var port = int.TryParse(PortBox.Text.Trim(), out var parsedPort) ? parsedPort : 0;
        var resources = ReadResourcePreferences();
        // B13: the gateway as typed. One that doesn't parse is reported after the other fields, like the computer name.
        var gatewayValid = ProfileGateway.TryParse(GatewayBox.Text, GatewayBypassBox.IsChecked == true,
            GatewayShareBox.IsChecked == true, out var gateway);
        // B10: empty keeps Remote Desktop's setting; anything but a whole number fails validation like one out of range.
        var reconnectText = ReconnectAttemptsBox.Text.Trim();
        int? reconnectAttempts = reconnectText.Length == 0 ? null
            : reconnectText.Length <= 3 && int.TryParse(reconnectText, NumberStyles.None, CultureInfo.InvariantCulture, out var attempts) ? attempts : -1;
        // A13: likewise Wake-on-LAN; a field that doesn't read is reported after the others.
        var wake = ProfileWakeOnLan.Read(WakeMacBox.Text, WakeBroadcastBox.Text, out var wakeMacError, out var wakeBroadcastError);
        var candidate = new ConnectionProfile
        {
            Id = Profile.Id,
            Name = name,
            Host = host,
            Port = port,
            Username = ReadEditedText(UsernameBox.Text, Profile.Username),
            Group = group,
            // A14: lines typed with Enter (CR LF) are kept as "\n", like loaded notes, so an unedited box is unchanged.
            Notes = ReadEditedText(ConnectionProfile.NormalizeLineBreaks(NotesBox.Text), Profile.Notes),
            LocalResources = resources == RdpLocalResources.Defaults ? null : resources,
            Tags = TagsField.Tags.ToArray(),
            Display = ReadDisplayPreferences(),
            Environment = ProfileEnvironment.FromChoice(EnvironmentBox.SelectedItem),
            AdminSession = AdminSessionBox.IsChecked == true,
            Gateway = gateway,
            ReconnectAttempts = reconnectAttempts,
            WakeOnLan = wake
        };
        // Every problem is shown and its page marked; focus goes to the first, in the order of the pages.
        var problems = ProfileValidation.Issues(candidate, _existingProfiles).Select(ProblemFor).ToList();
        if (!gatewayValid) problems.Add((GatewayBox, GatewayError, ProfileGateway.Limits));
        if (wakeMacError is not null) problems.Add((WakeMacBox, WakeMacError, wakeMacError));
        if (wakeBroadcastError is not null) problems.Add((WakeBroadcastBox, WakeBroadcastError, wakeBroadcastError));
        foreach (var (input, error, message) in problems) ShowValidationError(message, input, error);
        // The tag field already says what's wrong, beside the tag.
        if (!tagsValid) problems.Add((TagsField.Input, TagsField.ErrorText, TagsField.Error));
        UpdatePages();
        if (problems.OrderBy(problem => _pages.PageOf(problem.Input) is { } page ? PageList.Items.IndexOf(page) : 0).FirstOrDefault() is { Input: { } first } problem)
        {
            _pages.GoTo(first);
            if (problem.Error != TagsField.ErrorText) UIElementAutomationPeer.CreatePeerForElement(problem.Error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }

        Profile = candidate;
        ConnectAfterSave = connect && _connectOffered;
        DialogResult = true;
    }

    private (Control Input, TextBlock Error, string Message) ProblemFor(ProfileValidationIssue issue)
    {
        var (input, error) = issue.Field switch
        {
            "host" => (HostBox, HostError),
            "port" => (PortBox, PortError),
            "username" => (UsernameBox, UsernameError),
            "group" => (GroupBox, GroupError),
            "notes" => (NotesBox, NotesError),
            "environment" => (EnvironmentBox, EnvironmentError),
            "resources" => (new[] { ClipboardPreference, DrivePreference, PrinterPreference, MicrophonePreference }
                .FirstOrDefault(box => box.SelectedItem is null) ?? ClipboardPreference, ResourcesError),
            "gateway" => (GatewayBox, GatewayError),
            "reconnect" => (ReconnectAttemptsBox, ReconnectAttemptsError),
            "wake" => (WakeMacBox, WakeMacError),
            _ => ((Control)NameBox, NameError)
        };
        return (input, error, issue.Message);
    }

    private static string ReadEditedText(string text, string original) => text == original ? original : text.Trim();

    /// <summary>
    /// A22: the editor for keeping an open Quick Connect session's computer, port and user name as a new connection.
    /// The name starts as the computer; the session is already open, so the form saves without connecting.
    /// </summary>
    public static ProfileDialog ForQuickConnectSession(SessionIdentity session, IReadOnlyCollection<ConnectionProfile> existingProfiles)
    {
        var dialog = new ProfileDialog(
            new ConnectionProfile { Name = session.Host, Host = session.Host, Port = session.Port, Username = session.Username },
            existingProfiles,
            duplicate: true);
        dialog.Title = "Save as connection";
        dialog.SubheadingText.Text = "Saves this Quick Connect session as a connection. The open session isn't changed.";
        dialog.Profile.Name = dialog.NameBox.Text = session.Host;
        dialog.SaveAndConnectButton.Visibility = Visibility.Collapsed;
        dialog.SaveProfileButton.Style = (Style)dialog.FindResource("DialogAccentButton");
        dialog._connectOffered = false;
        const string notesKeys = "Enter starts a new line. Ctrl+Enter saves.";
        dialog.NotesKeysHint.Text = notesKeys;
        AutomationProperties.SetHelpText(dialog.NotesBox, $"Optional. {notesKeys}");
        return dialog;
    }

    private static void ClearError(Control control, TextBlock errorText)
    {
        if (errorText.Text.Length == 0)
        {
            return;
        }
        errorText.Text = "";
        UiAssist.SetHasError(control, false);
        AutomationProperties.SetHelpText(control, control.Tag as string ?? "");
    }

    private static void ShowValidationError(string message, Control control, TextBlock errorText)
    {
        control.Tag ??= AutomationProperties.GetHelpText(control);
        errorText.Text = message;
        UiAssist.SetHasError(control, true);
        AutomationProperties.SetHelpText(control, message);
    }
}
