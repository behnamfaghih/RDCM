using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

internal static class ToolbarLayoutChecks
{
    private const double MinimumWidth = 900;
    private const double DefaultWidth = 1280;
    private const double Tolerance = 0.01;

    // Every monitor scale present, because text widths in DIPs differ by scale.
    public static void Verify()
    {
        foreach (var monitor in MonitorLayout.GetMonitors().DistinctBy(monitor => monitor.Dpi))
            VerifyOn(monitor);
    }

    // One window narrows and widens, so labels must both hide and return.
    private static void VerifyOn(MonitorDescription monitor)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-toolbar-");
        MainWindow? window = null;
        try
        {
            var settings = new AppSettingsStore(Path.Combine(directory.FullName, "settings.json"));
            settings.Save(new AppSettings { MainWindow = WindowPlacementSettings.CenteredOn(monitor, MinimumWidth, 590) });
            // Without a connection the welcome takes the header's place.
            var profiles = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            profiles.Save([new ConnectionProfile { Name = "Web 01", Host = "web-01.example.test" }]);
            window = new MainWindow(profiles, settings)
                { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            Require((int)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX) == monitor.Dpi.Value,
                $"Window DPI on a {monitor.Dpi.Value} DPI monitor.");
            // Restore and Backup act on different data, so their visible labels (in the More menu) say which.
            foreach (var (item, scope) in new[] { ("RestoreProfilesMenuItem", "connections"), ("WorkspaceBackupMenuItem", "workspace") })
                Require(((MenuItem)window.FindName(item)).Header is string label && label.Contains(scope, StringComparison.OrdinalIgnoreCase),
                    $"{item}'s visible label doesn't name the {scope} it acts on.");
            foreach (var width in new[] { MinimumWidth, DefaultWidth, MinimumWidth })
            {
                window.Width = width;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                VerifyToolbar(window, $"at {width} DIP on a {monitor.Dpi.Value} DPI monitor");
            }
        }
        finally
        {
            window?.Close();
            directory.Delete(recursive: true);
        }
    }

    // Home's header: the page's name, search and the actions, in one row that never overlaps or runs out.
    private static void VerifyToolbar(MainWindow window, string context)
    {
        var bar = (Panel)VisualTreeHelper.GetParent((Button)window.FindName("NewButton"));
        var previousRight = 0.0;
        foreach (var command in bar.Children.Cast<FrameworkElement>().Where(child => child.IsVisible))
        {
            var left = command.TranslatePoint(new Point(), bar).X;
            var right = command.TranslatePoint(new Point(command.ActualWidth, 0), bar).X;
            var name = AutomationProperties.GetName(command) is { Length: > 0 } label ? label : command.GetType().Name;
            Require(left >= previousRight - Tolerance, $"{name} overlaps what is before it {context}.");
            Require(right <= bar.ActualWidth + Tolerance, $"{name} extends past the header {context}.");
            previousRight = right;
        }
        var title = bar.Children.OfType<TextBlock>().Single();
        var needed = new TextBlock { Text = title.Text, Style = title.Style };
        needed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Require(needed.DesiredSize.Width <= title.ActualWidth + 0.5, $"The page's name is cut short {context}: {needed.DesiredSize.Width:0} of {title.ActualWidth:0}.");
        // Import gives its place to the name and the search when the page is narrow; the More menu always has it.
        var roomForAll = window.ActualWidth >= DefaultWidth - Tolerance;
        Require(!roomForAll || ((Button)window.FindName("ImportButton")).IsVisible, $"Import is hidden at the default width {context}.");
        Require(((MenuItem)window.FindName("ImportMenuItem")).Tag is "connection.import", "The More menu has Import.");
    }

    // Resolution and scale are behind one button, with their labels beside them; the keyboard gets in and out again.
    public static void VerifySessionPickerNames()
    {
        var view = new SessionView { Width = 1000, Height = 400 };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            foreach (var width in new[] { 1000d, 460d })
            {
                view.Width = width;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                Require(view.DisplayButton.IsVisible && AutomationProperties.GetName(view.DisplayButton) == "Remote display", $"Remote display is shown and named at {width} DIP.");
                view.DisplayButton.IsChecked = true;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                Require(view.DisplayPopup.IsOpen && view.ResolutionLabel.IsVisible && view.ScaleLabel.IsVisible, $"It opens resolution and scale with their labels at {width} DIP.");
                foreach (var (picker, name) in new[] { (view.ResolutionPicker, "Resolution"), (view.ScalePicker, "DPI scale") })
                {
                    var peer = new System.Windows.Automation.Peers.ComboBoxAutomationPeer(picker);
                    Require(peer.GetName() == name, $"{picker.Name} is named '{name}' at {width} DIP, not '{peer.GetName()}'.");
                }
                view.DisplayPopup.IsOpen = false;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                Require(view.DisplayButton is { IsChecked: false, IsHitTestVisible: true }, "Closing it leaves the button ready.");
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
