using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

internal static class SidebarLayoutChecks
{
    public static void RunOnDispatcher(Action checks)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/RDPlex;component/Themes/Controls.xaml")
                });
                checks();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    public static void Verify()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-sidebar-");
        MainWindow? window = null;
        try
        {
            var profile = new ConnectionProfile { Name = "Demo workstation", Host = "demo.example.com", Group = "Demo group" };
            var profiles = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            profiles.Save([profile]);
            var settings = new AppSettingsStore(Path.Combine(directory.FullName, "settings.json"));
            settings.Save(new AppSettings
            {
                SidebarWidth = 240,
                FavoriteProfileIds = [profile.Id],
                RecentConnections = [new RecentConnection { ProfileId = profile.Id, LastConnected = DateTimeOffset.UnixEpoch }]
            });

            window = new MainWindow(profiles, settings) { ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            window.ShowConnections(home: false);
            var list = (ListBox)window.FindName("ConnectionsList");
            var all = (RadioButton)window.FindName("ShowAllButton");
            var favorites = (RadioButton)window.FindName("ShowFavoritesButton");
            var recent = (RadioButton)window.FindName("ShowRecentButton");
            var compact = (ToggleButton)window.FindName("CompactListToggle");

            foreach (var isCompact in new[] { false, true })
            {
                compact.IsChecked = isCompact;
                recent.IsChecked = true;
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => window.UpdateLayout());
                var flatRow = FindVisual<ListBoxItem>(list) ?? throw new InvalidOperationException("No recent row.");
                var flatLeft = flatRow.TranslatePoint(new Point(), list).X;
                var flatRight = flatLeft + flatRow.ActualWidth;

                foreach (var filter in new[] { all, favorites })
                {
                    filter.IsChecked = true;
                    window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => window.UpdateLayout());
                    var group = FindVisual<GroupItem>(list) ?? throw new InvalidOperationException("No group.");
                    var row = FindVisual<ListBoxItem>(group) ?? throw new InvalidOperationException("No connection in the group.");
                    var left = row.TranslatePoint(new Point(), list).X;
                    var inset = left - flatLeft;
                    if (inset is < 10 or > 14 || Math.Abs(left + row.ActualWidth - flatRight) > 1)
                    {
                        throw new InvalidOperationException(
                            $"Expected a 12 DIP inset on the left only for {filter.Content}, compact={isCompact}. Measured {inset:0.##} DIPs.");
                    }
                }
            }
        }
        finally
        {
            window?.Close();
            directory.Delete(recursive: true);
        }
    }

    private static T? FindVisual<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as T ?? FindVisual<T>(child)) is { } match)
            {
                return match;
            }
        }
        return null;
    }
}
