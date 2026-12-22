using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace RDCM;

/// <summary>
/// A17: chooses the group for one or more selected connections. It saves nothing: the caller reviews the move in
/// <see cref="ProfileReviewDialog"/>, which saves a recovery point before applying it.
/// </summary>
public partial class MoveToGroupDialog : Window
{
    /// <summary>The tidied group path, set only when the user chooses Review move with a usable group.</summary>
    public string? Group { get; private set; }

    public MoveToGroupDialog(IReadOnlyList<ConnectionProfile> selected, IReadOnlyList<GroupTreeNode> groups)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        string[] names = [.. selected.Select(profile => profile.Name)];
        SelectionSummary.ToolTip = ChosenConnections.List(names);
        SelectionSummary.Text = selected.Count == 1
            ? $"Move {Quote(selected[0].Name)} to a group. You review the change before it's saved."
            : $"{selected.Count} connections: {ChosenConnections.Describe(names)}. You review the change before it's saved.";
        GroupBox.ItemsSource = groups;
        var current = selected.Select(profile => profile.Group).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        GroupCurrent.Text = (current.Length == 1 ? $"Now in {Quote(current[0])}. " : "They are in different groups now. ") +
            "Use / for a group inside another, such as Production/Web.";
        AutomationProperties.SetHelpText(GroupBox, GroupCurrent.Text);
        Loaded += (_, _) => GroupBox.Focus();
    }

    private static string Quote(string value) => $"“{(value.Length <= 80 ? value : value[..79] + "…")}”";

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        if (!GroupPath.TryParseTarget(GroupBox.Text, out var path, out var error))
        {
            MoveProblem.Text = error;
            GroupBox.Focus();
            UIElementAutomationPeer.CreatePeerForElement(MoveProblem)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return;
        }
        Group = path;
        DialogResult = true;
    }
}
