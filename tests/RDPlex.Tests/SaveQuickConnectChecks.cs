using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

/// <summary>A22: Save as connection… keeps a Quick Connect tab's computer, port and user name as a connection, only when asked.</summary>
internal static class SaveQuickConnectChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string MenuText = "Save as connection…";

    public static void Desktop()
    {
        // A reserved loopback port: nothing listens, so the tabs never reach a remote computer.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var directory = Directory.CreateTempSubdirectory("rdcm-a22-");
        try
        {
            var path = Path.Combine(directory.FullName, "connections.json");
            var store = new ProfileStore(path);
            store.Load();
            store.Save([new ConnectionProfile { Name = "Synthetic existing", Host = "127.0.0.1", Port = port, Username = "lab\\other", Group = "Lab" }]);
            var owner = new MainWindow(store, new AppSettingsStore(Path.Combine(directory.FullName, "settings.json")))
            {
                ShowActivated = false, ShowInTaskbar = false
            };
            try
            {
                owner.Show();
                Idle(owner);
                var status = Find<TextBlock>(owner, "StatusText");
                var command = Registry(owner).Get("session.saveasconnection");
                Check(command.ShowInPalette && command.Shortcut is null && !command.CanExecute(), "Go to… lists the command, unavailable without a Quick Connect tab");

                typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
                    .Invoke(owner, [owner.Profiles.Single()]);
                Idle(owner);
                Check(!command.CanExecute() && MenuItemFor(owner.Tabs.Single()) is null, "a saved connection's tab doesn't offer it");

                typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!
                    .Invoke(owner, [new QuickConnectEndpoint("127.0.0.1", port, "lab\\synthetic")]);
                Idle(owner);
                var quick = owner.Tabs.Single(tab => tab.Identity.IsTransient);
                var item = MenuItemFor(quick);
                Check(command.CanExecute() && item is not null &&
                      AutomationProperties.GetName(item) == "Save this Quick Connect session's computer, port and user name as a connection",
                    "a Quick Connect tab offers it in its menu, with an accessible name that doesn't read out the address");

                // Pre-filled, and Cancel saves nothing.
                WithModal<ProfileDialog>(owner, command.Execute, dialog =>
                {
                    Check(dialog.Title == "Save as connection" && dialog.HeadingText.Text == "127.0.0.1" &&
                          dialog.NameBox.Text == "127.0.0.1" && dialog.HostBox.Text == "127.0.0.1" && dialog.PortBox.Text == port.ToString() &&
                          dialog.UsernameBox.Text == "lab\\synthetic" && dialog.SaveAndConnectButton.Visibility == Visibility.Collapsed &&
                          dialog.DuplicateWarning.Visibility != Visibility.Visible,
                        $"the editor opens pre-filled without Save and connect (title {dialog.Title}, heading {dialog.HeadingText.Text}, name {dialog.NameBox.Text}, user {dialog.UsernameBox.Text})");
                    Check(dialog.NotesKeysHint.Text == "Enter starts a new line. Ctrl+Enter saves." &&
                          AutomationProperties.GetHelpText(dialog.NotesBox) == "Optional. Enter starts a new line. Ctrl+Enter saves.",
                        $"the form never says it connects (hint: {dialog.NotesKeysHint.Text})");
                    dialog.Close();
                });
                Check(owner.Profiles.Count == 1 && store.Load().Count == 1, "Cancel saves nothing");

                // Save from the tab's menu: added, saved, selected and undoable; the session stays a private Quick Connect tab.
                WithModal<ProfileDialog>(owner, () => item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), dialog =>
                {
                    dialog.NameBox.Text = "Synthetic saved";
                    dialog.SaveProfileButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Idle(owner);
                var saved = owner.Profiles.SingleOrDefault(profile => profile.Name == "Synthetic saved");
                Check(saved is { Host: "127.0.0.1", Username: "lab\\synthetic", Group: "General" } && saved.Port == port &&
                      store.Load().Any(profile => profile.Id == saved.Id),
                    "Save adds the connection with the session's computer, port and user name, and writes it");
                Check(ReferenceEquals(Find<ListBox>(owner, "ConnectionsList").SelectedItem, saved) && status.Text == "Saved Synthetic saved",
                    $"the new connection is selected and the status names it (status: {status.Text})");
                Check(owner.Tabs.Count == 2 && quick.Identity.IsTransient && owner.Tabs.Contains(quick),
                    "the open session stays a Quick Connect tab, and no other session opens");
                Check(Registry(owner).Get("connection.undo").CanExecute(), "the new connection can be undone");

                // Ctrl+Enter saves without opening a session; the form says the address is already saved.
                WithModal<ProfileDialog>(owner, command.Execute, dialog =>
                {
                    Check(dialog.DuplicateWarning.Visibility == Visibility.Visible && dialog.DuplicateText.Text.Contains("Synthetic saved"),
                        "the editor says the session is already saved");
                    dialog.NameBox.Text = "Synthetic second";
                    dialog.HandleEditorKey(Key.Enter, ModifierKeys.Control);
                });
                Idle(owner);
                Check(owner.Profiles.Any(profile => profile.Name == "Synthetic second") && owner.Tabs.Count == 2,
                    "Ctrl+Enter saves without opening a second session");

                foreach (var tab in owner.Tabs.ToList())
                {
                    typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!.Invoke(owner, [tab, false]);
                }
                Idle(owner);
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

    private static MenuItem? MenuItemFor(WorkspaceTab tab) =>
        tab.Container.ContextMenu?.Items.OfType<MenuItem>().SingleOrDefault(entry => Equals(entry.Header, MenuText));

    /// <summary>Opens a modal through <paramref name="open"/> and drives it once it shows; fails if it never opened.</summary>
    private static void WithModal<T>(Window owner, Action open, Action<T> drive) where T : Window
    {
        var found = false;
        Exception? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = owner.OwnedWindows.OfType<T>().SingleOrDefault(window => window.IsVisible);
            found = modal is not null;
            if (modal is null) return;
            try { drive(modal); }
            catch (Exception exception)
            {
                failure = exception;
                modal.Close();
            }
        });
        open();
        interaction.Abort();
        if (failure is not null) throw new InvalidOperationException("Editor interaction failed.", failure);
        Check(found, $"{typeof(T).Name} opened");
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
