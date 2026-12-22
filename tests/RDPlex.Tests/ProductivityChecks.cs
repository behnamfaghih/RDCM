using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;

internal static class ProductivityChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("quick connect: target parsing handles default, inline, explicit and IPv6 ports", ParseEndpoints);
        run("quick connect: malformed targets, URI schemes, controls and conflicting ports are rejected", RejectEndpoints);
        run("quick connect: transient identity is distinct from saved profiles and matches only an open equivalent target", TransientIdentity);
        run("quick connect: transient attempt reuses cancellation, reconnect, replacement and safe diagnostics", TransientLifecycle);
        run("templates: create, edit, duplicate and delete survive reopening the separate store", TemplateLifecycle);
        run("templates: invalid duplicates, unsupported fields and unknown versions cannot be accepted", InvalidTemplates);
        run("templates: failed writes preserve the file and a damaged primary recovers from the previous copy", TemplateRecovery);
    }

    private static QuickConnectEndpoint Endpoint(string target, string port = "", string username = "")
    {
        Check(QuickConnectEndpoint.TryParse(target, port, username, out var endpoint, out var issue) && issue is null);
        return endpoint;
    }

    private static void ParseEndpoints()
    {
        Check(Endpoint("server01") == new QuickConnectEndpoint("server01", 3389, ""));
        Check(Endpoint("192.0.2.11", "3390", " DOMAIN\\demo ") == new QuickConnectEndpoint("192.0.2.11", 3390, "DOMAIN\\demo"));
        Check(Endpoint("server01:3391").Port == 3391);
        Check(Endpoint("2001:0db8::3390").Port == 3389);
        Check(Endpoint("[2001:0db8::1]:3392") == new QuickConnectEndpoint("2001:db8::1", 3392, ""));
        Check(Endpoint("[::1]", "3393") == new QuickConnectEndpoint("::1", 3393, ""));
    }

    private static void RejectEndpoints()
    {
        foreach (var (host, port, user, field) in new[]
        {
            ("", "", "", "host"), ("rdp://server", "", "", "host"), ("file://server", "", "", "host"),
            ("http://site", "", "", "host"), ("powershell:443", "", "", "host"), ("cmd:1", "", "", "host"),
            ("server bad", "", "", "host"), ("server\r\n", "", "", "host"), ("server;whoami", "", "", "host"),
            ("[server]:3370", "", "", "host"), ("[::1", "", "", "host"), ("server:", "", "", "port"),
            ("server:8", "9", "", "port"), ("server", "0", "", "port"), ("server", "65536", "", "port"),
            ("server", "+3390", "", "port"), ("server", "", "user\tname", "username")
        })
        {
            Check(!QuickConnectEndpoint.TryParse(host, port, user, out _, out var issue) && issue?.Field == field);
        }
    }

    private static void TransientIdentity()
    {
        var target = Endpoint("Server01:3390", username: @"DOMAIN\demo");
        var transient = SessionIdentity.ForQuickConnect(target);
        var saved = SessionIdentity.Capture(new ConnectionProfile { Host = target.Host, Port = target.Port, Username = target.Username });
        Check(transient.ProfileId is null && transient.SessionId != Guid.Empty);
        Check(transient.MatchesQuickConnect(Endpoint("server01", "3390", @"domain\DEMO")));
        Check(!saved.MatchesQuickConnect(target) && !transient.MatchesQuickConnect(Endpoint("alias", "3390", target.Username)));
        Check(!transient.MatchesQuickConnect(Endpoint("server01", "3391", target.Username)));
        Check(!transient.MatchesQuickConnect(Endpoint("server01", "3390", "other")));
    }

    private static void TransientLifecycle()
    {
        var identity = SessionIdentity.ForQuickConnect(Endpoint("transient-canary.example.com", username: "canary-user"));
        var client = new FakeRdpClient();
        var controller = new RdpConnectionController(identity, client) { NativeEventsAvailable = true };
        controller.Start();
        controller.OnNativeConnecting();
        controller.OnNativeDialogShown();
        controller.OnNativeDialogClosed();
        client.State = RdpConnectionController.NativeNotConnected;
        controller.OnNativeDisconnected(7943);
        Check(controller.Snapshot is { State: RdpSessionState.Disconnected, EndReason: RdpEndReason.ConnectionCancelled, Failure: null });

        controller.Reconnect();
        client.State = RdpConnectionController.NativeConnected;
        controller.OnNativeConnected();
        Check(client.ConnectCalls == 2 && controller.Identity == identity && controller.Snapshot.State == RdpSessionState.Connected);
        controller.OnNativeAutoReconnecting(0, false, 1, 5);
        controller.Disconnect();
        controller.Poll();
        Check(client.ReplaceCalls == 1 && controller.Identity == identity);
        var report = RdpDiagnosticReport.Build(controller.Snapshot with { Detail = $"{identity.Address}, {identity.Username}" },
            DateTimeOffset.UnixEpoch, "1.0.0", "Test");
        Check(!report.Contains(identity.Host, StringComparison.OrdinalIgnoreCase) && !report.Contains(identity.Username));
    }

    private static void TemplateLifecycle() => WithStore((store, path) =>
    {
        Check(store.Load().Count == 0 && !File.Exists(path));
        var first = new ConnectionTemplate(Guid.NewGuid(), "Lab", 3390, "Lab group");
        store.Save([first]);
        var updated = first with { Port = 3391 };
        var duplicate = updated with { Id = Guid.NewGuid(), Name = "Lab (copy)" };
        store.Save([duplicate, updated]);
        Check(new TemplateStore(path).Load().SequenceEqual([updated, duplicate]));
        store.Save([duplicate]);
        Check(new TemplateStore(path).Load().Single() == duplicate);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Check(doc.RootElement.GetProperty("Version").GetInt32() == 1);
        Check(doc.RootElement.GetProperty("Templates")[0].EnumerateObject().Select(prop => prop.Name).Order()
            .SequenceEqual(new[] { "Group", "Id", "Name", "Port" }));
    });

    private static void InvalidTemplates() => WithStore((store, path) =>
    {
        var template = new ConnectionTemplate(Guid.NewGuid(), "Production", 3389, "Production");
        Fails<InvalidDataException>(() => store.Save([template, template with { Name = "Copy" }]));
        Fails<InvalidDataException>(() => store.Save([template, template with { Id = Guid.NewGuid(), Name = "production" }]));
        Check(!File.Exists(path));
        File.WriteAllText(path, $$"""{"Version":1,"Templates":[{"Id":"{{template.Id}}","Name":"Example","Port":3389,"Group":"Lab","Unsupported":"value"}]}""");
        Fails<InvalidDataException>(() => store.Load());
        File.Move(path, path + ".invalid");
        Check(store.Load().Count == 0);
        store.Save([template]);
        File.Copy(path, path + ".bak");
        const string future = """{"Version":2,"Templates":[],"NewField":true}""";
        File.WriteAllText(path, future);
        Fails<NotSupportedException>(() => store.Load());
        Fails<NotSupportedException>(() => store.Save([template]));
        Check(File.ReadAllText(path) == future);
    });

    private static void TemplateRecovery() => WithStore((store, path) =>
    {
        var template = new ConnectionTemplate(Guid.NewGuid(), "Lab", 3389, "Lab");
        store.Save([template]);
        var initial = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Fails<IOException>(() => store.Save([template with { Port = 3390 }]));
        }
        Check(File.ReadAllBytes(path).SequenceEqual(initial));
        store.Save([template with { Port = 3390 }]);
        File.WriteAllText(path, "{ damaged");
        Check(store.Load().Single() == template && store.RecoveredFromBackup);
        store.Save([template with { Port = 3391 }]);
        Check(new TemplateStore(path).Load().Single().Port == 3391);
        Check(Directory.GetFiles(Path.GetDirectoryName(path)!, "templates.json.corrupt-*").Length == 1);
    });

    public static void QuickConnectUi() => WithStore((_, path) =>
    {
        var directory = Path.GetDirectoryName(path)!;
        var profiles = new ProfileStore(Path.Combine(directory, "connections.json"));
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        var window = new MainWindow(profiles, settings) { ShowInTaskbar = false };
        var tabs = Control<TabControl>(window, "WorkspaceTabs");
        var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(window)!;
        var modifiers = ModifierKeys.Control | ModifierKeys.Shift;
        var quick = commands.FindByShortcut(Key.N, modifiers, inTextInput: false);
        Check(quick?.Id == "connection.quick" && commands.FindByShortcut(Key.N, modifiers, inTextInput: true) is null);
        try
        {
            window.Show();
            Click(window, "CommandPaletteButton");
            var palette = window.OwnedWindows.OfType<CommandPalette>().Single();
            var query = Control<TextBox>(palette, "QueryBox");
            query.Text = ">quick connect";
            Check(Control<ListBox>(palette, "ResultsList").SelectedItem is PaletteItem { Title: "Quick Connect…" });
            var cancelled = false;
            WithModal<QuickConnectDialog>(window, () =>
            {
                var source = PresentationSource.FromVisual(query)!;
                query.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                });
                Idle(window);
            }, dialog =>
            {
                var computer = Control<TextBox>(dialog, "ComputerBox");
                Check(new TextBoxAutomationPeer(computer).GetName() == "Computer");
                Check(Control<Button>(dialog, "QuickConnectAccept").IsDefault &&
                    Control<Button>(dialog, "QuickConnectCancel").IsCancel);
                Click(dialog, "QuickConnectAccept");
                Check(AutomationProperties.GetHelpText(computer).Contains("computer name"));
                dialog.DialogResult = false;
                cancelled = true;
            });
            Check(cancelled && window.Tabs.Count == 0 && !File.Exists(profiles.FilePath));

            // A loopback-only endpoint exercises native loading without contacting an external machine.
            using var boundPort = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
                System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
            boundPort.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
            var endpoint = (System.Net.IPEndPoint)boundPort.LocalEndPoint!;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                WithModal<QuickConnectDialog>(window, quick!.Execute, dialog =>
                {
                    Control<TextBox>(dialog, "ComputerBox").Text = $"127.0.0.1:{endpoint.Port}";
                    Click(dialog, "QuickConnectAccept");
                });
                Check(window.Tabs.Count == 1 && tabs.SelectedItem is TabItem { Tag: WorkspaceTab { Identity.IsTransient: true } });
            }
            var tab = (WorkspaceTab)((TabItem)tabs.SelectedItem).Tag;
            Check(tab.Identity.Port == endpoint.Port && tab.Identity.Host == "127.0.0.1" && tab.Session.ControlGeneration > 0);
            var apply = typeof(MainWindow).GetMethod("ApplySnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!;
            apply.Invoke(window, [tab, tab.Session.Snapshot with { State = RdpSessionState.Connected }]);
            Check(settings.Load().RecentConnections.Count == 0 && window.FavoriteIds.Count == 0 && window.Profiles.Count == 0);
            typeof(MainWindow).GetMethod("CloseTab", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [tab, false]);
            Check(window.Tabs.Count == 0);
        }
        finally { window.Close(); }

        var reopened = new MainWindow(profiles, settings);
        try
        {
            Check(reopened.Profiles.Count == 0 && settings.Load().RecentConnections.Count == 0 &&
                reopened.FavoriteIds.Count == 0 && !File.Exists(profiles.FilePath) && !File.Exists(path));
        }
        finally { reopened.Close(); }
    });

    public static void TemplatesUi() => WithStore((store, path) =>
    {
        var directory = Path.GetDirectoryName(path)!;
        var profiles = new ProfileStore(Path.Combine(directory, "connections.json"));
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        var manager = new TemplateManagerDialog(store, store.Load()) { ShowActivated = false };
        try
        {
            manager.Show();
            WithModal<TemplateEditorDialog>(manager, () => Click(manager, "NewTemplateButton"), dialog =>
            {
                Control<TextBox>(dialog, "TemplateNameBox").Text = "Synthetic defaults";
                Control<TextBox>(dialog, "TemplatePortBox").Text = "3395";
                Control<System.Windows.Controls.ComboBox>(dialog, "TemplateGroupBox").Text = "Synthetic group";
                Click(dialog, "TemplateSaveButton");
            });
            Idle(manager);
            var list = Control<ListBox>(manager, "TemplatesList");
            var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            Check(new ListBoxItemAutomationPeer(row, new ListBoxAutomationPeer(list)).GetName() is not null);
            Check(AutomationProperties.GetName(row) == "Synthetic defaults, port 3395, group Synthetic group");
        }
        finally { manager.Close(); }

        // Reopen through the normal New connection command, using a fresh store instance.
        var window = new MainWindow(profiles, settings) { ShowInTaskbar = false, ShowActivated = false };
        string? templatePreview = null;
        try
        {
            window.Show();
            var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            Check(commands.Get("connection.templates").ShowInPalette);
            WithModal<ProfileDialog>(window, commands.Get("connection.new").Execute, dialog =>
            {
                var menu = OpenTemplates(dialog);
                Click(menu.Items.OfType<MenuItem>().Single());
                var status = Control<TextBlock>(dialog, "TemplateStatus");
                templatePreview = status.Text;
                Control<TextBox>(dialog, "NameBox").Text = "Synthetic connection";
                Control<TextBox>(dialog, "HostBox").Text = "synthetic.example.com";
                Control<TextBox>(dialog, "PortBox").Text = "3396";
                Click(dialog, "SaveProfileButton");
            });
            Check(templatePreview == "From Synthetic defaults: port 3395, group Synthetic group");
            var saved = profiles.Load().Single();
            Check(saved.Port == 3396 && saved.Group == "Synthetic group");
            var profileBytes = File.ReadAllBytes(profiles.FilePath);
            WithModal<TemplateManagerDialog>(window, commands.Get("connection.templates").Execute, dialog =>
            {
                WithModal<TemplateEditorDialog>(dialog, () => Click(dialog, "EditTemplateButton"), editor =>
                {
                    Control<TextBox>(editor, "TemplatePortBox").Text = "3397";
                    Click(editor, "TemplateSaveButton");
                });
                Check(store.Load().Single().Port == 3397);
                WithModal<ChoiceDialog>(dialog, () => Click(dialog, "DeleteTemplateButton"), confirm =>
                {
                    var delete = new ButtonAutomationPeer(FirstButton(confirm, "Delete template"));
                    ((System.Windows.Automation.Provider.IInvokeProvider)delete).Invoke();
                });
                dialog.Close();
            });
            Check(new TemplateStore(path).Load().Count == 0 && File.ReadAllBytes(profiles.FilePath).SequenceEqual(profileBytes));
        }
        finally { window.Close(); }
    });

    public static void Performance()
    {
        foreach (var count in new[] { 0, 50, TemplateStore.MaxTemplates })
        {
            WithStore((templateStore, path) =>
            {
                if (count > 0)
                {
                    templateStore.Save(Enumerable.Range(0, count)
                        .Select(index => new ConnectionTemplate(Guid.NewGuid(), $"Template {index:D3}", 3390, "Lab"))
                        .ToArray());
                }
                var directory = Path.GetDirectoryName(path)!;
                var profiles = new ProfileStore(Path.Combine(directory, "connections.json"));
                var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
                profiles.Save(Enumerable.Range(0, 1200)
                    .Select(index => new ConnectionProfile
                    {
                        Name = $"Fixture {index:D4}",
                        Host = $"fixture-{index}.example.com",
                        Group = $"Group {index % 12:D2}"
                    }).ToArray());

                var clock = Stopwatch.StartNew();
                var window = new MainWindow(profiles, settings) { ShowInTaskbar = false, ShowActivated = false };
                try
                {
                    window.Show();
                    Idle(window);
                    var startupMs = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    Control<TextBox>(window, "SearchBox").Text = "fixture-1199.example.com";
                    Check(Control<ListBox>(window, "ConnectionsList").Items.Count == 1);
                    Idle(window);
                    var searchMs = clock.Elapsed.TotalMilliseconds;
                    var commands = (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .GetValue(window)!;
                    double editorMs = 0;
                    double copyMs = 0;
                    clock.Restart();
                    WithModal<ProfileDialog>(window, commands.Get("connection.new").Execute, dialog =>
                    {
                        editorMs = clock.Elapsed.TotalMilliseconds;
                        Check(Control<Button>(dialog, "TemplateButton").IsVisible == count > 0);
                        if (count > 0)
                        {
                            clock.Restart();
                            var menu = OpenTemplates(dialog);
                            Check(menu.Items.Count == count);
                            Click(menu.Items.OfType<MenuItem>().Last());
                            Check(Control<TextBlock>(dialog, "TemplateStatus").Text.Contains("port 3390", StringComparison.Ordinal));
                            copyMs = clock.Elapsed.TotalMilliseconds;
                            Control<TextBox>(dialog, "PortBox").Text = "3389";
                            Control<ComboBox>(dialog, "GroupBox").Text = "General";
                        }
                        dialog.DialogResult = false;
                    });
                    double quickMs = 0;
                    clock.Restart();
                    WithModal<QuickConnectDialog>(window, commands.Get("connection.quick").Execute, dialog =>
                    {
                        quickMs = clock.Elapsed.TotalMilliseconds;
                        dialog.DialogResult = false;
                    });
                    Console.WriteLine(FormattableString.Invariant(
                        $"SCALE templates={count} startup={startupMs:F1}ms search={searchMs:F1}ms new-profile={editorMs:F1}ms copy={copyMs:F1}ms quick-connect={quickMs:F1}ms"));
                }
                finally { window.Close(); }
            });
        }
    }

    internal static void WithModal<T>(Window owner, Action open, Action<T> drive) where T : Window
    {
        var found = false;
        ExceptionDispatchInfo? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = owner.OwnedWindows.OfType<T>().SingleOrDefault(window => window.IsVisible);
            found = modal is not null;
            if (modal is null) return;
            try { drive(modal); }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal.Close();
            }
        });
        open();
        interaction.Abort();
        failure?.Throw();
        Check(found);
    }

    private static Button FirstButton(DependencyObject parent, string text)
    {
        var pending = new Queue<DependencyObject>([parent]);
        while (pending.TryDequeue(out var current))
        {
            if (current is Button { Content: string content } button && content == text) return button;
            for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(current); index++)
            {
                pending.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(current, index));
            }
        }
        throw new InvalidOperationException($"No button named '{text}'.");
    }

    private static T Control<T>(FrameworkElement element, string name) where T : FrameworkElement => (T)element.FindName(name);

    private static ContextMenu OpenTemplates(ProfileDialog dialog)
    {
        Click(dialog, "TemplateButton");
        return Control<Button>(dialog, "TemplateButton").ContextMenu ?? throw new InvalidOperationException("The template menu didn't open.");
    }

    private static void Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        if (item.Parent is ContextMenu menu) menu.IsOpen = false;
    }

    private static void Click(Window window, string name) =>
        Control<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Idle(Window window) => window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => window.UpdateLayout());

    private static void WithStore(Action<TemplateStore, string> test)
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-templates-tests-");
        try
        {
            var path = Path.Combine(folder.FullName, "templates.json");
            test(new TemplateStore(path), path);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Fails<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Productivity contract check failed.");
    }
}
