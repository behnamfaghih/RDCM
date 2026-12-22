using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

/// <summary>B17: Ctrl+Shift+T reopens the most recently closed saved connection's tab (last 10, memory only, no Quick Connect).</summary>
internal static class ReopenTabChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    public static void Desktop()
    {
        // A reserved loopback port: nothing listens, so the tabs never reach a remote computer.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var directory = Directory.CreateTempSubdirectory("rdcm-b17-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            var profiles = Enumerable.Range(1, 12)
                .Select(number => new ConnectionProfile { Name = $"Synthetic {number:00}", Host = "127.0.0.1", Port = port, Group = "Lab" })
                .ToList();
            profiles[^1].Environment = ProfileEnvironment.Production;
            store.Save(profiles);
            var owner = new MainWindow(store, new AppSettingsStore(Path.Combine(directory.FullName, "settings.json")))
            {
                ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                owner.Show();
                Idle(owner);
                owner.ShortcutModifiers = () => ModifierKeys.Control | ModifierKeys.Shift;
                var list = Find<ListBox>(owner, "ConnectionsList");
                var status = Find<TextBlock>(owner, "StatusText");
                var command = Registry(owner).Get("session.reopen");
                Check(command.Shortcut == new Shortcut(Key.T, ModifierKeys.Control | ModifierKeys.Shift) && command.ShowInPalette && !command.CanExecute(),
                    "Ctrl+Shift+T is registered for Go to… and the shortcut list, with nothing to reopen at first");

                // Two saved connections and a Quick Connect tab, closed in that order: the newest saved one comes back first.
                Open(owner, Profile(owner, "Synthetic 01"));
                Open(owner, Profile(owner, "Synthetic 02"));
                typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!
                    .Invoke(owner, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
                CloseAll(owner);
                SendKey(list, Key.T);
                Check(OpenNames(owner).SequenceEqual(["Synthetic 02"]), $"the last closed saved connection reopens first (open: {string.Join(", ", OpenNames(owner))})");
                Check(status.Text.StartsWith("Synthetic 02: ", StringComparison.Ordinal), $"the status names the reopened connection (status: {status.Text})");
                SendKey(list, Key.T);
                Check(OpenNames(owner).SequenceEqual(["Synthetic 02", "Synthetic 01"]), $"then the one before it (open: {string.Join(", ", OpenNames(owner))})");
                SendKey(list, Key.T);
                Check(owner.Tabs.Count == 2 && !command.CanExecute(), "Quick Connect never comes back, and nothing is left to reopen");

                // A connection whose tab is open again, or that was removed, is skipped for the one before it.
                CloseAll(owner);
                Open(owner, Profile(owner, "Synthetic 01"));
                SendKey(list, Key.T);
                Check(OpenNames(owner).SequenceEqual(["Synthetic 01", "Synthetic 02"]), $"an open connection is skipped (open: {string.Join(", ", OpenNames(owner))})");
                CloseAll(owner);
                var removed = Profile(owner, "Synthetic 02");
                owner.Profiles.Remove(removed);
                SendKey(list, Key.T);
                Check(OpenNames(owner).SequenceEqual(["Synthetic 01"]), $"a removed connection is skipped (open: {string.Join(", ", OpenNames(owner))})");
                Check(!command.CanExecute(), "an open connection and a removed one leave nothing to reopen");
                owner.Profiles.Add(removed);
                CloseAll(owner);

                // Only the last 10 are kept.
                foreach (var profile in owner.Profiles.Where(profile => profile.Environment is null).Take(11).ToList())
                {
                    Open(owner, profile);
                    CloseAll(owner);
                }
                var reopened = 0;
                while (command.CanExecute() && reopened < 20)
                {
                    SendKey(list, Key.T);
                    reopened++;
                }
                Check(reopened == 10 && owner.Tabs.Count == 10, $"the last 10 closed tabs are kept (reopened {reopened}, open {owner.Tabs.Count})");
                CloseAll(owner);

                // A Production connection asks again; No keeps it in the list for later.
                var asked = 0;
                var answer = true;
                owner.ProductionPrompt = _ => { asked++; return answer; };
                var production = Profile(owner, "Synthetic 12");
                Open(owner, production);
                CloseAll(owner);
                answer = false;
                SendKey(list, Key.T);
                Check(owner.Tabs.Count == 0 && asked == 2 && status.Text == "Didn't connect to Synthetic 12",
                    $"No at the Production prompt reopens nothing (status: {status.Text})");
                answer = true;
                SendKey(list, Key.T);
                Check(OpenNames(owner).SequenceEqual(["Synthetic 12"]) && asked == 3, "the entry was kept, and Yes reopens it");
                CloseAll(owner);
            }
            finally
            {
                owner.Close();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static ConnectionProfile Profile(MainWindow owner, string name) => owner.Profiles.Single(profile => profile.Name == name);

    private static string[] OpenNames(MainWindow owner) => owner.Tabs.Select(tab => tab.Identity.Name).ToArray();

    private static void Open(MainWindow owner, ConnectionProfile profile)
    {
        typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!.Invoke(owner, [profile]);
        Idle(owner);
    }

    private static void CloseAll(MainWindow owner)
    {
        var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
        foreach (var tab in owner.Tabs.ToList()) close.Invoke(owner, [tab, false]);
        Idle(owner);
    }

    private static void SendKey(FrameworkElement element, Key key)
    {
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(input);
        Idle(element);
    }

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(owner)!;

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
