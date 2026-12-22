using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Application = System.Windows.Application;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>S4 (C1): the first-run welcome in the empty workspace. Every host is fictional and all data is in %TEMP%.</summary>
internal static class FirstRunChecks
{
    private static readonly (string Name, string CommandId, string AccessibleName)[] ExpectedActions =
    [
        ("FirstRunImport", "connection.import", "Import connections…"),
        ("FirstRunNew", "connection.new", "New connection…"),
        ("FirstRunQuick", "connection.quick", "Quick Connect…")
    ];

    public static void RunAll(Action<string, Action> run)
    {
        run("first run: no preference records the welcome; it depends only on whether profiles exist", NoNewSetting);
    }

    // Each action is a card: its name in semibold, with what it does below.
    private static string Titled(Button button) =>
        ((DockPanel)button.Content).Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().First().Text;

    private static void NoNewSetting()
    {
        var names = typeof(AppSettings).GetProperties().Select(property => property.Name).ToList();
        Check(!names.Any(name => name.Contains("Welcome", StringComparison.OrdinalIgnoreCase) ||
                                 name.Contains("FirstRun", StringComparison.OrdinalIgnoreCase) ||
                                 name.Contains("Onboard", StringComparison.OrdinalIgnoreCase)),
            $"AppSettings should not gain a first-run preference: {string.Join(", ", names)}");
    }

    /// <summary>
    /// Desktop check: with no profiles the welcome offers Import, New connection and Quick Connect in reading and Tab order,
    /// each named and bound to its registry command; New connection's first saved profile hides it and keeps focus in the list.
    /// </summary>
    public static void Desktop()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-first-run-");
        MainWindow? window = null;
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            var settingsPath = Path.Combine(directory.FullName, "settings.json");
            window = new MainWindow(store, new AppSettingsStore(settingsPath)) { ShowInTaskbar = false };
            window.Show();
            window.Activate();
            window.UpdateLayout();

            var welcome = Find<FrameworkElement>(window, "FirstRunWelcome");
            var home = Find<FrameworkElement>(window, "ConnectionsPage");
            var actions = Find<Panel>(window, "FirstRunActions");
            var title = Find<TextBlock>(window, "FirstRunTitle");
            Check(window.Profiles.Count == 0 && welcome.IsVisible && home.Visibility == Visibility.Collapsed,
                "With no profiles Home shows the welcome instead of an empty list.");
            Check(title.Text == "Welcome to RDPlex" &&
                  AutomationProperties.GetHeadingLevel(title) == AutomationHeadingLevel.Level1 &&
                  AutomationProperties.GetName(welcome) == "Welcome to RDPlex",
                "The welcome is a named group with a level 1 heading.");
            Check(Find<TextBlock>(window, "FirstRunPasswordNote").Text.Contains("never stores passwords", StringComparison.Ordinal),
                "The welcome repeats the no-passwords promise.");

            Check(Find<Button>(window, "FirstRunRestore").Visibility == Visibility.Collapsed, "A new installation has nothing to restore, so the welcome doesn't offer it.");

