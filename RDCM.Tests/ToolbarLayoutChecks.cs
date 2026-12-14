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
            window = new MainWindow(new ProfileStore(Path.Combine(directory.FullName, "connections.json")), settings)
                { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            Require((int)Math.Round(VisualTreeHelper.GetDpi(window).PixelsPerInchX) == monitor.Dpi.Value,
                $"Window DPI on a {monitor.Dpi.Value} DPI monitor.");
            // Restore and Backup act on different data, so their visible labels (now in the Data menu) say which.
            foreach (var (item, scope) in new[] { ("RestoreProfilesMenuItem", "profiles"), ("WorkspaceBackupMenuItem", "workspace") })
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

    private static void VerifyToolbar(MainWindow window, string context)
    {
        var bar = (Panel)VisualTreeHelper.GetParent((Button)window.FindName("DataButton"));
        var trailing = bar.Children.OfType<StackPanel>().Single();
        var commands = bar.Children.Cast<FrameworkElement>().Where(child => child != trailing)
            .Concat(trailing.Children.Cast<FrameworkElement>());

        var previousRight = 0.0;
        foreach (var command in commands)
        {
            var left = command.TranslatePoint(new Point(), bar).X;
            var right = command.TranslatePoint(new Point(command.ActualWidth, 0), bar).X;
            var name = AutomationProperties.GetName(command) is { Length: > 0 } label ? label : command.GetType().Name;
            Require(left >= previousRight - Tolerance, $"{name} overlaps the command before it {context}.");
            Require(right <= bar.ActualWidth + Tolerance, $"{name} extends past the toolbar {context}.");
            previousRight = right;
        }

        var roomForLabels = window.ActualWidth >= DefaultWidth - Tolerance;
        foreach (var button in bar.Children.OfType<Button>().Where(button => button.Content is string))
        {
            var labelShown = ((FrameworkElement)button.Template.FindName("Content", button)).IsVisible;
            Require(labelShown || (button.ToolTip is not null && AutomationProperties.GetName(button).Length > 0),
                $"{button.Content} hides its label without a tooltip and accessible name {context}.");
            Require(labelShown || !roomForLabels, $"{button.Content} hides its label at the default width {context}.");
        }
    }

    // Compact session toolbars hide the visible labels, so the pickers must carry their own names.
    public static void VerifySessionPickerNames()
    {
        var view = new SessionView { Width = 1000, Height = 400 };
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            foreach (var (width, compact) in new[] { (1000d, false), (700d, true) })
            {
                view.Width = width;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);
                var label = (FrameworkElement)view.FindName("ResolutionLabel");
                Require(label.Visibility == (compact ? Visibility.Collapsed : Visibility.Visible),
                    $"Session toolbar labels are {(compact ? "hidden" : "shown")} at {width} DIP.");
                foreach (var (picker, name) in new[] { ("ResolutionPicker", "Resolution"), ("ScalePicker", "DPI scale") })
                {
                    var peer = new System.Windows.Automation.Peers.ComboBoxAutomationPeer((ComboBox)view.FindName(picker));
                    Require(peer.GetName() == name, $"{picker} is named '{name}' at {width} DIP, not '{peer.GetName()}'.");
                }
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
