using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

public partial class TagManagerDialog : Window
{
    private readonly IEnumerable<ConnectionProfile> _profiles;
    private readonly Func<string, string?, bool> _change;
    private sealed record TagUsage(string Name, int Count)
    {
        public string Display => $"{Name} · {Count} {(Count == 1 ? "connection" : "connections")}";
    }

    public TagManagerDialog(IEnumerable<ConnectionProfile> profiles, Func<string, string?, bool> change)
    {
        _profiles = profiles;
        _change = change;
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        UpdateTags();
        Loaded += (_, _) => FocusSelection();
    }

    private void UpdateTags(string? selected = null)
    {
        var tags = _profiles.SelectMany(profile => profile.Tags ?? []).GroupBy(tag => tag, ProfileTags.Comparer)
            .Select(group => new TagUsage(group.Key, group.Count())).OrderBy(tag => tag.Name, ProfileTags.Comparer).ToArray();
        ManagedTags.ItemsSource = tags;
        ManagedTags.SelectedItem = tags.FirstOrDefault(tag => ProfileTags.Comparer.Equals(tag.Name, selected)) ?? tags.FirstOrDefault();
        TagManagerStatus.Text = tags.Length == 0 ? "No tags yet. Add them to a connection in its editor."
            : "Renaming or deleting a tag applies to every connection with that tag.";
        UIElementAutomationPeer.FromElement(TagManagerStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        UpdateSelection();
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void UpdateSelection()
    {
        if (RenameTagButton is null) return;
        var current = ManagedTags.SelectedItem as TagUsage;
        TagDetails.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        TagHeading.Text = current?.Name ?? "";
        TagUse.Text = current is null ? "" : current.Count == 1 ? "On 1 connection" : $"On {current.Count} connections";
        RenameTagBox.Text = current?.Name ?? "";
        RenameTagBox.IsEnabled = DeleteTagButton.IsEnabled = current is not null;
        UpdateRename();
        TagManagerError.Text = "";
    }

    private void NewName_Changed(object sender, TextChangedEventArgs e) => UpdateRename();

    /// <summary>There's nothing to rename until the name is another one, which a change of case is.</summary>
    private void UpdateRename() => RenameTagButton.IsEnabled = ManagedTags.SelectedItem is TagUsage current && RenameTagBox.Text.Trim() != current.Name;

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (ManagedTags.SelectedItem is not TagUsage current) return;
        if (!ProfileTags.TryNormalizeName(RenameTagBox.Text, out var name))
        {
            TagManagerError.Text = ProfileTags.Limits;
            UIElementAutomationPeer.FromElement(TagManagerError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            RenameTagBox.Focus();
            return;
        }
        if (_change(current.Name, name))
        {
            UpdateTags(name);
            FocusSelection();
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ManagedTags.SelectedItem is not TagUsage current) return;
        var confirm = new ChoiceDialog("Delete tag", $"Remove “{current.Name}” from {current.Count} {(current.Count == 1 ? "connection" : "connections")}?",
            [new("Delete tag", "Remove this tag from the affected connections"), new("Cancel", "Keep this tag", true, true)]) { Owner = this };
        if (confirm.ShowDialog() == true && confirm.SelectedChoice == 0 && _change(current.Name, null))
        {
            UpdateTags();
            FocusSelection();
        }
    }

    private void FocusSelection()
    {
        if (ManagedTags.SelectedItem is not { } selected)
        {
            CloseTagsButton.Focus();
            return;
        }
        ManagedTags.ScrollIntoView(selected);
        ManagedTags.UpdateLayout();
        if (ManagedTags.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem row) row.Focus();
        else ManagedTags.Focus();
    }
}
