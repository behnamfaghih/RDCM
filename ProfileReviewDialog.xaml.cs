using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

public partial class ProfileReviewDialog : Window
{
    private readonly Func<ProfileRecoveryPoint, ProfileChangePlan>? _previewRestore;

    public ProfileChangePlan? Plan { get; private set; }

    public ProfileReviewDialog(ProfileChangePlan plan) : this(restore: false)
    {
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
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        Title = restore ? "Restore connection profiles" : "Review profile import";
        DescriptionText.Text = restore
            ? "RDCM saves your current profiles before restoring. Removed profiles leave Favourites and Recent. Open sessions stay connected."
            : "RDCM saves a recovery point before adding eligible profiles.";
        ApplyButton.Content = restore ? "_Restore profiles" : "_Apply import";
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

    private void SetPlan(ProfileChangePlan? plan, string? error = null)
    {
        Plan = plan;
        ChangeRows.ItemsSource = plan?.Rows;
        SummaryText.Text = error ?? plan?.Summary ?? "Choose a recovery point.";
        ApplyButton.IsEnabled = plan?.CanApply == true;
        UIElementAutomationPeer.FromElement(SummaryText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Plan?.CanApply == true)
        {
            DialogResult = true;
        }
    }
}
