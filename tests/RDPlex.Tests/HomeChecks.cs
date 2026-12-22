using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using Point = System.Windows.Point;
using TabControl = System.Windows.Controls.TabControl;

/// <summary>Home, its groups and cards, the tabs beside it, and the title bar they are in. Synthetic data and tabs only.</summary>
internal static class HomeChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Verify()
    {
        Check(SessionTabsPanel.Share([100, 120], 300, 80) is [100, 120], "tabs that fit keep their own width");
        Check(SessionTabsPanel.Share([60, 200, 200], 300, 80) is [60, 120, 120], "wide tabs share what the small ones leave");
        Check(SessionTabsPanel.Share([200, 200, 200, 200], 500, 160) is [500d / 3, 500d / 3, 500d / 3, 500d / 3], "tabs that need to scroll have a width that leaves only whole ones in view");
        Check(SessionTabsPanel.Share([200, 200], 100, 160) is [160, 160], "tabs never get narrower than their least width");

        WithWindow((window, open) =>
        {
            var tabs = Find<TabControl>(window, "WorkspaceTabs");
            var list = Find<ListBox>(window, "ConnectionsList");
            var home = Find<TabItem>(window, "HomeTab");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            Check(ReferenceEquals(tabs.Items[0], home) && ReferenceEquals(tabs.SelectedItem, home) && AutomationProperties.GetName(home) == "Home", "RDPlex starts on Home, the first tab");
            Check(Names(list).SequenceEqual(["Alpha", "Bravo", "Charlie", "Delta"]), $"Home lists every connection by name ({string.Join(", ", Names(list))})");

            // Groups: the whole tree with counts; one narrows the list to it and what is below it.
            var groups = Find<ListBox>(window, "GroupsList");
            Check(groups.Items.Cast<HomeGroup>().Select(group => $"{group.Name} {group.Count}").SequenceEqual(["Melbourne 1", "Sydney 3", "Production 2"]),
                $"the groups are a tree with their counts ({string.Join(", ", groups.Items.Cast<HomeGroup>().Select(group => $"{group.Name} {group.Count}"))})");
            groups.SelectedIndex = 1;
            Idle(window);
            Check(Names(list).SequenceEqual(["Alpha", "Bravo", "Charlie"]) && Find<RadioButton>(window, "ShowAllButton").IsChecked == false &&
                  Find<TextBlock>(window, "ConnectionCountText").Text == "3 of 4", "choosing a group shows its connections and those below it");
            Find<RadioButton>(window, "ShowAllButton").IsChecked = true;
            Find<RadioButton>(window, "ShowAllButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Idle(window);
            Check(list.Items.Count == 4 && groups.SelectedIndex == -1, "All connections leaves the group");

            // Favourites are cards that name their connection.
            var cards = Descendants<Button>(Find<ItemsControl>(window, "FavouriteCards")).Where(card => card.IsVisible).ToArray();
            Check(cards.Length == 1 && AutomationProperties.GetName(cards[0]).Contains("Alpha", StringComparison.Ordinal), $"a favourite has one card that names it ({cards.Length})");

            // A tab: the list narrows and stays beside it, a group chosen on Home doesn't hide anything there, and Home stays first.
            groups.SelectedIndex = 0;
            Idle(window);
            var first = open("Alpha");
            Check(!ReferenceEquals(tabs.SelectedItem, home) && list.IsVisible && list.Items.Count == 4 && Find<FrameworkElement>(window, "HomeNavigation").Visibility == Visibility.Collapsed,
                "beside a session the list shows every connection, whatever group Home shows");
            Check(commands.Get("view.sidebar").CanExecute(), "beside a session Ctrl+B shows or hides the list");
            commands.Get("view.sidebar").Execute();
            Idle(window);
            Check(!list.IsVisible, "Ctrl+B hides the list");
            Check(commands.FindByShortcut(Key.D0, ModifierKeys.Control, inTextInput: false)?.Id == "view.home", "Ctrl+0 is Home");
            commands.Get("view.home").Execute();
            Idle(window);
            Check(ReferenceEquals(tabs.SelectedItem, home) && list.IsVisible && list.Items.Count == 1 && !commands.Get("view.sidebar").CanExecute(),
                "Ctrl+0 shows Home with its group, and Home always has the list");
            commands.Get("session.next").Execute();
            Idle(window);
            Check(ReferenceEquals(tabs.SelectedItem, first.Container) && !list.IsVisible, "Ctrl+Tab from Home goes to the first session, as it was left");
            commands.Get("view.sidebar").Execute();

            // Many tabs: they get narrower, then scroll; Home stays where it is and the chosen one is wholly in view.
            WorkspaceTab last = first;
            for (var count = 0; count < 12; count++) last = open("Bravo");
            tabs.SelectedItem = last.Container;
            Idle(window);
            var panel = Descendants<SessionTabsPanel>(tabs).Single();
            Rect Place(TabItem item) => item.TransformToAncestor(panel).TransformBounds(new Rect(item.RenderSize));
            Check(panel.ExtentWidth > panel.ViewportWidth && Place(home).Left == 0 && home.Clip is null, "Home stays at the start of a full strip");
            Check(Place(last.Container).Right <= panel.ViewportWidth + 1 && Place(last.Container).Left >= Place(home).Right - 1, "the last tab is in view once it's chosen");
            // Half a tab beside Home would leave its environment's word next to Home's name.
            bool OnlyWhole() => window.Tabs.Select(tab => Place(tab.Container)).All(place => place.Right <= Place(home).Right + 1 || place.Left >= panel.ViewportWidth - 1 ||
                (place.Left >= Place(home).Right - 1 && place.Right <= panel.ViewportWidth + 1));
            Check(OnlyWhole(), "a full strip shows only whole tabs, scrolled to its end");
            panel.MouseWheelUp();
            Idle(window);
            Check(OnlyWhole() && Place(last.Container).Left >= panel.ViewportWidth - 1, "the wheel scrolls by one whole tab");
            tabs.SelectedItem = first.Container;
            Idle(window);
            Check(Place(first.Container).Left >= Place(home).Right - 1 && first.Container.Clip is null, $"the first session is beside Home, not under it ({Place(first.Container).Left} of {Place(home).Right})");

            // The window's back buffer is transparent for Windows' title bar, so text is only sharp where ClearType is asked for,
            // and a scrolling area drops the hint of what is around it. Only the strip itself isn't solid.
            var areas = Descendants<ScrollContentPresenter>(window).Where(area => area.IsVisible && area.Content is FrameworkElement).ToArray();
            var blurred = areas.Where(area => !Descendants<SessionTabsPanel>(area).Any() && RenderOptions.GetClearTypeHint((FrameworkElement)area.Content) != ClearTypeHint.Enabled).ToArray();
            Check(areas.Length > 3 && blurred.Length == 0, $"every scrolling area's text is sharp ({blurred.Length} of {areas.Length} aren't)");
            Check(RenderOptions.GetClearTypeHint(panel) != ClearTypeHint.Enabled && areas.Where(area => Descendants<SessionTabsPanel>(area).Any())
                .All(area => RenderOptions.GetClearTypeHint((FrameworkElement)area.Content) == ClearTypeHint.Auto), "the tabs, which have nothing solid behind them, aren't asked for ClearType");

            // Closing: the neighbour, then Home after the last one.
            foreach (var tab in window.Tabs.Skip(2).ToArray()) Close(window, tab);
            tabs.SelectedItem = window.Tabs[0].Container;
            Close(window, window.Tabs[0]);
            Idle(window);
            Check(window.Tabs.Count == 1 && ReferenceEquals(tabs.SelectedItem, window.Tabs[0].Container), "closing a tab shows the one beside it");
            Close(window, window.Tabs[0]);
            Idle(window);
            Check(window.Tabs.Count == 0 && ReferenceEquals(tabs.SelectedItem, home) && list.IsVisible, "closing the last tab shows Home");
        });
    }

    /// <summary>What Windows is told about each part of the strip, and that Windows' own title bar comes back when the tabs leave it.</summary>
    public static void TitleBar()
    {
        if (Environment.OSVersion.Version.Build < 22000 || SystemParameters.HighContrast)
        {
            WithWindow((window, _) =>
            {
                var strip = Find<FrameworkElement>(window, "StripBackground");
                Check(Frame(window).IsActive == false && ClientTop(window) > 0 && strip.IsVisible, "without the Windows 11 title bar the tabs are directly below Windows' own");
            });
            Console.WriteLine("TITLE BAR standard: this Windows has no colour for it, or High Contrast is on");
            return;
        }
        WithWindow((window, open) =>
        {
            var tab = open("Alpha");
            var handle = new WindowInteropHelper(window).Handle;
            Check(Frame(window).IsActive && ClientTop(window) == 0, "the content starts at the window's top edge");
            int Hit(FrameworkElement element, double x = 0.5, double y = 0.6) => HitTest(handle, element.PointToScreen(new Point(element.ActualWidth * x, element.ActualHeight * y)));
            var strip = Find<FrameworkElement>(window, "StripBackground");
            Check(Hit(tab.Container) == HtClient && Hit(Find<TabItem>(window, "HomeTab")) == HtClient && Hit(Find<FrameworkElement>(window, "CommandPaletteButton")) == HtClient,
                "tabs and buttons in the title bar get their own clicks");
            Check(HitTest(handle, strip.PointToScreen(new Point(strip.ActualWidth * 0.7, strip.ActualHeight * 0.6))) == HtCaption, "empty space in the strip drags, and double-clicks, the window");
            Check(HitTest(handle, strip.PointToScreen(new Point(strip.ActualWidth * 0.7, 0))) == HtTop, "its top edge resizes the window");
            Check(Hit(Find<FrameworkElement>(window, "StripIcon")) == HtSysMenu, "the icon opens the system menu");
            Check(HitTest(handle, strip.PointToScreen(new Point(strip.ActualWidth * 0.7, strip.ActualHeight + 20))) == HtClient, "the page below isn't title bar");
            var right = window.PointToScreen(new Point(window.ActualWidth, 0)).X;
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            var buttons = new[] { 1, 2, 3 }.Select(index => HitTest(handle, new Point(right - (index - 0.5) * 46 * scale - 4 * scale, window.PointToScreen(new Point(0, 14)).Y))).ToArray();
            Check(buttons is [HtClose, HtMaximize, HtMinimize], $"Windows' own close, maximise (with its snap menu) and minimise are at the right ({string.Join(", ", buttons)})");
            Check((GetWindowLong(handle, GwlStyle) & (WsCaption | WsThickFrame | WsMaximizeBox | WsSysMenu)) == (WsCaption | WsThickFrame | WsMaximizeBox | WsSysMenu),
                "the window keeps the ordinary styles that snapping and the system menu need");

            // Maximised: the strip is inside the monitor, and it comes back.
            window.WindowState = WindowState.Maximized;
            Idle(window);
            var top = strip.PointToScreen(new Point(0, 0)).Y;
            var monitor = MonitorLayout.MonitorNearest(MonitorLayout.GetBounds(handle))!;
            Check(Math.Abs(top - monitor.WorkArea.Top) <= 1, $"a maximised window's strip starts at the work area's top ({top} of {monitor.WorkArea.Top})");
            window.WindowState = WindowState.Normal;
            Idle(window);
            Check(ClientTop(window) == 0, "restored, it starts at the window's top edge again");

            TitleBarFrame.Disabled = true;
            try
            {
                Frame(window).Update();
                Idle(window);
                Check(!Frame(window).IsActive && ClientTop(window) > 0 && Find<FrameworkElement>(window, "StripActions").IsVisible &&
                      strip.Margin.Right == 0, "in High Contrast Windows' title bar is back, with the tabs below it across the whole width");
            }
            finally
            {
                TitleBarFrame.Disabled = false;
            }
        });
    }

    // ----- Helpers -----

    private const int HtClient = 1, HtCaption = 2, HtSysMenu = 3, HtMinimize = 8, HtMaximize = 9, HtTop = 12, HtClose = 20;
    private const int GwlStyle = -16, WsCaption = 0x00C00000, WsSysMenu = 0x00080000, WsThickFrame = 0x00040000, WsMaximizeBox = 0x00010000;

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    private static int HitTest(IntPtr handle, Point at) =>
        (int)SendMessage(handle, 0x0084, IntPtr.Zero, (IntPtr)(((int)Math.Round(at.Y) << 16) | ((int)Math.Round(at.X) & 0xFFFF)));

    private static TitleBarFrame Frame(MainWindow window) => (TitleBarFrame)typeof(MainWindow).GetField("_titleBar", NonPublicInstance)!.GetValue(window)!;

    /// <summary>How far below the window's top edge its content starts, in physical pixels.</summary>
    private static int ClientTop(Window window) =>
        (int)Math.Round(((FrameworkElement)window.Content).PointToScreen(new Point(0, 0)).Y) - MonitorLayout.GetBounds(new WindowInteropHelper(window).Handle).Top;

    private static void WithWindow(Action<MainWindow, Func<string, WorkspaceTab>> act)
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-home-");
        var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        ConnectionProfile[] profiles =
        [
            new() { Name = "Alpha", Host = "alpha.example.test", Group = "Sydney/Production" },
            new() { Name = "Bravo", Host = "bravo.example.test", Group = "Sydney/Production" },
            new() { Name = "Charlie", Host = "charlie.example.test", Group = "Sydney" },
            new() { Name = "Delta", Host = "delta.example.test", Group = "Melbourne" }
        ];
        store.Save(profiles);
        var settings = new AppSettingsStore(Path.Combine(folder.FullName, "settings.json"));
        settings.Save(new AppSettings { Appearance = "Light", FavoriteProfileIds = [profiles[0].Id], MainWindow = WindowPlacementSettings.CenteredOn(MonitorLayout.GetMonitors()[0], 1200, 760) });
        var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        var tabs = Find<TabControl>(window, "WorkspaceTabs");
        window.Show();
        Idle(window);
        try
        {
            act(window, name =>
            {
                var identity = new SessionIdentity(Guid.NewGuid(), window.Profiles.Single(profile => profile.Name == name).Id, name, $"{name.ToLowerInvariant()}.example.test", 3389, "", "");
                var tab = new WorkspaceTab(identity, null!) { View = new SessionView() };
                tab.Container = new TabItem
                {
                    Header = typeof(MainWindow).GetMethod("CreateTabHeader", NonPublicInstance)!.Invoke(window, [tab, identity]),
                    Content = tab.View, Tag = tab, Style = (Style)window.FindResource("WorkspaceTabItem")
                };
                window.Tabs.Add(tab);
                tabs.Items.Add(tab.Container);
                tabs.SelectedItem = tab.Container;
                Idle(window);
                return tab;
            });
        }
        finally
        {
            window.Tabs.Clear();
            while (tabs.Items.Count > 1) tabs.Items.RemoveAt(1);
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static void Close(MainWindow window, WorkspaceTab tab) =>
        typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(window, [tab, false]);

    private static List<string> Names(ListBox list) => [.. list.Items.OfType<ConnectionProfile>().Select(profile => profile.Name)];

    private static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"Home check failed: {name} is missing.");

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    private static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"Home check failed: {scenario}.");
    }
}
