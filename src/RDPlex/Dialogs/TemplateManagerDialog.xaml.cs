using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

public partial class TemplateManagerDialog : Window
{
    private readonly TemplateStore _store;
    private IReadOnlyList<ConnectionTemplate> _templates;
    private ConnectionTemplate? Selected => TemplatesList.SelectedItem as ConnectionTemplate;
    private readonly int _selectedConnections;
    private readonly IReadOnlyList<ConnectionProfile> _connections;

    /// <summary>A8: the template chosen with Apply to selected; the owner reviews it before anything changes.</summary>
    public ConnectionTemplate? ApplyRequested { get; private set; }

    /// <param name="selectedConnections">The names of the connections selected in the main window; with any, Apply to selected is offered.</param>
    /// <param name="connections">The saved connections, whose groups and tags the editor offers.</param>
    public TemplateManagerDialog(TemplateStore store, IReadOnlyList<ConnectionTemplate> templates, IReadOnlyList<string>? selectedConnections = null,
        IReadOnlyList<ConnectionProfile>? connections = null)
    {
        _connections = connections ?? [];
        _store = store;
        _templates = templates;
        _selectedConnections = selectedConnections?.Count ?? 0;
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        ApplyTemplateButton.Visibility = _selectedConnections > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (selectedConnections is { Count: > 0 })
        {
            ApplyTarget.Text = $"Selected: {ChosenConnections.Describe(selectedConnections)}";
            ApplyTarget.ToolTip = ChosenConnections.List(selectedConnections);
        }
        UpdateList();
        Loaded += (_, _) =>
        {
            if (_templates.Count == 0) NewTemplateButton.Focus();
            else TemplatesList.Focus();
        };
    }

    private void New_Click(object sender, RoutedEventArgs e) => Edit("New template", null);

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } template)
        {
            Edit("Edit template", template);
        }
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } template)
        {
            return;
        }
        var name = template.Name.Length > 60 ? template.Name[..60] : template.Name;
        Edit("Duplicate template", template with
        {
            Id = Guid.NewGuid(),
            Name = ProfileValidation.CopyName(name, _templates.Select(item => item.Name))
        });
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedConnections == 0 || Selected is not { } template) return;
        ApplyRequested = template;
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } template)
        {
            return;
        }
        var confirmation = new ChoiceDialog("Delete template", $"Delete “{template.Name}”? Saved connections keep their copied settings.",
            [new("Delete template", "Delete the selected template"), new("Cancel", "Keep the selected template", true, true)])
        { Owner = this };
        if (confirmation.ShowDialog() == true && confirmation.SelectedChoice == 0)
        {
            Save(_templates.Where(item => item.Id != template.Id).ToArray(), null);
        }
    }

    private void Edit(string title, ConnectionTemplate? seed)
    {
        var dialog = new TemplateEditorDialog(title, _templates, seed, _connections)
        {
            Owner = this,
            Persist = (editor, item) => TrySave(
                _templates.Where(template => template.Id != item.Id).Append(item).ToArray(), item.Id, editor)
        };
        if (dialog.ShowDialog() == true) FocusSelection();
    }

    private void Save(IReadOnlyList<ConnectionTemplate> templates, Guid? selection)
    {
        if (TrySave(templates, selection, this)) FocusSelection();
    }

    private bool TrySave(IReadOnlyList<ConnectionTemplate> templates, Guid? selection, Window owner)
    {
        try { _store.Save(templates); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                                            or NotSupportedException or TemplateSourceChangedException)
        {
            ChoiceDialog.ShowMessage(owner, "Templates could not be saved", TemplateError(exception), ChoiceDialogKind.Warning);
            return false;
        }
        if (_store.PreservedNewerDataPath is { } kept)
            ChoiceDialog.ShowMessage(owner, "Previous template backup kept",
                "RDPlex kept a backup with newer details unchanged in the same folder.",
                ChoiceDialogKind.Information, $"Kept file: {kept}");
        _templates = templates.OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        UpdateList(selection);
        return true;
    }

    private void FocusSelection()
    {
        if (Selected is { } selected)
        {
            TemplatesList.ScrollIntoView(selected);
            TemplatesList.Focus();
        }
        else
        {
            NewTemplateButton.Focus();
        }
    }

    internal static string TemplateError(Exception exception) =>
        exception is InvalidDataException or NotSupportedException or TemplateSourceChangedException ? exception.Message
            : "Check access to the local templates file and try again.";

    private void UpdateList(Guid? selection = null)
    {
        TemplatesList.ItemsSource = _templates;
        if (selection is not null)
        {
            TemplatesList.SelectedItem = _templates.FirstOrDefault(template => template.Id == selection);
        }
        else
        {
            TemplatesList.SelectedIndex = _templates.Count > 0 ? 0 : -1;
        }
        NewTemplateButton.IsEnabled = _templates.Count < TemplateStore.MaxTemplates;
        UpdateButtons();
        TemplateListStatus.Text = _store.RecoveredFromBackup ? "Templates were recovered from the backup."
            : _templates.Count == 0 ? "No templates yet."
            : $"{_templates.Count} {(_templates.Count == 1 ? "template" : "templates")}";
        UIElementAutomationPeer.FromElement(TemplateListStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        EditTemplateButton.IsEnabled = DeleteTemplateButton.IsEnabled = Selected is not null;
        DuplicateTemplateButton.IsEnabled = Selected is not null && _templates.Count < TemplateStore.MaxTemplates;
        ApplyTemplateButton.IsEnabled = _selectedConnections > 0 && Selected is not null;
        AutomationProperties.SetName(ApplyTemplateButton, Selected is { } template
            ? $"Apply {template.Name} to {_selectedConnections} selected {(_selectedConnections == 1 ? "connection" : "connections")}"
            : "Apply the selected template to the selected connections");
        ApplyTemplateButton.Content = $"Apply to {_selectedConnections} {(_selectedConnections == 1 ? "connection" : "connections")}";
        TemplateDetails.Visibility = Selected is null ? Visibility.Collapsed : Visibility.Visible;
        TemplateDetailsName.Text = Selected?.Name;
        TemplateDetailsName.ToolTip = Selected?.Name;
        TemplateRows.ItemsSource = Selected is { } shown ? Describe(shown) : null;
    }

    /// <summary>Every value the template copies. What it leaves alone isn't listed, so the list is what will change.</summary>
    private static DetailRow[] Describe(ConnectionTemplate template)
    {
        var rows = new List<DetailRow> { new("Group", GroupPath.Shown(template.Group)), new("Port", template.Port.ToString()) };
        void Add(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value)) rows.Add(new(label, value));
        }
        if (!string.IsNullOrEmpty(template.Environment)) rows.Add(new("Environment", template.Environment, template.Environment));
        Add("Username", template.Username);
        Add("Tags", string.Join(", ", template.Tags ?? []));
        if (template.Display is { } display)
        {
            Add("Resolution", display.Width == 0 ? "Fit to tab" : $"{display.Width} × {display.Height}");
            Add("Scaling", $"{(display.Scale == 0 ? ProfileDisplay.DefaultScale : display.Scale)}%");
            Add("Full screen", display.StartFullScreen ? "Starts in full screen" : null);
        }
        foreach (var resource in ProfileSelection.BulkResources)
        {
            if (template.LocalResources?.GetPreference(resource) is { } preference and not RedirectionPreference.Default)
                Add(resource == RdpResource.Drives ? "Local drives" : resource.ToString(), preference.ToString());
        }
        return [.. rows];
    }
}
