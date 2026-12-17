using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;

namespace RDCM;

public partial class TemplateEditorDialog : Window
{
    private readonly IReadOnlyList<ConnectionTemplate> _existing;
    private readonly Guid _id;
    private readonly string _usernameHelp;
    private readonly string _tagsHelp;
    internal Func<TemplateEditorDialog, ConnectionTemplate, bool>? Persist { get; init; }
    public ConnectionTemplate? Result { get; private set; }

    public TemplateEditorDialog(string title, IReadOnlyList<ConnectionTemplate> existing, ConnectionTemplate? seed = null)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        Title = title;
        _existing = existing;
        _id = seed?.Id ?? Guid.NewGuid();
        TemplateNameBox.Text = seed?.Name ?? "";
        TemplatePortBox.Text = (seed?.Port ?? 3389).ToString(CultureInfo.InvariantCulture);
        TemplateGroupBox.Text = seed?.Group ?? "General";
        TemplateUsernameBox.Text = seed?.Username ?? "";
        TemplateTagsBox.Text = seed?.Tags is { } tags ? string.Join(", ", tags) : "";
        TemplateEnvironmentBox.ItemsSource = ProfileEnvironment.Choices;
        TemplateEnvironmentBox.SelectedItem = ProfileEnvironment.ToChoice(seed?.Environment);
        SetResourcePreferences(seed?.LocalResources ?? RdpLocalResources.Defaults);
        SetDisplayPreferences(seed?.Display);
        TemplateResourcesExpander.IsExpanded = seed?.LocalResources is not null;
        TemplateDisplayExpander.IsExpanded = seed?.Display is not null;
        _usernameHelp = AutomationProperties.GetHelpText(TemplateUsernameBox);
        _tagsHelp = AutomationProperties.GetHelpText(TemplateTagsBox);
        Loaded += (_, _) => { TemplateNameBox.Focus(); TemplateNameBox.SelectAll(); };
    }

    private void SetResourcePreferences(RdpLocalResources preferences)
    {
        var choices = Enum.GetValues<RedirectionPreference>();
        foreach (var (box, selection) in new[]
        {
            (TemplateClipboardBox, preferences.Clipboard), (TemplateDrivesBox, preferences.Drives),
            (TemplatePrintersBox, preferences.Printers), (TemplateMicrophoneBox, preferences.Microphone)
        })
        {
            box.ItemsSource = choices;
            box.SelectedItem = selection;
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

    private static RedirectionPreference ReadPreference(ComboBox box) =>
        box.SelectedItem is RedirectionPreference choice ? choice : (RedirectionPreference)(-1);

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        foreach (var input in new Control[] { TemplateNameBox, TemplatePortBox, TemplateGroupBox, TemplateUsernameBox, TemplateTagsBox,
                     TemplateEnvironmentBox, TemplateClipboardBox, TemplateResolutionBox })
        {
            UiAssist.SetHasError(input, false);
            AutomationProperties.SetHelpText(input, "");
        }
        AutomationProperties.SetHelpText(TemplateUsernameBox, _usernameHelp);
        AutomationProperties.SetHelpText(TemplateTagsBox, _tagsHelp);
        var port = int.TryParse(TemplatePortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var draft = new ConnectionTemplate(_id, TemplateNameBox.Text, port, TemplateGroupBox.Text)
        {
            Username = TemplateUsernameBox.Text,
            Tags = BulkEditDialog.SplitTags(TemplateTagsBox.Text),
            LocalResources = new RdpLocalResources
            {
                Clipboard = ReadPreference(TemplateClipboardBox),
                Drives = ReadPreference(TemplateDrivesBox),
                Printers = ReadPreference(TemplatePrintersBox),
                Microphone = ReadPreference(TemplateMicrophoneBox)
            },
            Display = ProfileDisplay.From(
                TemplateResolutionBox.SelectedItem as RemoteResolution ?? RemoteDisplayOptions.Resolutions[0],
                TemplateScaleBox.SelectedItem as RemoteScale ?? RemoteDisplayOptions.Scales[0],
                TemplateFullScreenBox.IsChecked == true,
                (TemplateWindowsKeysBox.SelectedItem as WindowsKeyChoice)?.Target ?? WindowsKeyTarget.FullScreen,
                (TemplateMonitorsBox.SelectedItem as MonitorChoice)?.Monitors ?? FullScreenMonitors.Current),
            Environment = ProfileEnvironment.FromChoice(TemplateEnvironmentBox.SelectedItem)
        };
        var issue = ConnectionTemplate.Validate(draft);
        draft = draft with { Name = draft.Name.Trim(), Group = draft.Group.Trim() };
        if (issue is null && _existing.Any(template => template.Id != draft.Id &&
            string.Equals(template.Name, draft.Name, StringComparison.OrdinalIgnoreCase)))
        {
            issue = new("name", "A template with this name already exists.");
        }
        if (issue is not null)
        {
            Control input = issue.Field switch
            {
                "port" => TemplatePortBox,
                "group" => TemplateGroupBox,
                "username" => TemplateUsernameBox,
                "tags" => TemplateTagsBox,
                "resources" => TemplateClipboardBox,
                "display" => TemplateResolutionBox,
                "environment" => TemplateEnvironmentBox,
                _ => TemplateNameBox
            };
            if (issue.Field == "resources") TemplateResourcesExpander.IsExpanded = true;
            if (issue.Field == "display") TemplateDisplayExpander.IsExpanded = true;
            TemplateErrorText.Text = issue.Message;
            UiAssist.SetHasError(input, true);
            AutomationProperties.SetHelpText(input, issue.Message);
            input.Focus();
            UIElementAutomationPeer.FromElement(TemplateErrorText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }
        if (Persist is not null && !Persist(this, draft)) return;
        Result = draft;
        DialogResult = true;
    }
}
