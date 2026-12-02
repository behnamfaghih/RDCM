using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace RDCM;

public partial class QuickConnectDialog : Window
{
    public QuickConnectEndpoint Endpoint { get; private set; }

    public QuickConnectDialog()
    {
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        Loaded += (_, _) => ComputerBox.Focus();
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        foreach (var input in new[] { ComputerBox, QuickPortBox, QuickUsernameBox })
        {
            UiAssist.SetHasError(input, false);
            AutomationProperties.SetHelpText(input, "");
        }
        if (QuickConnectEndpoint.TryParse(ComputerBox.Text, QuickPortBox.Text, QuickUsernameBox.Text,
                out var endpoint, out var issue))
        {
            Endpoint = endpoint;
            DialogResult = true;
            return;
        }

        var target = issue!.Field switch
        {
            "port" => QuickPortBox,
            "username" => QuickUsernameBox,
            _ => ComputerBox
        };
        QuickConnectError.Text = issue.Message;
        UiAssist.SetHasError(target, true);
        AutomationProperties.SetHelpText(target, issue.Message);
        target.Focus();
        UIElementAutomationPeer.FromElement(QuickConnectError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}
