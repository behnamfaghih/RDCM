using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

public partial class ProfileReviewDialog : Window
{
    private const string ImportDescription = "RDPlex saves a recovery point first, then adds these connections.";
    private readonly Func<ProfileRecoveryPoint, ProfileChangePlan>? _previewRestore;

    public ProfileChangePlan? Plan { get; private set; }

    public ProfileReviewDialog(ProfileChangePlan plan) : this(restore: false)
    {
        // A3: a bulk edit or removal names its own outcome; imports keep their wording.
        switch (plan.Kind)
        {
            case ProfileChangeKind.BulkEdit:
                Title = "Review changes to selected connections";
                DescriptionText.Text = "RDPlex saves a recovery point before changing the selected connections. Open sessions stay connected; reconnect them to use the new values.";
                ApplyButton.Content = "_Apply changes";
                break;
            case ProfileChangeKind.BulkRemove:
                Title = "Review removal of selected connections";
                DescriptionText.Text = "RDPlex saves a recovery point before removing the selected connections. Removed connections leave Favourites and Recent. Open sessions stay connected.";
                ApplyButton.Content = "_Remove connections";
                break;
            case ProfileChangeKind.MoveToGroup:
                Title = "Review moving connections to a group";
                DescriptionText.Text = "RDPlex saves a recovery point before moving the selected connections. Only their group changes. Open sessions stay connected.";
                ApplyButton.Content = "_Move connections";
                break;
            case ProfileChangeKind.ApplyTemplate:
                Title = "Review applying a template";
                DescriptionText.Text = "RDPlex saves a recovery point before copying the template's values into the selected connections. They keep these copies if the template changes later. Open sessions stay connected; reconnect them to use the new values.";
                ApplyButton.Content = "_Apply template";
                break;
            case ProfileChangeKind.WorkspaceCheck:
                // A18: findings as a list; each row offers its fix or Keep. Removals start as Keep.
                Title = "Workspace check";
                DescriptionText.Text = "RDPlex checked your saved connections and views on this PC, without contacting any computer. Choose a fix for each finding you want to change. RDPlex saves a recovery point before changing connections. Open sessions stay connected.";
                ApplyButton.Content = "_Apply fixes";
                ChoiceLabel.Content = "Fix for the _selected finding";
                ChoiceHint.Text = "Select a finding to choose its fix or Keep as it is. Removals start as Keep.";
                AutomationProperties.SetName(ChangeRows, "Workspace findings");
                AutomationProperties.SetHelpText(ChangeRows, "Use the arrow keys to review each finding and its reason.");
                break;
        }
        SetPlan(plan);
    }

    public ProfileReviewDialog(IReadOnlyList<ProfileRecoveryPoint> points,
        Func<ProfileRecoveryPoint, ProfileChangePlan> previewRestore) : this(restore: true)
    {
        _previewRestore = previewRestore;
        RecoveryPicker.Visibility = Visibility.Visible;
        RecoveryPoints.ItemsSource = points;
        RecoveryPoints.SelectedIndex = 0;
    }

    private ProfileReviewDialog(bool restore)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        Title = restore ? "Restore connections" : "Review connection import";
        DescriptionText.Text = restore
            ? "RDPlex saves your current connections before restoring. Removed connections leave Favourites and Recent. Open sessions stay connected."
            : ImportDescription;
        ApplyButton.Content = restore ? "_Restore connections" : "_Add connections";
        Loaded += (_, _) => CancelButton.Focus();
    }

    private void RecoveryPoints_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_previewRestore is null || RecoveryPoints.SelectedItem is not ProfileRecoveryPoint point)
        {
            SetPlan(null);
            return;
        }
        try
        {
            SetPlan(_previewRestore(point));
        }
        catch (ProfileSourceChangedException exception)
        {
            SetPlan(null, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SetPlan(null, "This recovery point could not be read or verified. Choose another recovery point.");
        }
    }

    private void SetPlan(ProfileChangePlan? plan, string? error = null, int selectedIndex = -1)
    {
        Plan = plan;
        // Swapping the rows clears the selection for a moment; the picker is updated once, after it is restored, so a
        // focused picker stays enabled and keeps keyboard focus.
        _settingPlan = true;
        try
        {
            ChangeRows.ItemsSource = plan?.Rows;
            if (selectedIndex >= 0 && plan is not null && selectedIndex < plan.Rows.Count)
            {
                ChangeRows.SelectedIndex = selectedIndex;
                ChangeRows.ScrollIntoView(ChangeRows.SelectedItem);
            }
        }
        finally
        {
            _settingPlan = false;
        }
        ChoicePanel.Visibility = plan?.HasChoices == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateChoice();
        if (plan?.Kind == ProfileChangeKind.Import)
            DescriptionText.Text = plan.Rows.Any(row => row.Action == "Skip") ? $"{ImportDescription} Those marked Skip are left out." : ImportDescription;
        SummaryText.Text = error ?? plan?.Summary ?? "Choose a recovery point.";
        ApplyButton.IsEnabled = plan?.CanApply == true;
        UIElementAutomationPeer.FromElement(SummaryText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private bool _updatingChoice;
    private bool _settingPlan;

    private void ChangeRows_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingPlan) UpdateChoice();
    }

    // Shows the choices for the selected row; rows with a single outcome leave the picker disabled.
    private void UpdateChoice()
    {
        if (ChoiceBox is null) return;
        _updatingChoice = true;
        try
        {
            var row = ChangeRows.SelectedItem as ProfileChangeRow;
            IReadOnlyList<ImportChoiceOption> options = row is { HasChoices: true } ? row.Options : [];
            // Options are values: the same choices for the same row keep the list the picker is showing.
            if (ChoiceBox.ItemsSource is not IReadOnlyList<ImportChoiceOption> shown || !shown.SequenceEqual(options))
                ChoiceBox.ItemsSource = options;
            ChoiceBox.SelectedItem = options.FirstOrDefault(option => option.Choice == row?.Choice);
            ChoiceBox.IsEnabled = options.Count > 1;
            var check = Plan?.Kind == ProfileChangeKind.WorkspaceCheck;
            AutomationProperties.SetName(ChoiceBox, row is null || options.Count < 2
                ? check ? "Fix for the selected finding" : "Action for the selected connection"
                : $"{(check ? "Fix" : "Action")} for {row.Profile}");
            AutomationProperties.SetHelpText(ChoiceBox, row is null || options.Count < 2
                ? check ? "Select a finding to choose its fix." : "This connection has no choice to make."
                : check ? "Choose the fix, or Keep as it is. Nothing changes until you apply the fixes."
                    : "Choose what to do with this connection. Saved connections are never overwritten.");
        }
        finally
        {
            _updatingChoice = false;
        }
    }

    private void ChoiceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingChoice || Plan is not { } plan || ChoiceBox.SelectedItem is not ImportChoiceOption option) return;
        var index = ChangeRows.SelectedIndex;
        if (index < 0 || plan.Rows[index].Choice == option.Choice) return;
        // The new plan keeps the reviewed source revision, so Apply still refuses it if the profiles changed meanwhile.
        SetPlan(plan.WithChoice(index, option.Choice), selectedIndex: index);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Plan?.CanApply == true)
        {
            DialogResult = true;
        }
    }
}
