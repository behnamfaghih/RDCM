using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace RDCM;

public partial class MainWindow
{
    // Guard the actual paths too. Commands can also come from the palette, onboarding or file drops.
    private bool DemoFilesUnavailable()
    {
        if (!IsDemo) return false;
        StatusText.Text = "File import, export and backup are unavailable in the isolated demo.";
        return true;
    }

    // The demo reuses the session presentation only. Never create an ActiveX control or start a connection.
    private void ShowDemoSession(SessionIdentity identity)
    {
        var view = new SessionView();
        var preview = new Window
        {
            Owner = DialogOwner, Title = "RDPlex demo · Simulated session", Content = view,
            ShowInTaskbar = false,
            Width = 960, Height = 540, MinWidth = 400, MinHeight = 320,
            Style = (Style)FindResource("AppWindowStyle")
        };
        ThemeManager.TrackWindow(preview);
        WindowPlacer.TrackDialog(preview);
        view.SetEnvironment(identity.Environment);
        view.SetIdentity(identity.IsTransient ? "Quick Connect" : identity.Name, identity);
        view.SecurityButton.Visibility = view.AppControlsButton.Visibility = view.DisplayButton.Visibility =
            view.FullScreenButton.Visibility = view.MoreButton.Visibility = Visibility.Collapsed;
        var name = identity.IsTransient ? "Quick Connect" : identity.Name;
        view.Apply(new RdpSessionSnapshot(1, RdpSessionState.Failed, RdpEndReason.ConnectFailed,
            "Demo · Simulated failure", "This is a simulation. Choose Try again to preview recovery. No computer will be contacted.",
            identity, new RdpFailureInfo(RdpFailureCategory.Unreachable)));
        view.StatusTextBlock.Text = "Demo · Simulated failure";
        view.StateMessage.Text = "This is a simulation. Choose Try again to preview recovery. No computer will be contacted.";
        view.CheckCard.Visibility = view.WaitOptions.Visibility = view.EditProfileButton.Visibility = view.PanelCopyButton.Visibility = Visibility.Collapsed;
        view.PanelCloseButton.Visibility = Visibility.Visible;
        view.PanelCloseButton.Content = "Close demo";
        view.PanelCloseButton.IsCancel = true;
        AutomationProperties.SetName(view.PanelCloseButton, "Close demo session");
        preview.Loaded += (_, _) => view.PanelPrimaryButton.Focus();
        preview.PreviewKeyDown += (_, key) =>
        {
            if (key.Key != Key.Escape) return;
            key.Handled = true;
            preview.Close();
        };
        view.PanelPrimaryButton.Click += (_, _) =>
        {
            var close = new Button
            {
                Content = "Close demo", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Center,
                Style = (Style)FindResource("DialogButton"), Margin = new Thickness(0, 24, 0, 0)
            };
            var panel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24)
            };
            panel.Children.Add(new TextBlock
            {
                Text = name, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                Style = (Style)FindResource("TitleText")
            });
            panel.Children.Add(new TextBlock
            {
                Text = "Simulated connection restored. No remote desktop is open.",
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                Style = (Style)FindResource("BodyText"), Margin = new Thickness(0, 8, 0, 0)
            });
            panel.Children.Add(close);
            view.HostContainer.Child = panel;
            view.Apply(new RdpSessionSnapshot(2, RdpSessionState.Connected, RdpEndReason.None,
                "Demo · Simulated connection", null, identity));
            view.StatusTextBlock.Text = "Demo · Simulated connection";
            close.Focus();
        };
        preview.ShowDialog();
    }
}
