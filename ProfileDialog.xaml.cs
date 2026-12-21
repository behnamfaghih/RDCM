using System.Globalization;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Control = System.Windows.Controls.Control;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace RDCM;

public partial class ProfileDialog : Window
{
    private readonly IReadOnlyCollection<ConnectionProfile> _existingProfiles;
    private readonly (Control Input, TextBlock Error)[] _fields;
    private string _initialValues = "";
    private ConnectionTemplate? _copiedTemplate;
    private int _copiedTemplateTags;
    private int _existingTemplateTags;
    private readonly ObservableCollection<string> _assignedTags = [];

    // C3: each entry of SectionList, in order: the section (a panel starting with its heading, or an expander that is its
    // own heading) and the field that going to the section focuses.
    private readonly (FrameworkElement Section, Control Target)[] _sections;
    private bool _followingFocus;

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
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        _existingProfiles = existingProfiles ?? [];
        _fields =
        [
            (NameBox, NameError), (HostBox, HostError), (PortBox, PortError),
            (UsernameBox, UsernameError), (GroupBox, GroupError), (NotesBox, NotesError), (GatewayBox, GatewayError),
            (ReconnectAttemptsBox, ReconnectAttemptsError), (WakeMacBox, WakeMacError), (WakeBroadcastBox, WakeBroadcastError)
        ];
        _sections =
        [
            (GeneralSection, NameBox), (SignInSection, UsernameBox), (GatewayExpander, GatewayBox), (WakeExpander, WakeMacBox),
            (DisplayExpander, DisplayResolution), (LocalResourcesExpander, ClipboardPreference), (NotesSection, NotesBox)
        ];
        SectionList.SelectedIndex = 0;
        SectionsPanel.GotKeyboardFocus += SectionsPanel_GotKeyboardFocus;

        GroupBox.ItemsSource = _existingProfiles
            .Select(existing => existing.Group?.Trim())
            .Where(group => !string.IsNullOrEmpty(group))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        GroupBox.Text = "General";
        TagBox.ItemsSource = ProfileTags.Catalog(_existingProfiles);
        AssignedTags.ItemsSource = _assignedTags;