            // Reading order is the visual tree order; each button is named and runs the registry command it names.
            var buttons = actions.Children.OfType<Button>().ToList();
            Check(buttons.Select(button => button.Name).SequenceEqual(ExpectedActions.Select(action => action.Name)),
                $"Reading order should be Import, New connection, Quick Connect: {string.Join(", ", buttons.Select(button => button.Name))}");
            var palette = (CommandRegistry)typeof(MainWindow)
                .GetField("_commands", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
            for (var index = 0; index < buttons.Count; index++)
            {
                var button = buttons[index];
                var expected = ExpectedActions[index];
                var command = palette.Get(expected.CommandId);
                var peerName = new ButtonAutomationPeer(button).GetName();
                Check((string)button.Tag == expected.CommandId && peerName == expected.AccessibleName &&
                      command.Title == expected.AccessibleName && Titled(button) == command.Title.TrimEnd('…') &&
                      button.IsVisible && button.IsEnabled && button.IsTabStop,
                    $"{expected.Name} should be visible, enabled, a Tab stop and named “{expected.AccessibleName}” for Narrator (was “{peerName}”).");
                Check(AutomationProperties.GetAcceleratorKey(button) == (command.DisplayShortcut ?? "") &&
                      (command.DisplayShortcut is null || (button.ToolTip as string)?.Contains(command.DisplayShortcut, StringComparison.Ordinal) == true),
                    $"{expected.Name} should report the registry shortcut “{command.DisplayShortcut}”.");
            }
            Check(AutomationProperties.GetAcceleratorKey(buttons[1]) == "Ctrl+N" && AutomationProperties.GetAcceleratorKey(buttons[2]) == "Ctrl+Shift+N",
                "New connection and Quick Connect keep their registry shortcuts.");

            // Keyboard: Tab moves Import → New connection → Quick Connect.
            Check(buttons[0].Focus() && buttons[0].IsKeyboardFocused, "Import takes keyboard focus.");
            Check(buttons[0].MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) && buttons[1].IsKeyboardFocused,
                "Tab moves from Import to New connection.");
            Check(buttons[1].MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)) && buttons[2].IsKeyboardFocused,
                "Tab moves from New connection to Quick Connect.");

            // At the minimum window width the actions stay inside the page.
            window.Width = window.MinWidth;
            window.UpdateLayout();
            var workspace = welcome;
            foreach (var button in buttons)
            {
                var bounds = button.TransformToAncestor(workspace).TransformBounds(new Rect(button.RenderSize));
                Check(bounds.Left >= 0 && bounds.Right <= workspace.ActualWidth + 0.5,
                    $"{button.Name} should fit the workspace at the minimum width ({bounds.Left:0.#}–{bounds.Right:0.#} of {workspace.ActualWidth:0.#}).");
            }

            // New connection from the welcome: the first saved profile hides the welcome and focus stays in the list.
            buttons[1].Focus();
            var saved = false;
            ExceptionDispatchInfo? failure = null;
            var owner = window;
            owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                var editor = Application.Current.Windows.OfType<Window>()
                    .LastOrDefault(candidate => candidate.Owner == owner && candidate.IsVisible) as ProfileDialog;
                try
                {
                    Check(editor is not null, "New connection on the welcome opens the connection editor.");
                    ((TextBox)editor!.FindName("NameBox")).Text = "First";
                    ((TextBox)editor.FindName("HostBox")).Text = "first.example.test";
                    ((IInvokeProvider)new ButtonAutomationPeer((Button)editor.FindName("SaveProfileButton"))).Invoke();
                    saved = true;
                }
                catch (Exception exception)
                {
                    failure ??= ExceptionDispatchInfo.Capture(exception);
                    editor?.Close();
                }
            });
            ((IInvokeProvider)new ButtonAutomationPeer(buttons[1])).Invoke();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);
            failure?.Throw();
            Check(saved && window.Profiles.Count == 1 && window.Profiles[0].Name == "First", "The editor saves the first profile.");
            window.UpdateLayout();
            Check(welcome.Visibility == Visibility.Collapsed && home.Visibility == Visibility.Visible,
                "The welcome disappears once a profile exists and Home shows the list.");
            var list = Find<ListBox>(window, "ConnectionsList");
            Check(FocusManager.GetFocusedElement(window) is DependencyObject focused && IsWithin(focused, list),
                $"Focus moves to the connection list, not a hidden welcome button (was {FocusManager.GetFocusedElement(window)?.GetType().Name ?? "nothing"}).");

            // The welcome follows the profile list, in both directions, without a stored flag.
            var first = window.Profiles[0];
            window.Profiles.Remove(first);
            window.UpdateLayout();
            Check(welcome.IsVisible && home.Visibility == Visibility.Collapsed, "The welcome returns when the last profile goes.");
            window.Profiles.Add(first);
            window.UpdateLayout();
            Check(welcome.Visibility == Visibility.Collapsed, "Adding a profile hides it again.");

            // Someone whose connections are gone, but who has a recovery point, can get them back from here.
            var before = store.Apply(store.PreviewBulkRemove([.. window.Profiles], [first.Id]));
            window.Profiles.Remove(first);
            window.UpdateLayout();
            var restore = Find<Button>(window, "FirstRunRestore");
            Check(welcome.IsVisible && restore.IsVisible && restore.IsEnabled && restore.IsTabStop && (string)restore.Tag == "connection.restore",
                "With a recovery point the welcome offers to restore the connections.");
            store.Apply(store.PreviewRestore([], before));
            window.Profiles.Add(first);
            window.UpdateLayout();
            window.Close();
            window = null;

            // A later start with profiles never shows it, and preferences never mention it.
            var reopened = new MainWindow(new ProfileStore(store.FilePath), new AppSettingsStore(settingsPath)) { ShowInTaskbar = false, ShowActivated = false };
            try
            {
                reopened.Show();
                reopened.UpdateLayout();
                Check(reopened.Profiles.Count == 1 && Find<FrameworkElement>(reopened, "FirstRunWelcome").Visibility == Visibility.Collapsed &&
                      Find<ListBox>(reopened, "ConnectionsList").IsVisible,
                    "With a saved profile RDPlex starts with the list on Home.");
            }
            finally
            {
                reopened.Close();
            }
            if (File.Exists(settingsPath))
            {
                var text = File.ReadAllText(settingsPath);
                Check(!text.Contains("welcome", StringComparison.OrdinalIgnoreCase) && !text.Contains("firstrun", StringComparison.OrdinalIgnoreCase),
                    "Saved preferences contain no first-run state.");
            }
        }
        finally
        {
            window?.Close();
            directory.Delete(recursive: true);
        }
    }

    private static bool IsWithin(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current is not null;
             current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private static T Find<T>(FrameworkElement root, string name) where T : class =>
        root.FindName(name) as T ?? throw new InvalidOperationException($"{name} was not found as {typeof(T).Name}.");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
