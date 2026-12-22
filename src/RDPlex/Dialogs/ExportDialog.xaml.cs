using System.Windows;

namespace RDCM;

/// <summary>D3: an export is RDCM's importable JSON or a spreadsheet inventory; A10 adds one .rdp file per connection.</summary>
public enum ExportFormat
{
    Json,
    Csv,
    Rdp
}

/// <summary>
/// D3: chooses all connections, the selected ones or one group with the groups inside it, and JSON, a CSV inventory or
/// (A10) one Remote Desktop file per connection.
/// It writes nothing: the caller asks where to save and writes the file.
/// </summary>
public partial class ExportDialog : Window
{
    private readonly IReadOnlyList<ConnectionProfile> _all;
    private readonly IReadOnlyList<ConnectionProfile> _selected;

    public ExportDialog(IReadOnlyList<ConnectionProfile> all, IReadOnlyList<ConnectionProfile> selected)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        _all = all;
        _selected = selected;
        AllOption.Content = $"_All connections ({all.Count})";
        SelectedOption.Content = $"_Selected connections ({selected.Count})";
        SelectedOption.IsEnabled = selected.Count > 0;
        if (selected.Count > 0)
        {
            string[] names = [.. selected.Select(profile => profile.Name)];
            SelectedNames.Text = ChosenConnections.Describe(names);
            SelectedOption.ToolTip = SelectedNames.ToolTip = ChosenConnections.List(names);
            SelectedNames.Visibility = Visibility.Visible;
            System.Windows.Automation.AutomationProperties.SetHelpText(SelectedOption, SelectedNames.Text);
        }
        // One pass counts each group with the groups inside it, matched as InGroup matches them (case ignored), so a
        // group written in two cases is offered once with the count that is exported.
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in all)
        {
            for (var depth = 1; GroupPath.Prefix(profile.Group, depth) is { } prefix; depth++)
                counts[prefix] = counts.GetValueOrDefault(prefix) + 1;
        }
        var groups = GroupPath.Tree(all.Select(profile => profile.Group))
            .DistinctBy(node => node.Path, StringComparer.OrdinalIgnoreCase)
            .Select(node => new ExportGroupChoice(node.Path, counts.GetValueOrDefault(node.Path)))
            .ToArray();
        GroupChoice.ItemsSource = groups;
        // The group list is used only with its option, so the export never depends on a list the user didn't open.
        GroupOption.IsEnabled = groups.Length > 0;
        if (groups.Length > 0) GroupChoice.SelectedIndex = 0;
        // Two or more selected is a deliberate choice; one is just where the list's cursor is.
        var start = selected.Count >= 2 ? SelectedOption : AllOption;
        start.IsChecked = true;
        Loaded += (_, _) => start.Focus();
    }

    public ExportFormat Format =>
        CsvOption.IsChecked == true ? ExportFormat.Csv : RdpOption.IsChecked == true ? ExportFormat.Rdp : ExportFormat.Json;

    /// <summary>The connections to export, in the order they were given.</summary>
    public IReadOnlyList<ConnectionProfile> Chosen =>
        SelectedOption.IsChecked == true ? _selected
        : GroupOption.IsChecked == true && GroupChoice.SelectedItem is ExportGroupChoice group ? ProfileSelection.InGroup(_all, group.Path)
        : _all;

    private void Export_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

/// <summary>A group offered for export, shown and read as its path and how many connections it includes.</summary>
public sealed record ExportGroupChoice(string Path, int Count)
{
    public override string ToString() => $"{Path} ({Count})";
}
