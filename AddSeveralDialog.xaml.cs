using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Control = System.Windows.Controls.Control;

namespace RDCM;

/// <summary>
/// A11: reads a pasted list or numeric range of computers, a group and an optional user name. It saves nothing: the
/// caller reviews the new connections in <see cref="ProfileReviewDialog"/>, which saves a recovery point before adding.
/// </summary>
public partial class AddSeveralDialog : Window
{
    private const string DefaultGroup = "General";

    /// <summary>Set only when the user chooses Review with a usable list, group and user name.</summary>
    public IReadOnlyList<HostListEntry> Entries { get; private set; } = [];
    public string Group { get; private set; } = DefaultGroup;
    public string Username { get; private set; } = "";

    public AddSeveralDialog(IReadOnlyList<GroupTreeNode> groups)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        GroupBox.ItemsSource = groups;
        GroupBox.Text = DefaultGroup;
        AutomationProperties.SetHelpText(ComputersBox, ComputersHelp.Text);
        Loaded += (_, _) => ComputersBox.Focus();
    }

    private void ComputersBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var entries = HostList.Parse(ComputersBox.Text, out var error);
        var invalid = entries.Count(entry => entry.Problem is not null);
        var valid = entries.Count - invalid;
        CountText.Text = error == HostList.EmptyMessage ? ""
            : error is not null ? error
            : (valid == 1 ? "1 connection" : $"{valid} connections") +
              (invalid == 0 ? "" : $", {invalid} that can't be added");
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        var entries = HostList.Parse(ComputersBox.Text, out var error);
        if (error is not null)
        {
            Show(error, ComputersBox);
            return;
        }
        var group = DefaultGroup;
        if (!string.IsNullOrWhiteSpace(GroupBox.Text) && !GroupPath.TryParseTarget(GroupBox.Text, out group, out var groupError))
        {
            Show(groupError!, GroupBox);
            return;
        }
        // The user name is checked once here, as Quick Connect checks it, so no row is skipped only for it.
        if (!QuickConnectEndpoint.TryParse("localhost", "", UserBox.Text, out var checkedUser, out var userIssue))
        {
            Show(userIssue?.Message ?? "Enter a valid user name.", UserBox);
            return;
        }
        Entries = entries;
        Group = group;
        Username = checkedUser.Username;
        DialogResult = true;
    }

    private void Show(string problem, Control field)
    {
        ProblemText.Text = problem;
        field.Focus();
        UIElementAutomationPeer.CreatePeerForElement(ProblemText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
