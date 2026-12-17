using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;

/// <summary>A16: saved views pinned to the sidebar as one-click collections. Synthetic data; nothing connects.</summary>
internal static class PinnedViewChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>The settings member: omitted when empty, normalised, read back.</summary>
    public static void Settings()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a16-settings-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var store = new AppSettingsStore(path);
            store.Save(new AppSettings());
            Require(!File.ReadAllText(path).Contains("PinnedViews", StringComparison.Ordinal), "No pins write no member.");

            var ids = Enumerable.Range(0, AppSettings.MaxPinnedViews + 2).Select(_ => Guid.NewGuid()).ToList();
            var settings = new AppSettings { PinnedViews = [ids[0], ids[0], Guid.Empty, .. ids.Skip(1)] };
            settings.Normalize();
            Require(settings.PinnedViews!.SequenceEqual(ids.Take(AppSettings.MaxPinnedViews)),
                "Pins keep their order without empty or repeated ids, at most the limit.");
            store.Save(settings);
            Require(new AppSettingsStore(path).Load().PinnedViews!.SequenceEqual(ids.Take(AppSettings.MaxPinnedViews)),
                "Pins are saved and read back.");

            var none = new AppSettings { PinnedViews = [] };
            none.Normalize();
            Require(none.PinnedViews is null, "No pins are no member.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The sidebar's pinned views and the dialog's Pin to sidebar.</summary>
    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-a16-desktop-");
        var profilesPath = Path.Combine(folder.FullName, "connections.json");
        var settingsPath = Path.Combine(folder.FullName, "settings.json");
        new ProfileStore(profilesPath).Save([
            new ConnectionProfile { Name = "Web prod", Host = "web-prod.example.invalid", Tags = ["web"] },
            new ConnectionProfile { Name = "Database", Host = "db.example.invalid", Tags = ["sql"] }]);
        var prod = new SavedView(Guid.NewGuid(), "Prod servers", "prod", ConnectionListMode.All);
        var sql = new SavedView(Guid.NewGuid(), "SQL_hosts", "tag:sql", ConnectionListMode.All);
        new SavedViewStore(Path.Combine(folder.FullName, "savedviews.json")).Save([prod, sql]);
        new AppSettingsStore(settingsPath).Save(new AppSettings { PinnedViews = [sql.Id, Guid.NewGuid()] });
        var window = new MainWindow(new ProfileStore(profilesPath), new AppSettingsStore(settingsPath))
            { ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            Idle(window);
            var pinned = (ItemsControl)window.FindName("PinnedViewsList");
            var search = (TextBox)window.FindName("SearchBox");
            var buttons = Buttons(pinned);
            Require(pinned.IsVisible && buttons.Length == 1, $"The one pin whose view exists shows ({buttons.Length}).");
            var first = buttons[0];
            Require(Label(first) == "SQL_hosts" &&
                    AutomationProperties.GetName(first) == "SQL_hosts" &&
                    AutomationProperties.GetHelpText(first).Contains("tag:sql", StringComparison.Ordinal) &&
                    first.Focusable && AutomationProperties.GetName(pinned) == "Pinned saved views",
                $"A pinned view is a named button with its search as help; a pin whose view is gone is ignored " +
                $"({Label(first)}, {AutomationProperties.GetName(first)}, {AutomationProperties.GetHelpText(first)}, {first.Focusable}).");
            Require(KeyboardNavigation.GetTabNavigation(pinned) == KeyboardNavigationMode.Once &&
                    KeyboardNavigation.GetDirectionalNavigation(pinned) == KeyboardNavigationMode.Cycle,
                "The pins are one Tab stop with arrows between them.");

            ((IInvokeProvider)new ButtonAutomationPeer(first)).Invoke();
            Idle(window);
            Require(search.Text == "tag:sql" && ((TextBlock)window.FindName("CurrentSavedViewText")).Text == "View: SQL_hosts",
                "One click opens the view.");

            var show = typeof(MainWindow).GetMethod("ShowSavedViews", NonPublicInstance)!;
            DisplayPreferenceChecks.Modal<SavedViewsDialog>(window, () => show.Invoke(window, null), dialog =>
            {
                var list = (ListBox)dialog.FindName("SavedViewsList");
                var pin = (Button)dialog.FindName("PinViewButton");
                list.SelectedItem = list.Items.OfType<SavedView>().Single(view => view.Id == sql.Id);
                Require(Equals(pin.Content, "Un_pin from sidebar") && pin.IsEnabled, "A pinned view offers Unpin.");
                list.SelectedItem = list.Items.OfType<SavedView>().Single(view => view.Id == prod.Id);
                Require(Equals(pin.Content, "_Pin to sidebar") && pin.IsEnabled && pin.IsTabStop, "Another view offers Pin.");
                DisplayPreferenceChecks.Invoke(pin);
                Require(Equals(pin.Content, "Un_pin from sidebar") &&
                        ((TextBlock)dialog.FindName("SavedViewsStatus")).Text.Contains("pinned", StringComparison.Ordinal),
                    "Pinning says so.");
                dialog.Close();
            });
            Idle(window);
            Require(Buttons(pinned).Select(Label).SequenceEqual(["SQL_hosts", "Prod servers"]) &&
                    new AppSettingsStore(settingsPath).Load().PinnedViews!.SequenceEqual([sql.Id, prod.Id]),
                "Pins show in the order pinned and are saved, without the missing view's id.");
            var items = UIElementAutomationPeer.CreatePeerForElement(pinned)!.GetChildren()!.Select(child => child.GetName()).ToArray();
            var defects = AccessibilityAuditChecks.Audit(window);
            Require(defects.Length == 0 && items.SequenceEqual(["SQL_hosts", "Prod servers"]),
                $"Screen readers hear each pin's name, never record text: [{string.Join(", ", items)}] {string.Join("; ", defects)}");

            // Arrows move between the pins; Tab leaves the group.
            window.Activate();
            var pins = Buttons(pinned);
            pins[0].Focus();
            pins[0].MoveFocus(new TraversalRequest(FocusNavigationDirection.Right));
            Require(ReferenceEquals(FocusManager.GetFocusedElement(window), pins[1]), "Right arrow moves to the next pin.");
            pins[1].MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Require(FocusManager.GetFocusedElement(window) is not Button { DataContext: SavedView }, "Tab leaves the pins.");

            var target = Buttons(pinned)[0];
            target.ContextMenu.PlacementTarget = target;
            target.ContextMenu.IsOpen = true;
            Idle(window);
            var unpin = target.ContextMenu.Items.OfType<MenuItem>().Single();
            Require(Equals(unpin.Header, "_Unpin from sidebar"), "Each pin has Unpin on its context menu.");
            ((IInvokeProvider)new MenuItemAutomationPeer(unpin).GetPattern(PatternInterface.Invoke)!).Invoke();
            Idle(window);
            Require(Buttons(pinned).Select(Label).SequenceEqual(["Prod servers"]) &&
                    new AppSettingsStore(settingsPath).Load().PinnedViews!.SequenceEqual([prod.Id]),
                "Unpin removes the pin and saves.");
            Require(ReferenceEquals(FocusManager.GetFocusedElement(window), Buttons(pinned)[0]),
                $"Focus moves to the pin now in its place ({FocusManager.GetFocusedElement(window)}).");

            DisplayPreferenceChecks.Modal<SavedViewsDialog>(window, () => show.Invoke(window, null), dialog =>
            {
                var list = (ListBox)dialog.FindName("SavedViewsList");
                list.SelectedItem = list.Items.OfType<SavedView>().Single(view => view.Id == prod.Id);
                DisplayPreferenceChecks.Invoke((Button)dialog.FindName("PinViewButton"));
                dialog.Close();
            });
            Idle(window);
            Require(!pinned.IsVisible && new AppSettingsStore(settingsPath).Load().PinnedViews is null,
                "With nothing pinned the section is hidden and nothing is saved.");

            // At the limit, another view can't be pinned and the button says why; a pinned one can still be unpinned.
            var many = Enumerable.Range(0, AppSettings.MaxPinnedViews + 1)
                .Select(index => new SavedView(Guid.NewGuid(), $"View {index:00}", "", ConnectionListMode.All)).ToArray();
            var full = new SavedViewsDialog(new SavedViewStore(Path.Combine(folder.FullName, "many.json")), many, "", ConnectionListMode.All,
                many[^1].Id, [], [], [.. many.Take(AppSettings.MaxPinnedViews).Select(view => view.Id)]);
            var limited = (Button)full.FindName("PinViewButton");
            Require(!limited.IsEnabled && AutomationProperties.GetHelpText(limited).Contains("Unpin one first", StringComparison.Ordinal),
                "At the limit Pin is unavailable and says why.");
            ((ListBox)full.FindName("SavedViewsList")).SelectedItem = many[0];
            Require(limited.IsEnabled && Equals(limited.Content, "Un_pin from sidebar"), "A pinned view can still be unpinned at the limit.");
            full.Close();
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static Button[] Buttons(ItemsControl pinned)
    {
        pinned.UpdateLayout();
        return Enumerable.Range(0, pinned.Items.Count)
            .Select(index => pinned.ItemContainerGenerator.ContainerFromIndex(index))
            .Select(container => container is null ? null : Descendants<Button>(container).FirstOrDefault())
            .OfType<Button>().ToArray();
    }

    private static string Label(Button button) => ((TextBlock)button.Content).Text;

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T self) yield return self;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (var nested in Descendants<T>(VisualTreeHelper.GetChild(root, index))) yield return nested;
        }
    }

    private static void Idle(FrameworkElement window) =>
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, window.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Pinned view check failed: {message}");
    }
}
