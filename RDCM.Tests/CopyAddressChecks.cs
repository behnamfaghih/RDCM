using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

/// <summary>A21: Ctrl+C on connection rows copies their addresses (the host, and the port when it isn't 3389).</summary>
internal static class CopyAddressChecks
{
    public static void Desktop() => WithStore((store, directory) =>
    {
        store.Save(
        [
            new ConnectionProfile { Name = "Synthetic plain", Host = "plain.example.invalid", Group = "Lab" },
            new ConnectionProfile { Name = "Synthetic v6", Host = "2001:db8::5", Port = 3391, Group = "Zed" }
        ]);
        var copied = new List<string>();
        var owner = new MainWindow(store, new AppSettingsStore(Path.Combine(directory, "settings.json")))
        {
            ShowActivated = false, ShowInTaskbar = false, ClipboardWriter = copied.Add
        };
        try
        {
            owner.Show();
            Idle(owner);
            // Added after loading: last in the connections collection, but shown in its group, before "Zed".
            owner.Profiles.Add(new ConnectionProfile { Name = "Synthetic ported", Host = "ported.example.invalid", Port = 3390, Group = "Lab" });
            Idle(owner);
            owner.ShortcutModifiers = () => ModifierKeys.Control;
            var list = Find<ListBox>(owner, "ConnectionsList");
            var status = Find<TextBlock>(owner, "StatusText");
            var command = Registry(owner).Get("connection.copyaddress");
            Check(command.Shortcut == new Shortcut(Key.C, ModifierKeys.Control) && !command.AllowInTextInput && command.ShowInPalette,
                "Ctrl+C is registered for Go to… and the shortcut list, and leaves text fields alone");

            Select(list);
            SendKey(list, Key.C);
            Check(copied.Count == 0 && !command.CanExecute(), "with nothing selected, Ctrl+C copies nothing");

            Select(list, Profile(owner, "Synthetic ported"));
            SendKey(list, Key.C);
            Check(copied.SequenceEqual(["ported.example.invalid:3390"]), $"a row's address keeps a port other than 3389 (copied: {string.Join(" | ", copied)})");
            Check(status.Text == "Copied ported.example.invalid:3390", $"the status says what was copied (status: {status.Text})");

            Select(list, Profile(owner, "Synthetic plain"));
            SendKey(list, Key.C);
            Select(list, Profile(owner, "Synthetic v6"));
            SendKey(list, Key.C);
            Check(copied.Skip(1).SequenceEqual(["plain.example.invalid", "[2001:db8::5]:3391"]),
                $"3389 is left out, as the list shows it, and an IPv6 address gets brackets (copied: {string.Join(" | ", copied.Skip(1))})");

            Select(list, Profile(owner, "Synthetic v6"), Profile(owner, "Synthetic plain"), Profile(owner, "Synthetic ported"));
            SendKey(list, Key.C);
            var expected = string.Join(Environment.NewLine, "plain.example.invalid", "ported.example.invalid:3390", "[2001:db8::5]:3391");
            Check(copied[^1] == expected && status.Text == "Copied 3 addresses",
                $"several rows copy one address per line, in the order on screen (copied: {copied[^1].Replace(Environment.NewLine, " | ")}; status: {status.Text})");

            var before = copied.Count;
            SendKey(Find<TextBox>(owner, "SearchBox"), Key.C);
            Check(copied.Count == before, "Ctrl+C in the search box stays the text box's own copy");

            owner.ClipboardWriter = _ => throw new ExternalException("synthetic: clipboard in use", unchecked((int)0x800401D0));
            Select(list, Profile(owner, "Synthetic plain"));
            SendKey(list, Key.C);
            Check(status.Text == "Couldn't copy the address because another app is using the clipboard. Try again.",
                $"a busy clipboard gets a message instead of an error (status: {status.Text})");

            var item = list.ContextMenu!.Items.OfType<MenuItem>().SingleOrDefault(entry => Equals(entry.Header, "Copy address"));
            Check(item is { InputGestureText: "Ctrl+C" } && Equals(item.Tag, "selection") &&
                  AutomationProperties.GetName(item) == "Copy the selected connections' addresses",
                "the list's context menu offers Copy address with its shortcut and an accessible name");
            owner.ClipboardWriter = copied.Add;
            Select(list, Profile(owner, "Synthetic v6"));
            item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Idle(owner);
            Check(copied[^1] == "[2001:db8::5]:3391", $"the menu item copies the selected address (copied: {copied[^1]})");
        }
        finally
        {
            owner.Close();
        }
    });

    private static ConnectionProfile Profile(MainWindow owner, string name) => owner.Profiles.Single(profile => profile.Name == name);

    private static void Select(ListBox list, params ConnectionProfile[] profiles)
    {
        list.SelectedItems.Clear();
        foreach (var profile in profiles) list.SelectedItems.Add(profile);
        Idle(list);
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
        (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-a21-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            check(store, directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
