using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Point = System.Windows.Point;

/// <summary>
/// A17: drag connections from the list onto a group header to move them there, through the Move to group review. The
/// routed press, release, drag-over and drop events are raised on the real list; the OS drag loop itself (DoDragDrop)
/// can't run in the checks. Synthetic profiles in a temporary folder only.
/// </summary>
internal static class GroupDragChecks
{
    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a17-");
        var path = Path.Combine(folder.FullName, "connections.json");
        var profiles = new ProfileStore(path);
        profiles.Save([
            new ConnectionProfile { Name = "Web 1", Host = "web1.example.test", Group = "Lab/Web" },
            new ConnectionProfile { Name = "Web 2", Host = "web2.example.test", Group = "Lab/Web" },
            new ConnectionProfile { Name = "DB", Host = "db.example.test", Group = "Lab" },
            new ConnectionProfile { Name = "Prod 1", Host = "prod1.example.test", Group = "Prod" },
        ]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false };
        window.Show();
        window.ShowConnections(home: false);
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            Idle(window);
            ConnectionProfile Named(string name) => window.Profiles.Single(profile => profile.Name == name);
            string[] Names(IEnumerable<ConnectionProfile> items) => items.Select(profile => profile.Name).ToArray();

            // Web 1 is selected first, so it is SelectedItem: the release must still drop Web 2. The press lands on a Run
            // of the row's name, as real hit testing reports it.
            Select(window, list, "Web 1", "Web 2");
            var web1 = Item(list, "Web 1");
            var name = NameRun(web1);
            var press = Raise(name, UIElement.PreviewMouseDownEvent);
            Idle(window);
            Require(press.Handled && list.SelectedItems.Count == 2 && window.IsProfileDragPending,
                "A press on one of several selected connections is held (so the item doesn't collapse the selection), ready to drag them all.");
            Require(Names(window.DragSelection(Named("Web 1"))).SequenceEqual(new[] { "Web 1", "Web 2" }) &&
                    Names(window.DragSelection(Named("DB"))).SequenceEqual(new[] { "DB" }),
                "A drag takes the whole selection in list order when it starts on a selected connection, otherwise just that one.");
            Raise(name, UIElement.PreviewMouseUpEvent);
            Idle(window);
            Require(list.SelectedItems.Count == 1 && ReferenceEquals(list.SelectedItem, Named("Web 1")) && !window.IsProfileDragPending,
                "Releasing without a drag selects just that connection, as a click does.");

            Select(window, list, "Web 1", "Web 2");
            Raise(NameRun(Item(list, "Web 2")), UIElement.PreviewMouseDownEvent);
            list.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
            Require(!window.IsProfileDragPending && list.SelectedItems.Count == 2,
                "A press whose release happens outside the list is forgotten, and the selection stays as it was.");

            var tabsBefore = window.Tabs.Count;
            Select(window, list, "DB");
            DoubleClick(NameRun(Item(list, "DB")));
            Idle(window);
            Require(window.Tabs.Count == tabsBefore + 1,
                "Double-clicking a connection's name opens it (the name is a Run, which has no visual parent).");

            Raise(GroupHeader(list, "Prod"), UIElement.PreviewMouseDownEvent);
            Require(!window.IsProfileDragPending, "A press on a group header doesn't start a connection drag.");
            Raise(GroupHeader(list, "Prod"), UIElement.PreviewMouseUpEvent);

