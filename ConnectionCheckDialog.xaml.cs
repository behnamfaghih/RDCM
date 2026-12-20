using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace RDCM;

/// <summary>
/// B6 on request: Check connection for the selected rows. It starts checking as it opens, lists each connection's result,
/// and offers Cancel check while checking and Check again after. Closing cancels what's still running; nothing is kept.
/// </summary>
public partial class ConnectionCheckDialog : Window
{
    private readonly ConnectionCheckBatch _batch;

    public ConnectionCheckDialog(IReadOnlyList<ConnectionProfile> profiles, IReachabilityProbe probe)
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        _batch = new ConnectionCheckBatch(profiles, probe);
        Title = Heading.Text = profiles.Count == 1 ? "Check connection" : $"Check {profiles.Count} connections";
        ResultsList.ItemsSource = _batch.Rows;
        void OnChanged() => ShowState(announce: !_batch.IsRunning);
        _batch.Changed += OnChanged;
        Loaded += (_, _) =>
        {
            Start();
            ResultsList.SelectedIndex = 0;
            ResultsList.UpdateLayout();
            (ResultsList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem ?? (UIElement)ResultsList).Focus();
        };
        Closed += (_, _) =>
        {
            // Nothing is shown or announced from a closed window.
            _batch.Changed -= OnChanged;
            _batch.Cancel();
        };
    }

    private void Start()
    {
        _batch.Start();
        ShowState(announce: true);
    }

    private void CheckAgain_Click(object sender, RoutedEventArgs e) => Start();

    private void CancelCheck_Click(object sender, RoutedEventArgs e) => _batch.Cancel();

    /// <summary>Swaps Cancel check and Check again, keeping focus on whichever of them had it.</summary>
    private void ShowState(bool announce)
    {
        var running = _batch.IsRunning;
        var buttonFocused = CancelCheckButton.IsKeyboardFocused || CheckAgainButton.IsKeyboardFocused;
        CancelCheckButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        CheckAgainButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        if (buttonFocused)
        {
            (running ? CancelCheckButton : CheckAgainButton).Focus();
        }
        SummaryText.Text = _batch.Summary;
        if (announce)
        {
            UIElementAutomationPeer.CreatePeerForElement(SummaryText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