        if (profile is not null)
        {
            if (duplicate)
            {
                Title = "Duplicate connection";
                HeadingText.Text = "Duplicate connection";
                SubheadingText.Text = "Creates a new connection with these settings. The original connection isn't changed.";
            }
            else
            {
                Title = "Edit connection";
                HeadingText.Text = "Edit connection";
                SubheadingText.Text = "Changes apply to new sessions. Open sessions keep their current endpoint until reconnected.";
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
            foreach (var tag in Profile.Tags ?? []) _assignedTags.Add(tag);
        }
        else if (templates is { Count: > 0 })
        {
            TemplatePanel.Visibility = Visibility.Visible;
            ProfileTemplateBox.ItemsSource = templates;
            PortBox.TextChanged += (_, _) => UpdateTemplatePreview();
            GroupBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
                Dispatcher.BeginInvoke(UpdateTemplatePreview, System.Windows.Threading.DispatcherPriority.DataBind)));
            UpdateTemplatePreview();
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
        GatewayExpander.IsExpanded = Profile.Gateway is not null;
        ReconnectAttemptsBox.Text = Profile.ReconnectAttempts?.ToString(CultureInfo.InvariantCulture) ?? "";
        // A13: the broadcast field is empty for 255.255.255.255 on port 9.
        WakeMacBox.Text = Profile.WakeOnLan?.MacAddress ?? "";
        WakeBroadcastBox.Text = Profile.WakeOnLan?.Destination ?? "";
        WakeExpander.IsExpanded = Profile.WakeOnLan is not null;
        UpdateTagCount(announce: false);
        foreach (var (input, error) in _fields)
        {
            input.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => ClearError(input, error)));
        }
        foreach (var box in new[] { HostBox, PortBox, UsernameBox })
        {
            box.TextChanged += (_, _) => UpdateDuplicateWarning();
        }
        UpdateDuplicateWarning(announce: false);
        PreviewKeyDown += ProfileDialog_PreviewKeyDown;
        Closing += ProfileDialog_Closing;
        Loaded += (_, _) =>
        {
            _initialValues = CurrentValues();
            NameBox.Focus();
            NameBox.SelectAll();
        };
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
        DuplicateText.Text = match is null ? "" : $"Already saved as “{match.Name}” with the same computer, port and username.";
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

    /// <summary>
    /// C3: choosing a section in the list (arrow keys) scrolls it to the top of the form without moving focus, so the
    /// list stays usable; Enter or a click then goes to the section: an expander opens and its first field takes focus.
    /// </summary>
    private void SectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_followingFocus || !IsLoaded || SectionList.SelectedIndex < 0) return;
        ShowSection(SectionList.SelectedIndex);
    }

    private void SectionList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || SectionList.SelectedIndex < 0) return;
        // Enter here goes to the section; it doesn't press the default Save button.
        GoToSection(SectionList.SelectedIndex);
        e.Handled = true;
    }

    private void SectionList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(SectionList, source) is not ListBoxItem item) return;
        // The click selects the row first; go to the section once that has happened.
        Dispatcher.BeginInvoke(() =>
        {
            var index = SectionList.ItemContainerGenerator.IndexFromContainer(item);
            if (index >= 0) GoToSection(index);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void GoToSection(int index)
    {
        var (section, target) = _sections[index];
        if (section is Expander expander) expander.IsExpanded = true;
        UpdateLayout();
        ShowSection(index);
        target.Focus();
    }

    private void ShowSection(int index)
    {
        var (section, _) = _sections[index];
        if (!section.IsVisible) return;
        var top = section.TranslatePoint(new System.Windows.Point(), SectionsPanel).Y + SectionsPanel.Margin.Top;
        EditorScroller.ScrollToVerticalOffset(index == 0 ? 0 : top);
    }

    // Tab, access keys and validation move focus without the list; the list follows so it always names the current section.
    private void SectionsPanel_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is not System.Windows.Media.Visual focused) return;
        var index = Array.FindIndex(_sections, entry => ReferenceEquals(entry.Section, focused) || entry.Section.IsAncestorOf(focused));
        if (index < 0 || index == SectionList.SelectedIndex) return;
        _followingFocus = true;
        try
        {
            SectionList.SelectedIndex = index;
        }
        finally
        {
            _followingFocus = false;
        }
    }

    private void ProfileTemplate_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CopyTemplateButton.IsEnabled = ProfileTemplateBox.SelectedItem is ConnectionTemplate;

    private void CopyTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileTemplateBox.SelectedItem is not ConnectionTemplate template)
        {
            return;
        }
        _copiedTemplate = template;
        PortBox.Text = template.Port.ToString(CultureInfo.InvariantCulture);
        GroupBox.Text = template.Group;
        // A8: the template's other values are copied only when it holds them, so what was typed otherwise stays.
        // A username is the sign-in name only; no credential is copied or stored.
        if (template.Username is { } username) UsernameBox.Text = username;
        if (template.Environment is { } environment) EnvironmentBox.SelectedItem = environment;
        var skipped = new List<string>();
        _copiedTemplateTags = 0;
        _existingTemplateTags = 0;
        foreach (var tag in template.Tags ?? [])
        {
            if (_assignedTags.Any(value => ProfileTags.Comparer.Equals(value, tag)))
            {
                _existingTemplateTags++;
                continue;
            }
            // Tags beyond a connection's limit aren't added; they're named so the preview and tag status can say so.
            if (_assignedTags.Count == ProfileTags.MaxCount)
            {
                skipped.Add(tag);
                continue;
            }
            var index = 0;
            while (index < _assignedTags.Count && ProfileTags.Comparer.Compare(_assignedTags[index], tag) < 0) index++;
            _assignedTags.Insert(index, tag);
            _copiedTemplateTags++;
        }
        if (template.Tags is not null)
        {
            UpdateTagCount(skipped.Count == 0 ? null
                : $"{_assignedTags.Count} tags assigned. Not added from the template: {string.Join(", ", skipped)}. " +
                  $"A connection can have up to {ProfileTags.MaxCount} tags.", announce: false);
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
        UpdateTemplatePreview();

        static RedirectionPreference Pick(RedirectionPreference fromTemplate, RedirectionPreference current) =>
            fromTemplate == RedirectionPreference.Default ? current : fromTemplate;
    }

    private void UpdateTemplatePreview()
    {
        var port = PortBox.Text.Trim();
        var group = string.IsNullOrWhiteSpace(GroupBox.Text) ? "General" : GroupBox.Text.Trim();
        var portSource = port == _copiedTemplate?.Port.ToString(CultureInfo.InvariantCulture) ? "Template"
            : _copiedTemplate is null && port == "3389" ? "Default" : "Profile";
        var groupSource = group == _copiedTemplate?.Group ? "Template"
            : _copiedTemplate is null && group == "General" ? "Default" : "Profile";
        var summary = $"Port {port} · {portSource}{Environment.NewLine}Group {group} · {groupSource}";
        if (_copiedTemplate?.DescribeExtras(_copiedTemplateTags, _existingTemplateTags) is { Length: > 0 } extras) summary += $"{Environment.NewLine}Also copied: {extras}";
        if (ProfileTemplateValues.Text == summary)
        {
            return;
        }
        ProfileTemplateValues.Text = summary;
        UIElementAutomationPeer.FromElement(ProfileTemplateValues)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private string CurrentValues() => string.Join("\u001F",
        NameBox.Text, HostBox.Text, PortBox.Text, UsernameBox.Text, GroupBox.Text, NotesBox.Text,
        ReadResourcePreferences(), TagBox.Text, string.Join("\u001F", _assignedTags), ReadDisplayPreferences(),
        EnvironmentBox.SelectedItem, AdminSessionBox.IsChecked, GatewayBox.Text, GatewayBypassBox.IsChecked, GatewayShareBox.IsChecked,
        ReconnectAttemptsBox.Text, WakeMacBox.Text, WakeBroadcastBox.Text);

    private void AddTag_Click(object sender, RoutedEventArgs e) => AddTag();

    private bool AddTag()
    {
        if (!ProfileTags.TryNormalizeName(TagBox.Text, out var tag))
        {
            UpdateTagCount(ProfileTags.Limits);
            TagBox.Focus();
            return false;
        }
        if (_assignedTags.FirstOrDefault(value => ProfileTags.Comparer.Equals(value, tag)) is { } existing)
        {
            TagBox.SelectedItem = null;
            TagBox.Text = "";
            AssignedTags.SelectedItem = existing;
            UpdateTagCount("This tag is already assigned.");
            TagBox.Focus();
            return true;
        }
        if (_assignedTags.Count == ProfileTags.MaxCount)
        {
            UpdateTagCount(ProfileTags.Limits);
            TagBox.Focus();
            return false;
        }
        var index = 0;
        while (index < _assignedTags.Count && ProfileTags.Comparer.Compare(_assignedTags[index], tag) < 0) index++;
        _assignedTags.Insert(index, tag);
        AssignedTags.SelectedItem = tag;
        TagBox.SelectedItem = null;
        TagBox.Text = "";
        UpdateTagCount();
        TagBox.Focus();
        return true;
    }

    private void RemoveTag_Click(object sender, RoutedEventArgs e) => RemoveTag();

    private void RemoveTag()
    {
        if (AssignedTags.SelectedItem is not string removed) return;
        var index = AssignedTags.SelectedIndex;
        _assignedTags.RemoveAt(index);
        AssignedTags.SelectedIndex = Math.Min(index, _assignedTags.Count - 1);
        if (_assignedTags.Count == 0)
        {
            TagBox.Focus();
            UpdateTagCount($"Removed {removed}. No tags assigned.");
            return;
        }

        var selected = AssignedTags.SelectedItem;
        if (AssignedTags.ItemContainerGenerator.ContainerFromItem(selected) is null)
        {
            AssignedTags.ScrollIntoView(selected);
            AssignedTags.UpdateLayout();
        }
        if (AssignedTags.ItemContainerGenerator.ContainerFromItem(selected) is not ListBoxItem row || !row.Focus())
            AssignedTags.Focus();
        UpdateTagCount($"Removed {removed}.");
    }

    private void AssignedTags_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RemoveTagButton is null) return;
        var tag = AssignedTags.SelectedItem as string;
        AutomationProperties.SetName(RemoveTagButton, tag is null ? "Remove tag" : $"Remove tag {tag}");
        RemoveTagButton.IsEnabled = tag is not null;
    }

    private void AssignedTags_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || Keyboard.Modifiers != ModifierKeys.None) return;
        RemoveTag();
        e.Handled = true;
    }

    private void UpdateTagCount(string? message = null, bool announce = true)
    {
        TagsExpander.Header = _assignedTags.Count == 0 ? "Tags" : $"Tags ({_assignedTags.Count})";
        TagStatus.Text = message ?? (_assignedTags.Count switch
        {
            0 => "No tags assigned.",
            1 => "1 tag assigned.",
            _ => $"{_assignedTags.Count} tags assigned."
        });
        if (announce)
            UIElementAutomationPeer.CreatePeerForElement(TagStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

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

    private static RedirectionPreference ReadPreference(ComboBox box) =>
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
        if (key == Key.Enter && modifiers == ModifierKeys.None && TagBox.IsKeyboardFocusWithin && !TagBox.IsDropDownOpen)
        {
            AddTag();
            return true;
        }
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
        if (!string.IsNullOrWhiteSpace(TagBox.Text) && !AddTag()) return;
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
            Tags = _assignedTags.ToArray(),
            Display = ReadDisplayPreferences(),
            Environment = ProfileEnvironment.FromChoice(EnvironmentBox.SelectedItem),
            AdminSession = AdminSessionBox.IsChecked == true,
            Gateway = gateway,
            ReconnectAttempts = reconnectAttempts,
            WakeOnLan = wake
        };
        var issue = ProfileValidation.Validate(candidate, _existingProfiles);
        if (issue is not null)
        {
            if (issue.Field == "environment")
            {
                ShowValidationError(issue.Message, EnvironmentBox, EnvironmentError);
                return;
            }
            if (issue.Field == "resources")
            {
                LocalResourcesExpander.IsExpanded = true;
                ResourcesError.Text = issue.Message;
                var invalid = new[] { ClipboardPreference, DrivePreference, PrinterPreference, MicrophonePreference }
                    .First(box => box.SelectedItem is null);
                invalid.Focus();
                UIElementAutomationPeer.FromElement(ResourcesError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                return;
            }
            var (control, error) = issue.Field switch
            {
                "host" => _fields[1],
                "port" => _fields[2],
                "username" => _fields[3],
                "group" => _fields[4],
                "notes" => _fields[5],
                "gateway" => _fields[6],
                "reconnect" => _fields[7],
                "wake" => _fields[8],
                _ => _fields[0]
            };
            if (issue.Field == "gateway") GatewayExpander.IsExpanded = true;
            if (issue.Field == "wake") ExpandForError(WakeExpander);
            ShowValidationError(issue.Message, control, error);
            return;
        }
        if (!gatewayValid)
        {
            GatewayExpander.IsExpanded = true;
            ShowValidationError(ProfileGateway.Limits, GatewayBox, GatewayError);
            return;
        }
        if (wakeMacError is not null || wakeBroadcastError is not null)
        {
            ExpandForError(WakeExpander);
            if (wakeMacError is not null) ShowValidationError(wakeMacError, WakeMacBox, WakeMacError);
            else ShowValidationError(wakeBroadcastError!, WakeBroadcastBox, WakeBroadcastError);
            return;
        }

        Profile = candidate;
        ConnectAfterSave = connect && _connectOffered;
        DialogResult = true;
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
        dialog.Title = dialog.HeadingText.Text = "Save as connection";
        dialog.SubheadingText.Text = "Saves this Quick Connect session's computer, port and user name as a new connection. The open session isn't changed.";
        dialog.Profile.Name = dialog.NameBox.Text = session.Host;
        dialog.SaveAndConnectButton.Visibility = Visibility.Collapsed;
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

    // A13: a field in a closed section can take focus only once the section is open and laid out.
    private static void ExpandForError(Expander section)
    {
        section.IsExpanded = true;
        section.UpdateLayout();
    }

    private static void ShowValidationError(string message, Control control, TextBlock errorText)
    {
        control.Tag ??= AutomationProperties.GetHelpText(control);
        errorText.Text = message;
        UiAssist.SetHasError(control, true);
        AutomationProperties.SetHelpText(control, message);
        control.Focus();
    }
}
