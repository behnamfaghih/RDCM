using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// C8: Go to… puts the actions for the current item (the selected connection or the current session) first, and its
/// Actions for … mode lists only those. Synthetic profiles; the session is a Quick Connect tab aimed at a reserved
/// loopback port that never answers.
/// </summary>
internal static class ContextPaletteChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static void Ordering()
    {
        static PaletteItem Item(PaletteItemKind kind, string title, bool suggested, bool action = false) =>
            new(kind, title, null, "", "Label", null, () => { }, [], suggested) { IsContextAction = action };
        var candidates = new[]
        {
            Item(PaletteItemKind.Session, "Session one", suggested: true),
            Item(PaletteItemKind.Connection, "Recent one", suggested: true),
            Item(PaletteItemKind.Command, "New connection…", suggested: true),
            Item(PaletteItemKind.Command, "Connect to selected connection", suggested: true, action: true),
            Item(PaletteItemKind.Command, "Edit selected connection…", suggested: true, action: true),
            Item(PaletteItemKind.Command, "Connect to selected connection (several)", suggested: false, action: true)
        };
        var empty = CommandPaletteSearch.Filter("", candidates, out _, actionsOnly: false).Select(item => item.Title).ToArray();
        Require(empty.SequenceEqual(["Connect to selected connection", "Edit selected connection…", "Session one", "Recent one", "New connection…"]),
            $"With nothing typed the item's available actions come first, then the usual suggestions ({string.Join(", ", empty)}).");
        var actions = CommandPaletteSearch.Filter("", candidates, out _, actionsOnly: true).Select(item => item.Title).ToArray();
        Require(actions.SequenceEqual(["Connect to selected connection", "Edit selected connection…", "Connect to selected connection (several)"]),
            $"Actions mode lists only the item's actions, unavailable ones too ({string.Join(", ", actions)}).");
        var typed = CommandPaletteSearch.Filter("edit", candidates, out _, actionsOnly: true).Select(item => item.Title).ToArray();
        Require(typed.SequenceEqual(["Edit selected connection…"]), $"Typing filters the actions ({string.Join(", ", typed)}).");
        var commands = CommandPaletteSearch.Filter(">", candidates, out _, actionsOnly: true).Select(item => item.Title).ToArray();
        Require(commands.Length == 3, "The > prefix keeps working in Actions mode.");
        var prefixed = CommandPaletteSearch.Filter(">", candidates, out _, actionsOnly: false).Select(item => item.Title).ToArray();
        Require(prefixed.FirstOrDefault() == "New connection…",
            $"With only > typed the commands keep their order, so Enter doesn't run an action of the item ({string.Join(", ", prefixed)}).");
    }

    public static void Desktop()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-c8-desktop-");
        var profiles = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
        profiles.Save([new ConnectionProfile { Name = "Alpha", Host = "alpha.example.test" },
            new ConnectionProfile { Name = "Bravo", Host = "bravo.example.test" },
            new ConnectionProfile { Name = "Charlie", Host = "127.0.0.1", Port = port }]);
        var window = new MainWindow(profiles, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json")))
            { ShowInTaskbar = false };
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            list.SelectedItems.Clear();
            Idle(window);

            // Nothing selected and no sessions: Go to… is as before.
            using (var palette = Open(window))
            {
                Require(palette.Button.Visibility != Visibility.Visible && palette.Results().All(item => !item.IsContextAction),
                    "With no current item there's no Actions button and no actions first.");
            }

            // A selected connection: its actions first, then the Actions for … mode.
            list.SelectedItem = window.Profiles.Single(profile => profile.Name == "Alpha");
            Idle(window);
            PaletteItem favourite;
            using (var palette = Open(window))
            {
                var results = palette.Results();
                favourite = results.Single(item => item.Title == "Add or remove selected connection from favourites");
                var leading = results.TakeWhile(item => item.IsContextAction).ToList();
                // The connection's own entry (Connect) leads, then the commands for the selection.
                Require(leading.Count >= 3 && leading[0] is { Kind: PaletteItemKind.Connection, Title: "Alpha" } &&
                        leading.Skip(1).All(item => item.Kind == PaletteItemKind.Command) &&
                        results.Skip(leading.Count).All(item => !item.IsContextAction) &&
                        results.Select(item => item.Title).Distinct().Count() == results.Count &&
                        ReferenceEquals(palette.Selected, results[0]),
                    $"The selected connection's actions come first, once, and Enter only connects it ({string.Join(", ", results.Select(item => item.Title))}).");
                Require(palette.Button.Visibility == Visibility.Visible &&
                        AutomationProperties.GetName(palette.Button) == "Actions for Alpha",
                    $"The Actions button names the connection ({AutomationProperties.GetName(palette.Button)}).");
                Require(AccessibilityAuditChecks.Audit(palette.Window) is { Length: 0 }, "The palette passes the audit.");
                palette.Query.Focus();
                palette.Query.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                var afterQuery = Keyboard.FocusedElement;
                (afterQuery as UIElement)?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                var afterActions = Keyboard.FocusedElement;
                palette.Query.Focus();
                Require(ReferenceEquals(afterQuery, palette.Button) && ReferenceEquals(afterActions, palette.Window.FindName("SessionsModeButton")),
                    $"Tab goes from the search box to Actions, then Sessions ({afterQuery?.GetType().Name}, {afterActions?.GetType().Name}).");
                var connectName = leading[0].AutomationName;

                palette.Toggle();
                var actions = palette.Results();
                Require(actions.Count > 0 && actions.All(item => item.IsContextAction) && actions.Count >= leading.Count,
                    $"Actions mode lists only the connection's actions ({string.Join(", ", actions.Select(item => item.Title))}).");
                Require(palette.Count.Text == $"Actions for Alpha: {actions.Count} actions" &&
                        AutomationProperties.GetName(palette.Query) == "Search actions for Alpha" &&
                        Equals(palette.Button.Content, "All results") && Equals(palette.Button.ToolTip, "Show all results again"),
                    $"The mode is announced and the search box says so ({palette.Count.Text}; {AutomationProperties.GetName(palette.Query)}).");
                Require(actions[0].Title == "Alpha" && actions[0].AutomationName == connectName,
                    "Results keep their automation names.");
                palette.Query.Text = "copy";
                Idle(palette.Window);
                var copied = palette.Results();
                Require(copied.Count > 0 && copied.Count < actions.Count && copied[0].Title == "Copy address of selected connections" &&
                        copied.All(item => item.IsContextAction),
                    $"Typing filters the actions ({string.Join(", ", copied.Select(item => item.Title))}).");
                palette.Toggle();
                palette.Query.Text = "";
                Idle(palette.Window);
                var all = palette.Results();
                Require(all.FirstOrDefault()?.IsContextAction == true && all.Any(item => !item.IsContextAction),
                    "The button switches back to all results, the actions still first.");
                Require(Equals(palette.Button.Content, "Actions") &&
                        AutomationProperties.GetName(palette.Query) == "Search connections, open sessions, and commands",
                    "Leaving the mode restores the button and the search box.");
            }

            // The audit walks item peers WPF caches, which go stale once the result list is replaced (typing does the
            // same), so Actions mode is audited in a palette switched before its first walk.
            // Sessions, then Actions: the mode applies on leaving Sessions.
            using (var palette = Open(window))
            {
                ((IInvokeProvider)new ButtonAutomationPeer((Button)palette.Window.FindName("SessionsModeButton"))
                    .GetPattern(PatternInterface.Invoke)!).Invoke();
                Idle(palette.Window);
                palette.Toggle();
                Require(palette.Results() is { Count: > 0 } listed && listed.All(item => item.IsContextAction) &&
                        AutomationProperties.GetName(palette.Query) == "Search actions for Alpha" &&
                        palette.Count.Text.StartsWith("Actions for Alpha: ", StringComparison.Ordinal),
                    "Choosing Actions in Sessions mode goes straight to the connection's actions.");
                Require(AccessibilityAuditChecks.Audit(palette.Window) is { Length: 0 }, "The palette passes the audit in Actions mode.");
            }

            // An action never runs on a different item than the one Go to… listed it for (Alpha, now Bravo).
            list.SelectedItems.Clear();
            list.SelectedItem = window.Profiles.Single(profile => profile.Name == "Bravo");
            Idle(window);
            var favourites = (HashSet<Guid>)typeof(MainWindow).GetField("_favoriteIds", NonPublicInstance)!.GetValue(window)!;
            favourite.Execute();
            Idle(window);
            var status = ((TextBlock)window.FindName("StatusText")).Text;
            Require(favourites.Count == 0 && status.StartsWith("Nothing was done", StringComparison.Ordinal),
                $"After the selection changes, the listed action does nothing and says so ({status}).");

            // Two selected connections are named by their count.
            list.SelectedItems.Add(window.Profiles.Single(profile => profile.Name == "Alpha"));
            Idle(window);
            using (var palette = Open(window))
            {
                Require(AutomationProperties.GetName(palette.Button) == "Actions for 2 selected connections",
                    $"Several selected connections are named by count ({AutomationProperties.GetName(palette.Button)}).");
            }

            // Focus in the session area: the current session's actions, by its private label.
            typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
            Idle(window);
            var tab = window.Tabs.Single();
            window.Activate();
            tab.Container.Focus();
            Idle(window);
            using (var palette = Open(window))
            {
                var results = palette.Results();
                var name = AutomationProperties.GetName(palette.Button);
                Require(name == "Actions for Private Quick Connect 1" &&
                        results.FirstOrDefault() is { Kind: PaletteItemKind.Session, IsContextAction: true } own &&
                        ReferenceEquals(palette.Selected, own) && !own.Title.Contains("127.0.0.1") &&
                        results.Skip(1).TakeWhile(item => item.IsContextAction).Any(item => item.Title == "Close current session tab"),
                    $"With focus in the session area its own tab leads its actions (Enter only shows it), by its private label ({name}: " +
                    $"{string.Join(", ", results.Take(5).Select(item => item.Title))}).");
                palette.Toggle();
                Require(palette.Results().All(item => item.IsContextAction && !item.AutomationName.Contains("127.0.0.1")) &&
                        !palette.Count.Text.Contains("127.0.0.1"),
                    "Session actions never read out the Quick Connect address.");
            }
            // Opening Go to… with its button (which takes focus) keeps the session as its item.
            ((Button)window.FindName("CommandPaletteButton")).Focus();
            Idle(window);
            using (var palette = Open(window))
            {
                Require(AutomationProperties.GetName(palette.Button) == "Actions for Private Quick Connect 1",
                    $"The Go to… button keeps the session's context ({AutomationProperties.GetName(palette.Button)}).");
            }
            typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(window, [tab, false]);
            Idle(window);

            // A selected connection that's already open leads with its open tab.
            var charlie = window.Profiles.Single(profile => profile.Name == "Charlie");
            typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!.Invoke(window, [charlie]);
            Idle(window);
            list.SelectedItems.Clear();
            list.SelectedItem = charlie;
            list.Focus();
            Idle(window);
            using (var palette = Open(window))
            {
                var results = palette.Results();
                Require(AutomationProperties.GetName(palette.Button) == "Actions for Charlie" &&
                        results.FirstOrDefault() is { Kind: PaletteItemKind.Session, Title: "Charlie", IsContextAction: true } &&
                        ReferenceEquals(palette.Selected, results[0]),
                    $"An open selected connection leads with its tab ({string.Join(", ", results.Take(3).Select(item => item.Title))}).");
            }

            var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
            foreach (var open in window.Tabs.ToArray()) close.Invoke(window, [open, false]);
        }
        finally
        {
            window.Close();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            folder.Delete(recursive: true);
        }
    }

    private static OpenPalette Open(MainWindow window)
    {
        typeof(MainWindow).GetMethod("ShowCommandPalette", NonPublicInstance)!.Invoke(window, ["", false]);
        var palette = window.OwnedWindows.OfType<CommandPalette>().Single();
        Idle(palette);
        return new OpenPalette(palette);
    }

    private sealed class OpenPalette(CommandPalette window) : IDisposable
    {
        public CommandPalette Window { get; } = window;
        public Button Button => (Button)Window.FindName("ActionsModeButton");
        public TextBox Query => (TextBox)Window.FindName("QueryBox");
        public TextBlock Count => (TextBlock)Window.FindName("ResultCountText");
        public object? Selected => ((ListBox)Window.FindName("ResultsList")).SelectedItem;

        public IReadOnlyList<PaletteItem> Results() =>
            ((ListBox)Window.FindName("ResultsList")).ItemsSource is IEnumerable<PaletteItem> items ? items.ToList() : [];

        public void Toggle()
        {
            ((IInvokeProvider)new ButtonAutomationPeer(Button).GetPattern(PatternInterface.Invoke)!).Invoke();
            Idle(Window);
        }

        public void Dispose()
        {
            if (Window.IsLoaded) Window.Close();
            Idle(Window);
        }
    }

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Context palette check failed: {message}");
    }
}
