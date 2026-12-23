using System.Windows;
using System.Windows.Controls;

namespace RDCM;

/// <summary>
/// Settings (C5): appearance and connection-list density. Choices apply at once through the caller's callbacks, which
/// run the same registry commands as Go to…, so preferences are saved exactly as before.
/// </summary>
public partial class SettingsDialog : Window
{
    /// <summary>A picker choice; ToString gives screen readers the label.</summary>
    public sealed record Choice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    public static readonly IReadOnlyList<Choice> Themes = [new("System", "System"), new("Light", "Light"), new("Dark", "Dark")];
    public static readonly IReadOnlyList<Choice> Densities = [new("Standard", "Standard"), new("Compact", "Compact")];

    private readonly Action<string> _setAppearance;
    private readonly Action<bool> _setCompact;
    private readonly Action<Window> _showShortcuts;
    private readonly Action<bool> _setDiagnosticLog;
    private readonly Func<string?> _openDiagnostics;
    private readonly Action<bool>? _setConfirmProduction;
    private readonly Action<bool>? _setReopenSessions;
    private readonly Action<bool>? _setArrowKeysLeave;
    private readonly PageNavigator _pages;
    private readonly bool _ready;

    /// <param name="setDiagnosticLog">E2: turns the opt-in diagnostic log on or off and saves the choice.</param>
    /// <param name="openDiagnostics">E2: opens the diagnostics folder; returns a message when it can't.</param>
    /// <param name="confirmProduction">A15: whether RDCM asks before connecting to a Production profile.</param>
    /// <param name="setConfirmProduction">A15: applies and saves that choice; without it the option is unavailable.</param>
    /// <param name="reopenSessions">B11: whether RDCM reopens the last sessions when it starts.</param>
    /// <param name="setReopenSessions">B11: applies and saves that choice; without it the option is unavailable.</param>
    /// <param name="arrowKeysLeave">O1: whether Ctrl+Alt+arrow keys leave a session.</param>
    /// <param name="setArrowKeysLeave">O1: applies and saves that choice; without it the option is unavailable.</param>
    public SettingsDialog(string appearance, bool compact, Action<string> setAppearance, Action<bool> setCompact, Action<Window> showShortcuts,
        bool diagnosticLog = false, Action<bool>? setDiagnosticLog = null, Func<string?>? openDiagnostics = null,
        bool confirmProduction = true, Action<bool>? setConfirmProduction = null,
        bool reopenSessions = false, Action<bool>? setReopenSessions = null,
        bool arrowKeysLeave = false, Action<bool>? setArrowKeysLeave = null)
    {
        _setAppearance = setAppearance;
        _setCompact = setCompact;
        _showShortcuts = showShortcuts;
        _setDiagnosticLog = setDiagnosticLog ?? (_ => { });
        _openDiagnostics = openDiagnostics ?? (() => null);
        _setConfirmProduction = setConfirmProduction;
        _setReopenSessions = setReopenSessions;
        _setArrowKeysLeave = setArrowKeysLeave;
        InitializeComponent();
        VersionText.Text = typeof(SettingsDialog).Assembly.GetName().Version?.ToString(3) ?? "";
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
        _pages = new PageNavigator(this, PageList, PageScroller, AppearancePage, ConnectionsPage, HelpPage);
        ThemeBox.ItemsSource = Themes;
        if (ThemeManager.IsHighContrast) ThemeRow.Description = "Used once Windows' contrast theme is off";
        DensityBox.ItemsSource = Densities;
        // An unrecognised saved value shows as System but isn't changed until the user picks a theme.
        ThemeBox.SelectedValue = Themes.Any(choice => choice.Value == appearance) ? appearance : "System";
        DensityBox.SelectedValue = compact ? "Compact" : "Standard";
        DiagnosticLogBox.IsChecked = diagnosticLog;
        ConfirmProductionBox.IsChecked = confirmProduction;
        ConfirmProductionBox.IsEnabled = setConfirmProduction is not null;
        ReopenSessionsBox.IsChecked = reopenSessions;
        ReopenSessionsBox.IsEnabled = setReopenSessions is not null;
        ArrowKeysLeaveBox.IsChecked = arrowKeysLeave;
        ArrowKeysLeaveBox.IsEnabled = setArrowKeysLeave is not null;
        if (EmbeddedRdpControl.ArrowKeysAlwaysLeave)
        {
            const string always = "On this version of Windows, they always do.";
            ArrowKeysLeaveBox.IsChecked = true;
            ArrowKeysLeaveBox.IsEnabled = false;
            ArrowKeysLeaveBox.ToolTip = always;
            ToolTipService.SetShowOnDisabled(ArrowKeysLeaveBox, true);
            System.Windows.Automation.AutomationProperties.SetHelpText(ArrowKeysLeaveBox, always);
            ArrowKeysLeaveRow.Description = always;
        }
        if (setReopenSessions is null)
        {
            // The demo keeps nothing between starts, so it says why the option can't be changed.
            const string unavailable = "Not available in the demo, which never keeps sessions between starts.";
            ReopenSessionsBox.ToolTip = unavailable;
            ToolTipService.SetShowOnDisabled(ReopenSessionsBox, true);
            System.Windows.Automation.AutomationProperties.SetHelpText(ReopenSessionsBox, unavailable);
            ReopenSessionsRow.Description = unavailable;
        }
        _ready = true;
        Loaded += (_, _) => ThemeBox.Focus();
    }

    private void DiagnosticLog_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) _setDiagnosticLog(DiagnosticLogBox.IsChecked == true);
    }

    private void OpenDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_openDiagnostics() is { } problem)
            ChoiceDialog.ShowMessage(this, "Couldn't open the diagnostics folder", problem, ChoiceDialogKind.Warning);
    }

    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && ThemeBox.SelectedValue is string appearance) _setAppearance(appearance);
    }

    private void Density_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && DensityBox.SelectedValue is string density) _setCompact(density == "Compact");
    }

    private void ConfirmProduction_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) _setConfirmProduction?.Invoke(ConfirmProductionBox.IsChecked == true);
    }

    private void ReopenSessions_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) _setReopenSessions?.Invoke(ReopenSessionsBox.IsChecked == true);
    }

    private void ArrowKeysLeave_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) _setArrowKeysLeave?.Invoke(ArrowKeysLeaveBox.IsChecked == true);
    }

    private void Shortcuts_Click(object sender, RoutedEventArgs e) => _showShortcuts(this);

    // Choices already applied, so Close (Enter or a click) and Esc both just close.
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