            Select(window, list, "Web 1", "Web 2");
            var dragged = new DataObject(MainWindow.ProfileDragFormat, new[] { Named("Web 1").Id, Named("Web 2").Id });
            var over = Drag(GroupHeader(list, "Lab/Web"), DragDrop.DragOverEvent, dragged);
            Require(over.Handled && over.Effects == DragDropEffects.None && !UiAssist.GetIsDropTarget(GroupHeader(list, "Lab/Web")),
                "A group header refuses connections that are all already in it.");
            var prod = GroupHeader(list, "Prod");
            var restingBorder = ((Border)prod.Template.FindName("DropOutline", prod)).BorderThickness;
            var restingPadding = ((Border)prod.Template.FindName("Chrome", prod)).Padding;
            over = Drag(prod, DragDrop.DragOverEvent, dragged);
            var chrome = (Border)prod.Template.FindName("Chrome", prod);
            var outline = (Border)prod.Template.FindName("DropOutline", prod);
            Idle(window);
            Require(over.Handled && over.Effects == DragDropEffects.Move && UiAssist.GetIsDropTarget(prod) &&
                    Equals(outline.BorderBrush, window.FindResource("FocusStrokeBrush")) && !outline.IsHitTestVisible &&
                    !Equals(chrome.Background, window.FindResource("SelectedBackground")) && outline.BorderThickness == restingBorder &&
                    restingBorder.Left >= 2 && chrome.BorderThickness == default && chrome.Padding == restingPadding &&
                    restingPadding == new Thickness(6, 0, 8, 0),
                "Another group's header accepts the drop and is outlined with the focus stroke, its text colours and layout unchanged.");
            Drag(prod, DragDrop.DragLeaveEvent, dragged);
            Require(!UiAssist.GetIsDropTarget(prod), "Leaving the header removes the highlight.");
            Require(Drag(Item(list, "DB"), DragDrop.DragOverEvent, dragged).Effects == DragDropEffects.None,
                "A connection row isn't a drop target.");
            Require(Drag(prod, DragDrop.DragOverEvent, new DataObject(MainWindow.ProfileDragFormat, new[] { Guid.NewGuid() })).Effects ==
                    DragDropEffects.None && !UiAssist.GetIsDropTarget(prod),
                "Connections that aren't in this window's list are refused.");
            var file = Path.Combine(folder.FullName, "server.rdp");
            Require(Drag(prod, DragDrop.DragOverEvent, new DataObject(DataFormats.FileDrop, new[] { file })).Effects == DragDropEffects.Copy,
                "Files dragged over a group header still reach the window's import.");
            Require(Drag(window, DragDrop.DragOverEvent, dragged).Effects == DragDropEffects.None,
                "Connections dragged anywhere but a group header can't be dropped.");

            var pointsBefore = profiles.GetRecoveryPoints().Count;
            GroupTreeChecks.Drive(window, () => Drag(GroupHeader(list, "Prod"), DragDrop.DropEvent, dragged),
                dialog =>
                {
                    var review = GroupTreeChecks.Expect<ProfileReviewDialog>(dialog);
                    Require(Named("Web 1").Group == "Lab/Web" && !UiAssist.GetIsDropTarget(GroupHeader(list, "Prod")) &&
                            (review.Plan?.Summary ?? "").StartsWith("2 to move to", StringComparison.Ordinal),
                        $"The drop opens the Move to group review after the drag, with nothing changed yet ({review.Plan?.Summary}).");
                    GroupTreeChecks.Click(review, "ApplyButton");
                });
            Require(Named("Web 1").Group == "Prod" && Named("Web 2").Group == "Prod" && Named("DB").Group == "Lab" &&
                    new ProfileStore(path).Load().Count(profile => profile.Group == "Prod") == 3 &&
                    profiles.GetRecoveryPoints().Count > pointsBefore,
                "Apply moves the dragged connections, saves them and keeps a recovery point.");
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    internal static DragEventArgs Drag(UIElement target, RoutedEvent routedEvent, IDataObject data)
    {
        var constructor = typeof(DragEventArgs).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)], null)!;
        var args = (DragEventArgs)constructor.Invoke(
            [data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move | DragDropEffects.Copy, target, new Point(1, 1)]);
        args.RoutedEvent = routedEvent;
        target.RaiseEvent(args);
        return args;
    }

    // The press and release tunnel as PreviewMouseDown and PreviewMouseUp; WPF raises the left-button events from them.
    private static MouseButtonEventArgs Raise(IInputElement element, RoutedEvent routedEvent)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = routedEvent };
        element.RaiseEvent(args);
        return args;
    }

    // WPF raises MouseDoubleClick from a MouseDown whose click count is 2; the count has no public setter.
    private static void DoubleClick(IInputElement element)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent };
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, 2);
        element.RaiseEvent(args);
    }

    private static System.Windows.Documents.Run NameRun(ListBoxItem item) =>
        Descendants<TextBlock>(item).First(text => text.Name == "RowName").Inlines.OfType<System.Windows.Documents.Run>().First();

    private static ListBoxItem Item(ListBox list, string name) =>
        Descendants<ListBoxItem>(list).Single(item => item.DataContext is ConnectionProfile profile && profile.Name == name);

    private static ToggleButton GroupHeader(ListBox list, string name) =>
        Descendants<ToggleButton>(list).Single(toggle =>
            toggle.TemplatedParent is Expander { DataContext: CollectionViewGroup { Name: string group } } && group == name);

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void Select(MainWindow window, ListBox list, params string[] names)
    {
        list.SelectedItems.Clear();
        foreach (var name in names) list.SelectedItems.Add(window.Profiles.Single(profile => profile.Name == name));
        Idle(window);
    }

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Group drag check failed: {message}");
    }
}
