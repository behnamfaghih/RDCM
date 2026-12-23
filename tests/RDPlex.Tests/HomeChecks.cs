using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using DragDropEffects = System.Windows.DragDropEffects;
using ListBox = System.Windows.Controls.ListBox;
using Point = System.Windows.Point;
using Rectangle = System.Drawing.Rectangle;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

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
            bool Gone(TabItem item) => item.Clip is System.Windows.Media.RectangleGeometry { Rect.Width: 0 };
            bool OnlyWhole() => window.Tabs.Where(tab => !Gone(tab.Container)).Select(tab => Place(tab.Container)).All(place => place.Right <= Place(home).Right + 1 || place.Left >= panel.ViewportWidth - 1 ||
                (place.Left >= Place(home).Right - 1 && place.Right <= panel.ViewportWidth + 1));
            Check(OnlyWhole(), "a full strip shows only whole tabs, scrolled to its end");
            var usual = window.Width;
            foreach (var width in new[] { 900, 1180, 1010, usual })
            {
                window.Width = width;
                Idle(window);
                Check(OnlyWhole() && Place(last.Container).Left >= Place(home).Right - 1 && Place(last.Container).Right <= panel.ViewportWidth + 1,
                    $"the chosen tab stays in view when the window becomes {width} wide ({Place(last.Container)} of {panel.ViewportWidth})");
            }
            // Every tab starts and ends on a whole pixel, at any scale: the outline of one that ended between two lost its last line.
            foreach (var dpi in new[] { 120, 168 })
            {
                LayoutAuditWindows.SetDpi(window, dpi);
                for (var width = 900; width <= 1200; width += 13)
                {
                    window.Width = width;
                    Idle(window);
                    var cut = LayoutAudit.Problems(panel).Where(problem => problem.StartsWith("border cut", StringComparison.Ordinal)).ToArray();
                    Check(cut.Length == 0 && OnlyWhole(), $"the tabs are whole at {dpi * 100 / 96}% in a window {width} wide ({string.Join(" | ", cut)})");
                }
            }
            LayoutAuditWindows.SetDpi(window, 96);
            window.Width = usual;
            Idle(window);
            Check(last.View!.StateMessage.FontWeight == FontWeights.Normal, "the chosen tab's name is semibold, and its page isn't");
            panel.MouseWheelUp();
            Idle(window);
            Check(OnlyWhole() && (Gone(last.Container) || Place(last.Container).Left >= panel.ViewportWidth - 1) && !Gone(window.Tabs[^2].Container), "the wheel scrolls by one whole tab");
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

    /// <summary>What a row does on Home: its Connect button, the search's highlights, the narrow layout and dropping rows on a group.</summary>
    public static void Rows()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        WithWindow((window, _) =>
        {
            var failed = new List<string>();
            void Expect(bool okay, string scenario) { if (!okay) failed.Add(scenario); }
            var list = Find<ListBox>(window, "ConnectionsList");
            T Part<T>(string connection, string name) where T : FrameworkElement
            {
                var profile = window.Profiles.Single(item => item.Name == connection);
                list.ScrollIntoView(profile);
                Idle(window);
                return Descendants<T>(list.ItemContainerGenerator.ContainerFromItem(profile)).Single(part => part.Name == name);
            }

            // The search marks what matched, in the name and in the address (in its own column, which a wide window has).
            window.Width = 1280;
            var search = Find<TextBox>(window, "SearchBox");
            search.Text = "alph";
            Idle(window);
            string Marked(TextBlock block) => string.Concat(block.Inlines.OfType<Run>().Where(run => run.FontWeight == FontWeights.Bold).Select(run => run.Text));
            Expect(Marked(Part<TextBlock>("Alpha", "HomeName")) == "Alph" && Marked(Part<TextBlock>("Alpha", "HomeAddress")) == "" , "a search marks its match in the name");
            search.Text = "127.0";
            Idle(window);
            Expect(Part<TextBlock>("Alpha", "HomeAddress") is { IsVisible: true } address && Marked(address) == "127.0", "a search marks its match in the address");

            // A narrow window: the address goes under the name, and both are whole and marked.
            window.Width = window.MinWidth;
            Idle(window);
            var below = Part<TextBlock>("Alpha", "HomeAddressBelow");
            Expect(window.IsNarrowHome && below.IsVisible && !Part<TextBlock>("Alpha", "HomeAddress").IsVisible && Marked(below) == "127.0", "in a narrow window the address is under the name, still marked");

            // A laptop's window (1920 x 1080 at 175% is 1097 wide) has the address there too, and still shows the group.
            window.Width = 1097;
            Idle(window);
            var name = Part<TextBlock>("Alpha", "HomeName");
            Expect(below.IsVisible && !Part<TextBlock>("Alpha", "HomeAddress").IsVisible && Part<TextBlock>("Alpha", "HomeGroup").IsVisible && ((FrameworkElement)name.Parent).ActualWidth >= 180,
                $"in a laptop's window a name has room for 'Domain controller 01', with the address below it ({((FrameworkElement)name.Parent).ActualWidth:0})");
            window.Width = 1280;
            search.Text = "";
            Idle(window);
            Expect(!window.IsNarrowHome && Part<TextBlock>("Alpha", "HomeAddress").IsVisible && !Part<TextBlock>("Alpha", "HomeAddressBelow").IsVisible, "in a wide window it has its own column again");

            // Rows dropped on a group are moved there, after the review.
            var groups = Find<ListBox>(window, "GroupsList");
            ListBoxItem Group(string path) => (ListBoxItem)groups.ItemContainerGenerator.ContainerFromItem(groups.Items.Cast<HomeGroup>().Single(group => group.Path == path));
            var dragged = new System.Windows.DataObject(MainWindow.ProfileDragFormat, new[] { window.Profiles.Single(profile => profile.Name == "Alpha").Id });
            Expect(GroupDragChecks.Drag(Group("Sydney/Production"), DragDrop.DragOverEvent, dragged).Effects == DragDropEffects.None, "a group refuses a connection that is already in it");
            Expect(GroupDragChecks.Drag(Group("Melbourne"), DragDrop.DragOverEvent, dragged).Effects == DragDropEffects.Move && UiAssist.GetIsDropTarget(Group("Melbourne")), "another group accepts it and is marked");
            GroupDragChecks.Drag(Group("Melbourne"), DragDrop.DragLeaveEvent, dragged);
            Expect(!UiAssist.GetIsDropTarget(Group("Melbourne")), "leaving the group takes the mark away");
            GroupTreeChecks.Drive(window, () => GroupDragChecks.Drag(Group("Melbourne"), DragDrop.DropEvent, dragged),
                dialog => GroupTreeChecks.Click(GroupTreeChecks.Expect<ProfileReviewDialog>(dialog), "ApplyButton"));
            Expect(window.Profiles.Single(profile => profile.Name == "Alpha").Group == "Melbourne", "the reviewed drop moves the connection");

            // Connect opens the row's own connection, whatever is selected.
            list.SelectedItem = window.Profiles.Single(profile => profile.Name == "Bravo");
            Idle(window);
            Part<Button>("Alpha", "RowConnectButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Idle(window);
            Expect(window.Tabs is [{ Identity.Name: "Alpha" } opened] && ReferenceEquals(Find<TabControl>(window, "WorkspaceTabs").SelectedItem, opened.Container), "a row's Connect opens it in a tab");
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (window.Tabs.Any(tab => tab.Session.HasActiveSession) && DateTime.UtcNow < deadline) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));

            // A tab's page is its logical child, so what happens there reaches the tab too.
            if (window.Tabs is [var only])
            {
                void MiddleClick(UIElement at) => at.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Middle) { RoutedEvent = UIElement.MouseUpEvent });
                MiddleClick(only.View!.StateTitle);
                Expect(window.Tabs.Contains(only), "a middle click on a session's page leaves its tab open");
                MiddleClick((UIElement)only.Container.Header);
                Expect(!window.Tabs.Contains(only), "a middle click on the tab closes it");
            }
            foreach (var tab in window.Tabs.ToArray()) Close(window, tab);
            Report(failed);
        }, "127.0.0.1", ((IPEndPoint)reserved.LocalEndPoint!).Port);
    }

    /// <summary>What the user chose stays chosen between Home and the list beside a session.</summary>
    public static void Kept()
    {
        WithWindow((window, open) =>
        {
            var failed = new List<string>();
            void Expect(bool okay, string scenario) { if (!okay) failed.Add(scenario); }
            var list = Find<ListBox>(window, "ConnectionsList");
            var groups = Find<ListBox>(window, "GroupsList");
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            void ChooseGroup(string path)
            {
                groups.SelectedItem = groups.Items.Cast<HomeGroup>().Single(group => group.Path == path);
                Idle(window);
            }

            // Filters are added to the chosen group.
            ChooseGroup("Sydney");
            GroupTreeChecks.Drive(window, () => commands.Get("view.filters").Execute(), dialog =>
            {
                Find<ComboBox>(dialog, "FilterGroupBox").SelectedItem = "Sydney/Production";
                GroupTreeChecks.Click(dialog, "ApplyFiltersButton");
            });
            Expect((groups.SelectedItem as HomeGroup)?.Path == "Sydney" && Names(list).SequenceEqual(["Alpha", "Bravo"]), $"adding a filter keeps the chosen group ({(groups.SelectedItem as HomeGroup)?.Path}: {string.Join(", ", Names(list))})");
            Find<TextBox>(window, "SearchBox").Text = "";

            // A view saved now has the group in it.
            GroupTreeChecks.Drive(window, () => commands.Get("view.saved").Execute(), dialog =>
            {
                var current = (SavedView)typeof(SavedViewsDialog).GetField("_current", NonPublicInstance)!.GetValue(dialog)!;
                Expect(current.Search == "group:\"Sydney\"", $"the view to save includes the chosen group ({current.Search})");
                dialog.Close();
            });

            // A saved view replaces the group, beside a session too, where All is already the chosen section.
            groups.SelectedIndex = -1;
            ChooseGroup("Sydney");
            var first = open("Alpha");
            typeof(MainWindow).GetMethod("OpenSavedView", NonPublicInstance)!.Invoke(window, [new SavedView(Guid.NewGuid(), "Only Delta", "delta", ConnectionListMode.All)]);
            Idle(window);
            Expect(Names(list).SequenceEqual(["Delta"]) && Find<TextBlock>(window, "CurrentSavedViewText").Text == "View: Only Delta", $"beside a session a saved view filters the list ({string.Join(", ", Names(list))})");
            typeof(MainWindow).GetMethod("ClearDiscoverySearch", NonPublicInstance)!.Invoke(window, null);
            Idle(window);
            Expect(list.Items.Count == 4, "leaving the view shows everything");
            // With the list hidden, its result would be too.
            commands.Get("view.sidebar").Execute();
            typeof(MainWindow).GetMethod("OpenSavedView", NonPublicInstance)!.Invoke(window, [new SavedView(Guid.NewGuid(), "Only Delta", "delta", ConnectionListMode.All)]);
            Idle(window);
            Expect(list.IsVisible && Names(list).SequenceEqual(["Delta"]), "opening a saved view shows a hidden list");
            typeof(MainWindow).GetMethod("ClearDiscoverySearch", NonPublicInstance)!.Invoke(window, null);
            Idle(window);

            // The width given to the list by dragging its edge.
            var column = Find<ColumnDefinition>(window, "ProfileColumn");
            column.Width = new GridLength(400);
            Idle(window);
            commands.Get("view.home").Execute();
            Idle(window);
            Find<TabControl>(window, "WorkspaceTabs").SelectedItem = first.Container;
            Idle(window);
            Expect(Math.Abs(column.ActualWidth - 400) < 1, $"the list beside a session keeps its width after a visit to Home ({column.ActualWidth})");
            column.Width = new GridLength(440);
            Idle(window);
            typeof(MainWindow).GetMethod("SetAppearance", NonPublicInstance)!.Invoke(window, ["Dark"]);
            Idle(window);
            Expect(Math.Abs(column.ActualWidth - 440) < 1, $"the list keeps the width it was dragged to when the theme changes ({column.ActualWidth})");

            // Many pinned views scroll; they don't push the connections out.
            var pins = Find<FrameworkElement>(window, "PinnedViewsScroller");
            typeof(MainWindow).GetField("_savedViews", NonPublicInstance)!.SetValue(window, Enumerable.Range(1, 10).Select(index => new SavedView(Guid.NewGuid(), $"View {index}", "", ConnectionListMode.All)).ToList());
            typeof(MainWindow).GetMethod("SetPinnedViews", NonPublicInstance)!.Invoke(window,
                [((IEnumerable<SavedView>)typeof(MainWindow).GetField("_savedViews", NonPublicInstance)!.GetValue(window)!).Select(view => view.Id), ""]);
            window.Height = window.MinHeight;
            Idle(window);
            Expect(pins.IsVisible && pins.ActualHeight < 140 && list.ActualHeight > 120, $"ten pinned views leave room for the connections (pins {pins.ActualHeight}, list {list.ActualHeight})");

            // A connection edited while its tab is open: after it reconnects, its toolbar names the computer it is on.
            var edited = first.Identity with { Name = "Alpha two", Host = "alpha2.example.test" };
            typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(window, [first, new RdpSessionSnapshot(1, RdpSessionState.Disconnected, RdpEndReason.None, "Disconnected", null, edited)]);
            Idle(window);
            Expect(first.View!.SessionName.Text == "Alpha two" && first.View.SessionAddress.Text.Contains("alpha2.example.test", StringComparison.Ordinal),
                $"the session toolbar names the computer the session is on ({first.View.SessionName.Text}{first.View.SessionAddress.Text})");
            Report(failed);
        });
    }

    /// <summary>The keyboard: Tab leaves the tabs for the page, and the arrow keys go between them.</summary>
    public static void Keyboard()
    {
        WithWindow((window, open) =>
        {
            var failed = new List<string>();
            void Expect(bool okay, string scenario) { if (!okay) failed.Add(scenario); }
            var tabs = Find<TabControl>(window, "WorkspaceTabs");
            var home = Find<TabItem>(window, "HomeTab");
            window.Activate();
            var first = open("Alpha");
            var second = open("Bravo");
            tabs.SelectedItem = home;
            Idle(window);
            Expect(home.Focus() && home.IsKeyboardFocused, "Home's tab takes focus");
            home.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Idle(window);
            Expect(ReferenceEquals(tabs.SelectedItem, home) && System.Windows.Input.Keyboard.FocusedElement is not TabItem, $"Tab on Home's tab goes on to the page, not into a session ({Where()})");
            home.Focus();
            home.MoveFocus(new TraversalRequest(FocusNavigationDirection.Right));
            Idle(window);
            Expect(ReferenceEquals(tabs.SelectedItem, first.Container), $"the right arrow key goes to the next tab ({Where()})");
            tabs.SelectedItem = second.Container;
            Idle(window);
            Find<Button>(window, "CommandPaletteButton").Focus();
            Shift(Find<Button>(window, "CommandPaletteButton"));
            for (var step = 0; step < 60 && System.Windows.Input.Keyboard.FocusedElement is UIElement stop and not TabItem; step++) Shift(stop);
            Expect(ReferenceEquals(tabs.SelectedItem, second.Container) && ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, second.Container), $"Shift+Tab back into the tabs stays on the chosen one ({Where()})");

            // In a full strip the arrow keys reach the tabs that have scrolled out of view, one after the other.
            WorkspaceTab last = second;
            for (var count = 0; count < 10; count++) last = open("Charlie");
            void Arrow(Key way)
            {
                (System.Windows.Input.Keyboard.FocusedElement as UIElement)?.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, way) { RoutedEvent = UIElement.KeyDownEvent });
                Idle(window);
            }
            last.Container.Focus();
            for (var back = window.Tabs.Count - 2; back >= 0; back--)
            {
                Arrow(Key.Left);
                Expect(ReferenceEquals(tabs.SelectedItem, window.Tabs[back].Container), $"the left arrow key goes to tab {back + 1} of {window.Tabs.Count} ({Where()})");
            }
            Arrow(Key.Left);
            Expect(ReferenceEquals(tabs.SelectedItem, home), $"and then to Home ({Where()})");
            for (var next = 0; next < window.Tabs.Count; next++)
            {
                Arrow(Key.Right);
                Expect(ReferenceEquals(tabs.SelectedItem, window.Tabs[next].Container), $"the right arrow key goes to tab {next + 1} of {window.Tabs.Count} ({Where()})");
            }

            // With one session Ctrl+Tab has nowhere to go, and doesn't leave it for Home as WPF's own tabs would.
            foreach (var other in window.Tabs.Where(item => item != first).ToArray()) { window.Tabs.Remove(other); tabs.Items.Remove(other.Container); }
            tabs.SelectedItem = first.Container;
            Idle(window);
            window.ShortcutModifiers = () => ModifierKeys.Control;
            var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Tab) { RoutedEvent = UIElement.PreviewKeyDownEvent };
            first.Container.RaiseEvent(key);
            Expect(key.Handled && ReferenceEquals(tabs.SelectedItem, first.Container), "Ctrl+Tab with one session stays on it");

            Report(failed);

            static void Shift(UIElement from) => from.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
            string Where() => $"{(tabs.SelectedItem as TabItem)?.Tag switch { WorkspaceTab tab => tab.Identity.Name, _ => "Home" }}, focus on {System.Windows.Input.Keyboard.FocusedElement?.GetType().Name} {(System.Windows.Input.Keyboard.FocusedElement as FrameworkElement)?.Name}";
        });
    }

    private static void Report(List<string> failed) => Check(failed.Count == 0, string.Join("; ", failed));

    /// <summary>Several connections are chosen together: their number and what can be done with them stand above the list.</summary>
    public static void Selection()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        WithWindow((window, _) =>
        {
            var failed = new List<string>();
            void Expect(bool okay, string scenario) { if (!okay) failed.Add(scenario); }
            var list = Find<ListBox>(window, "ConnectionsList");
            var tools = Find<FrameworkElement>(window, "SelectionTools");
            var filters = Find<Button>(window, "ConnectionFiltersButton");
            var count = Find<TextBlock>(window, "SelectionCountText");
            var tabs = Find<TabControl>(window, "WorkspaceTabs");
            Button[] RowButtons() => [.. list.SelectedItems.Cast<ConnectionProfile>().SelectMany(profile => Descendants<Button>(list.ItemContainerGenerator.ContainerFromItem(profile))).Where(button => button is { IsVisible: true, IsHitTestVisible: true })];
            list.SelectedIndex = 0;
            Idle(window);
            Expect(!tools.IsVisible && filters.IsVisible && RowButtons().Length == 3, $"one chosen connection has its own buttons, and the list its tools ({RowButtons().Length})");

            foreach (var index in new[] { 1, 2 }) list.SelectedItems.Add(list.Items[index]);
            Idle(window);
            var (connect, edit, more) = (Find<Button>(window, "ConnectSelectedButton"), Find<Button>(window, "EditSelectedButton"), Find<Button>(window, "MoreSelectedButton"));
            Expect(count.IsVisible && count.Text == "3 selected" && tools.IsAncestorOf(count) && connect.IsVisible && edit.IsVisible && more.IsVisible && !filters.IsVisible,
                "with three chosen, Connect, Edit and … stand beside their number");
            Expect(new[] { connect, edit, more }.Select(AutomationProperties.GetName).SequenceEqual(
                ["Connect to all 3 selected connections", "Edit 3 selected connections together", "More actions for 3 selected connections"]), "their names say that they act on all three");
            Expect(RowButtons().Length == 0, $"no chosen row offers something for itself alone ({RowButtons().Length} buttons)");
            more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Idle(window);
            Expect(list.ContextMenu is { IsOpen: true } menu && ReferenceEquals(menu.PlacementTarget, more) && list.SelectedItems.Count == 3, "… opens the list's menu below it, for all three");
            list.ContextMenu!.IsOpen = false;
            Idle(window);

            // The buttons stay, and so does the keyboard on them, when all three are changed and when that is undone.
            string Where() => $"{System.Windows.Input.Keyboard.FocusedElement}";
            string? shown = null;
            GroupTreeChecks.Drive(window, () => edit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), dialog =>
            {
                shown = dialog.GetType().Name;
                dialog.Close();
            });
            Expect(shown == nameof(BulkEditDialog), $"Edit opens the dialog for editing them together ({shown})");
            var groups = Find<ListBox>(window, "GroupsList");
            var melbourne = (ListBoxItem)groups.ItemContainerGenerator.ContainerFromItem(groups.Items.Cast<HomeGroup>().Single(group => group.Path == "Melbourne"));
            var dragged = new System.Windows.DataObject(MainWindow.ProfileDragFormat, list.SelectedItems.Cast<ConnectionProfile>().Select(profile => profile.Id).ToArray());
            window.Activate();
            edit.Focus();
            GroupTreeChecks.Drive(window, () => GroupDragChecks.Drag(melbourne, DragDrop.DropEvent, dragged),
                dialog => GroupTreeChecks.Click(GroupTreeChecks.Expect<ProfileReviewDialog>(dialog), "ApplyButton"));
            Idle(window);
            Expect(window.Profiles.Count(profile => profile.Group == "Melbourne") == 4 && list.SelectedItems.Count == 3 && edit.IsKeyboardFocused, $"after a change to all three they are still chosen and the keyboard is still on Edit ({Where()})");
            ((CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!).Get("connection.undo").Execute();
            Idle(window);
            Expect(window.Profiles.Count(profile => profile.Group == "Melbourne") == 1 && list.SelectedItems.Count == 3 && System.Windows.Input.Keyboard.FocusedElement is ListBoxItem { IsSelected: true },
                $"after undoing it they are still chosen and the keyboard is on one of them ({Where()})");
            connect.Focus();
            connect.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Idle(window);
            Expect(window.Tabs.Count == 3, $"Connect opens all three ({window.Tabs.Count})");

            // Beside a session the list has no room for words: the number stays in its own line, and the buttons are icons.
            Expect(!window.IsHomeShown && count.IsVisible && !tools.IsAncestorOf(count) && connect.IsVisible && UiAssist.GetIconOnly(connect) && UiAssist.GetIconOnly(edit) && !filters.IsVisible,
                "the list beside a session has them too, as icons");
            connect.Focus();
            while (list.SelectedItems.Count > 1) list.SelectedItems.RemoveAt(1);
            Idle(window);
            Expect(!tools.IsVisible && filters.IsVisible && System.Windows.Input.Keyboard.FocusedElement is ListBoxItem { IsSelected: true }, $"with one left, the list's tools are back and the keyboard is on that row ({Where()})");
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (window.Tabs.Any(tab => tab.Session.HasActiveSession) && DateTime.UtcNow < deadline) LiveLabChecks.Pump(TimeSpan.FromMilliseconds(100));
            foreach (var tab in window.Tabs.ToArray()) Close(window, tab);

            // Removing all that are chosen leaves nothing to put the keyboard on in the list.
            tabs.SelectedItem = Find<TabItem>(window, "HomeTab");
            list.SelectAll();
            Idle(window);
            more.Focus();
            GroupTreeChecks.Drive(window, () => ((CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!).Get("connection.remove").Execute(),
                dialog => GroupTreeChecks.Click(GroupTreeChecks.Expect<ProfileReviewDialog>(dialog), "ApplyButton"));
            Idle(window);
            Expect(window.Profiles.Count == 0 && System.Windows.Input.Keyboard.FocusedElement is UIElement { IsVisible: true } and not ListBox, $"after removing all of them the keyboard is where it can be seen ({window.Profiles.Count} left, {Where()})");
            Report(failed);
        }, "127.0.0.1", ((IPEndPoint)reserved.LocalEndPoint!).Port);
    }

    /// <summary>Tabs whose names start alike can be told apart when they're narrow.</summary>
    public static void TabNames()
    {
        static string Shown(string name, double width)
        {
            var label = new TabName { FullName = name };
            label.Measure(new System.Windows.Size(width, 40));
            Check(AutomationProperties.GetName(label.Child) == name, "a screen reader always gets the whole name");
            var whole = new TextBlock { Text = name };
            whole.Measure(new System.Windows.Size(double.PositiveInfinity, 40));
            Check(label.IsShortened == whole.DesiredSize.Width > width, $"the tab knows whether '{name}' is whole in {width}");
            // What is drawn, on its own and without a limit: a second ellipsis would take the end away again.
            var drawn = new TextBlock { Text = label.Text };
            drawn.Measure(new System.Windows.Size(double.PositiveInfinity, 40));
            Check(label.Text == name || drawn.DesiredSize.Width <= width + 0.5, $"'{label.Text}' needs {drawn.DesiredSize.Width:0.0} and has {width}");
            return label.Text;
        }
        Check(Shown("Payments application server 9", double.PositiveInfinity) == "Payments application server 9" && Shown("SQL 01", 100) == "SQL 01", "a name that fits is whole");
        var (nine, ten) = (Shown("Payments application server 9", 110), Shown("Payments application server 10", 110));
        Check(nine.StartsWith("Payments", StringComparison.Ordinal) && nine.EndsWith("… 9", StringComparison.Ordinal) && ten.EndsWith("… 10", StringComparison.Ordinal), $"a shortened name keeps its last word ({nine}, {ten})");
        Check(Shown("melbourne-production-gateway-02", 110) is var one && one.StartsWith("melb", StringComparison.Ordinal) && one.EndsWith("ay-02", StringComparison.Ordinal), "a name of one word keeps its last characters");
        var (gateway, database) = (Shown("Payments gateway", 66), Shown("Payments database", 66));
        Check(gateway.EndsWith("teway", StringComparison.Ordinal) && database.EndsWith("abase", StringComparison.Ordinal), $"when the last word doesn't fit, its last characters do ({gateway}, {database})");
        Check(Shown("Payments application server 9", 4) == "Payments application server 9", "with no room at all the name is left to the ordinary ellipsis");

        WithWindow((window, open) =>
        {
            var tab = open("Alpha");
            string Tip() => (string)typeof(MainWindow).GetMethod("SessionToolTip", NonPublicInstance)!.Invoke(window, [tab])!;
            Check(!Tip().Contains("Alpha", StringComparison.Ordinal), $"a tab that shows its whole name doesn't repeat it in its tooltip ({Tip()})");
            tab.HeaderLabel.FullName = "Payments application server in the second data centre 9";
            Idle(window);
            Check(tab.HeaderLabel.IsShortened && tab.HeaderLabel.Text.EndsWith("… 9", StringComparison.Ordinal) && Tip().StartsWith(tab.HeaderLabel.FullName + "\n", StringComparison.Ordinal),
                $"a shortened name is whole in the tab's tooltip ({tab.HeaderLabel.Text}; {Tip()})");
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

            // A taskbar that hides itself comes back when the pointer reaches its edge, so the window leaves that edge a line.
            var edges = TitleBarFrame.AutoHideEdges;
            Rectangle Client()
            {
                Frame(window).Update();
                Idle(window);
                GetClientRect(handle, out var size);
                return new Rectangle(0, 0, size.Right, size.Bottom);
            }
            try
            {
                TitleBarFrame.AutoHideEdges = _ => [];
                var whole = Client();
                TitleBarFrame.AutoHideEdges = _ => [3];
                var bottom = Client();
                TitleBarFrame.AutoHideEdges = _ => [0, 2];
                var sides = Client();
                Check(bottom.Height == whole.Height - 2 && bottom.Width == whole.Width && sides.Width == whole.Width - 4 && sides.Height == whole.Height,
                    $"a maximised window leaves an auto-hide taskbar's edge free ({whole.Size}, bottom {bottom.Size}, sides {sides.Size})");
            }
            finally
            {
                TitleBarFrame.AutoHideEdges = edges;
            }
            Client();
            window.WindowState = WindowState.Normal;
            Idle(window);
            Check(ClientTop(window) == 0, "restored, it starts at the window's top edge again");

            TitleBarFrame.Disabled = true;
            try
            {
                Frame(window).Update();
                Idle(window);
                Check(!Frame(window).IsActive && ClientTop(window) > 0 && Find<FrameworkElement>(window, "StripActions").IsVisible &&
                      strip.Margin.Right == 0 && !Find<FrameworkElement>(window, "StripIcon").IsVisible, "in High Contrast Windows' title bar is back, with the tabs below it across the whole width and the icon only in the title bar");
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
    private struct ClientSize { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out ClientSize size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    private static int HitTest(IntPtr handle, Point at) =>
        (int)SendMessage(handle, 0x0084, IntPtr.Zero, (IntPtr)(((int)Math.Round(at.Y) << 16) | ((int)Math.Round(at.X) & 0xFFFF)));

    private static TitleBarFrame Frame(MainWindow window) => (TitleBarFrame)typeof(MainWindow).GetField("_titleBar", NonPublicInstance)!.GetValue(window)!;

    /// <summary>How far below the window's top edge its content starts, in physical pixels.</summary>
    private static int ClientTop(Window window) =>
        (int)Math.Round(((FrameworkElement)window.Content).PointToScreen(new Point(0, 0)).Y) - MonitorLayout.GetBounds(new WindowInteropHelper(window).Handle).Top;

    internal static void WithWindow(Action<MainWindow, Func<string, WorkspaceTab>> act, string? host = null, int port = 3389,
        Action<ConnectionProfile[], AppSettings>? prepare = null)
    {
        var folder = Directory.CreateTempSubdirectory("rdplex-home-");
        var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        ConnectionProfile[] profiles =
        [
            new() { Name = "Alpha", Host = host ?? "alpha.example.test", Port = port, Group = "Sydney/Production" },
            new() { Name = "Bravo", Host = host ?? "bravo.example.test", Port = port, Group = "Sydney/Production" },
            new() { Name = "Charlie", Host = host ?? "charlie.example.test", Port = port, Group = "Sydney" },
            new() { Name = "Delta", Host = host ?? "delta.example.test", Port = port, Group = "Melbourne" }
        ];
        var preferences = new AppSettings { Appearance = "Light", FavoriteProfileIds = [profiles[0].Id], MainWindow = WindowPlacementSettings.CenteredOn(MonitorLayout.GetMonitors()[0], 1200, 760) };
        prepare?.Invoke(profiles, preferences);
        store.Save(profiles);
        var settings = new AppSettingsStore(Path.Combine(folder.FullName, "settings.json"));
        settings.Save(preferences);
        var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        LayoutAuditWindows.AllowAnySize(window);
        var tabs = Find<TabControl>(window, "WorkspaceTabs");
        window.Show();
        (window.Width, window.Height) = (1200, 760);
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

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    internal static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Check(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"Home check failed: {scenario}.");
    }
}
