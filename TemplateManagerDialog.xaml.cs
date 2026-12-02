using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

public partial class TemplateManagerDialog : Window
{
    private readonly TemplateStore _store;
    private IReadOnlyList<ConnectionTemplate> _templates;
    private ConnectionTemplate? Selected => TemplatesList.SelectedItem as ConnectionTemplate;

    public TemplateManagerDialog(TemplateStore store, IReadOnlyList<ConnectionTemplate> templates)
    {
        _store = store;
        _templates = templates;
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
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

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } template)
        {
            return;
        }
        var confirmation = new ChoiceDialog("Delete template", $"Delete “{template.Name}”? Saved profiles keep their copied settings.",
            [new("Delete template", "Delete the selected template"), new("Cancel", "Keep the selected template", true, true)])
        { Owner = this };
        if (confirmation.ShowDialog() == true && confirmation.SelectedChoice == 0)
        {
            Save(_templates.Where(item => item.Id != template.Id).ToArray(), null);
        }
    }

    private void Edit(string title, ConnectionTemplate? seed)
    {
        var dialog = new TemplateEditorDialog(title, _templates, seed) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } item)
        {
            Save(_templates.Where(template => template.Id != item.Id).Append(item).ToArray(), item.Id);
        }
    }

    private void Save(IReadOnlyList<ConnectionTemplate> templates, Guid? selection)
    {
        try { _store.Save(templates); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            ChoiceDialog.ShowMessage(this, "Templates could not be saved", TemplateError(exception), ChoiceDialogKind.Warning);
            return;
        }
        _templates = templates.OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        UpdateList(selection);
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
        exception is InvalidDataException or NotSupportedException ? exception.Message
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
    }
}
