using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace RDCM;

public partial class TemplateEditorDialog : Window
{
    private readonly IReadOnlyList<ConnectionTemplate> _existing;
    private readonly Guid _id;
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
        Loaded += (_, _) => { TemplateNameBox.Focus(); TemplateNameBox.SelectAll(); };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        foreach (var input in new[] { TemplateNameBox, TemplatePortBox, TemplateGroupBox })
        {
            UiAssist.SetHasError(input, false);
            AutomationProperties.SetHelpText(input, "");
        }
        var port = int.TryParse(TemplatePortBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var draft = new ConnectionTemplate(_id, TemplateNameBox.Text, port, TemplateGroupBox.Text);
        var issue = ConnectionTemplate.Validate(draft);
        draft = draft with { Name = draft.Name.Trim(), Group = draft.Group.Trim() };
        if (issue is null && _existing.Any(template => template.Id != draft.Id &&
            string.Equals(template.Name, draft.Name, StringComparison.OrdinalIgnoreCase)))
        {
            issue = new("name", "A template with this name already exists.");
        }
        if (issue is not null)
        {
            var input = issue.Field switch
            {
                "port" => TemplatePortBox,
                "group" => TemplateGroupBox,
                _ => TemplateNameBox
            };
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
