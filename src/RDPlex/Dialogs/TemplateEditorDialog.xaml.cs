using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;

namespace RDCM;

public partial class TemplateEditorDialog : Window
{
    /// <summary>What a value that the template leaves alone is called, on every page.</summary>
    private const string NotSet = "Not set";

    private readonly IReadOnlyList<ConnectionTemplate> _existing;
    private readonly Guid _id;
    private readonly string _usernameHelp;
    private readonly PageNavigator _pages;
    internal Func<TemplateEditorDialog, ConnectionTemplate, bool>? Persist { get; init; }
    public ConnectionTemplate? Result { get; private set; }

    /// <param name="connections">The saved connections, whose groups and tags are offered, as in the connection editor.</param>
    public TemplateEditorDialog(string title, IReadOnlyList<ConnectionTemplate> existing, ConnectionTemplate? seed = null,
        IReadOnlyList<ConnectionProfile>? connections = null)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        Title = title;
        _pages = new PageNavigator(this, PageList, PageScroller, TemplatePage, DisplayPage, DevicesPage);
        _existing = existing;
        _id = seed?.Id ?? Guid.NewGuid();
        TemplateNameBox.Text = seed?.Name ?? "";
        TemplatePortBox.Text = (seed?.Port ?? 3389).ToString(CultureInfo.InvariantCulture);
        TemplateGroupBox.ItemsSource = ProfileDialog.GroupsOf(connections ?? []);
        TemplateGroupBox.Text = seed?.Group ?? "General";
        TemplateTagsField.Input.ItemsSource = ProfileTags.Catalog(connections ?? []);
        TemplateUsernameBox.Text = seed?.Username ?? "";
        foreach (var tag in seed?.Tags ?? []) TemplateTagsField.Tags.Add(tag);
        AutomationProperties.SetName(TemplateTagsField.Input, "Template tags");
        AutomationProperties.SetHelpText(TemplateTagsField.Input, "Type a tag and press Enter. They are added to each connection's own tags. Backspace removes the last one.");
        TemplateEnvironmentBox.ItemsSource = new[] { NotSet }.Concat(ProfileEnvironment.Names).ToArray();
        TemplateEnvironmentBox.SelectedItem = seed?.Environment ?? NotSet;
        SetResourcePreferences(seed?.LocalResources ?? RdpLocalResources.Defaults);
        SetDisplayPreferences(seed?.Display);
        TemplateSetsDisplay.IsChecked = seed?.Display is not null;
        TemplateNameBox.TextChanged += (_, _) => UpdateHeading();
        UpdateHeading();
        foreach (var choice in new Selector[] { TemplateClipboardBox, TemplateDrivesBox, TemplatePrintersBox, TemplateMicrophoneBox })
        {
            choice.SelectionChanged += (_, _) => UpdatePages();
        }
        TemplateSetsDisplay.Checked += (_, _) => UpdatePages();
        TemplateSetsDisplay.Unchecked += (_, _) => UpdatePages();
        UpdatePages();
        _usernameHelp = AutomationProperties.GetHelpText(TemplateUsernameBox);
        Loaded += (_, _) => { TemplateNameBox.Focus(); TemplateNameBox.SelectAll(); };
    }

    private void UpdateHeading() => TemplateHeading.Text = TemplateNameBox.Text.Trim() is { Length: > 0 } name ? name : Title;

    private void UpdatePages()
    {
        _pages.Pages[1].IsInUse = TemplateSetsDisplay.IsChecked == true;
        _pages.Pages[2].IsInUse = ReadResources() != RdpLocalResources.Defaults;
    }

    private RdpLocalResources ReadResources() => new()
    {
        Clipboard = ReadPreference(TemplateClipboardBox),
        Drives = ReadPreference(TemplateDrivesBox),
        Printers = ReadPreference(TemplatePrintersBox),
        Microphone = ReadPreference(TemplateMicrophoneBox)
    };

    /// <summary>All five display settings, or null when the template leaves them alone or they are all the standard ones.</summary>
    private ProfileDisplay? ReadDisplay() => TemplateSetsDisplay.IsChecked != true ? null : ProfileDisplay.From(
        TemplateResolutionBox.SelectedItem as RemoteResolution ?? RemoteDisplayOptions.Resolutions[0],
        TemplateScaleBox.SelectedItem as RemoteScale ?? RemoteDisplayOptions.Scales[0],
        TemplateFullScreenBox.IsChecked == true,
        (TemplateWindowsKeysBox.SelectedItem as WindowsKeyChoice)?.Target ?? WindowsKeyTarget.FullScreen,
        (TemplateMonitorsBox.SelectedItem as MonitorChoice)?.Monitors ?? FullScreenMonitors.Current);

    private void SetResourcePreferences(RdpLocalResources preferences)
    {
        BulkResourceChoice[] choices = [new(RedirectionPreference.Default, NotSet), new(RedirectionPreference.Allow, "Allow"), new(RedirectionPreference.Block, "Block")];
        foreach (var (box, selection) in new[]
        {
            (TemplateClipboardBox, preferences.Clipboard), (TemplateDrivesBox, preferences.Drives),
            (TemplatePrintersBox, preferences.Printers), (TemplateMicrophoneBox, preferences.Microphone)
        })
        {
            box.ItemsSource = choices;
            box.SelectedItem = choices.FirstOrDefault(choice => choice.Value == selection);
        }
    }

    /// <summary>
    /// The display choices for new tabs. A value this version doesn't offer (saved by a later one) is listed as saved,
    /// so saving the template unchanged keeps it, as the profile editor does.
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
        TemplateResolutionBox.ItemsSource = resolutions;
        TemplateResolutionBox.SelectedItem = resolution;
        TemplateScaleBox.ItemsSource = scales;
        TemplateScaleBox.SelectedItem = scale;
        TemplateFullScreenBox.IsChecked = display?.StartFullScreen == true;
        (TemplateWindowsKeysBox.ItemsSource, TemplateWindowsKeysBox.SelectedItem) = RemoteDisplayOptions.WindowsKeysFor(display);
        (TemplateMonitorsBox.ItemsSource, TemplateMonitorsBox.SelectedItem) = RemoteDisplayOptions.MonitorsFor(display);
    }

    private static RedirectionPreference ReadPreference(Selector box) =>
        box.SelectedItem is BulkResourceChoice { Value: { } choice } ? choice : (RedirectionPreference)(-1);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        foreach (var input in new Control[] { TemplateNameBox, TemplatePortBox, TemplateGroupBox, TemplateUsernameBox,
                     TemplateEnvironmentBox, TemplateClipboardBox, TemplateResolutionBox })
        {
            UiAssist.SetHasError(input, false);
            AutomationProperties.SetHelpText(input, "");
        }
        AutomationProperties.SetHelpText(TemplateUsernameBox, _usernameHelp);
        TemplateErrorText.Text = "";
        foreach (var page in _pages.Pages) page.HasProblem = false;
        if (!TemplateTagsField.Commit())
        {
            if (_pages.PageOf(TemplateTagsField) is { } tagsPage) tagsPage.HasProblem = true;
            _pages.GoTo(TemplateTagsField.Input);
            return;
        }
        var port = int.TryParse(TemplatePortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var draft = new ConnectionTemplate(_id, TemplateNameBox.Text, port, TemplateGroupBox.Text)
        {
            Username = TemplateUsernameBox.Text,
            Tags = TemplateTagsField.Tags.ToArray(),
            LocalResources = ReadResources(),
            Display = ReadDisplay(),
            Environment = TemplateEnvironmentBox.SelectedItem is string name && name != NotSet ? name : null
        };
        var issue = ConnectionTemplate.Validate(draft);
        draft = draft with { Name = draft.Name.Trim(), Group = draft.Group.Trim() };
        if (issue is null && _existing.Any(template => template.Id != draft.Id &&
            string.Equals(template.Name, draft.Name, StringComparison.OrdinalIgnoreCase)))
        {
            issue = new("name", "A template with this name already exists.");
        }
        // A template can't hold the standard display settings: they would be read as no settings at all.
        if (issue is null && TemplateSetsDisplay.IsChecked == true && draft.Display is null)
        {
            issue = new("display", "Change at least one display setting, or turn off Set display settings.");
        }
        if (issue is not null)
        {
            Control input = issue.Field switch
            {
                "port" => TemplatePortBox,
                "group" => TemplateGroupBox,
                "username" => TemplateUsernameBox,
                "tags" => TemplateTagsField.Input,
                "resources" => TemplateClipboardBox,
                "display" => TemplateResolutionBox,
                "environment" => TemplateEnvironmentBox,
                _ => TemplateNameBox
            };
            if (_pages.PageOf(input) is { } page) page.HasProblem = true;
            TemplateErrorText.Text = issue.Message;
            UiAssist.SetHasError(input, true);
            AutomationProperties.SetHelpText(input, issue.Message);
            _pages.GoTo(input);
            UIElementAutomationPeer.FromElement(TemplateErrorText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }
        if (Persist is not null && !Persist(this, draft)) return;
        Result = draft;
        DialogResult = true;
    }
}
