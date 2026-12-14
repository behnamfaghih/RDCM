using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using SystemColors = System.Windows.SystemColors;
using TabControl = System.Windows.Controls.TabControl;

/// <summary>
/// S18 (A15): environment labels and the Production confirmation. Synthetic profiles in temporary folders only; any
/// session a check opens targets a bound, non-listening loopback port, so no Remote Desktop host is contacted.
/// </summary>
internal static class EnvironmentLabelChecks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Dictionary<Action, ExceptionDispatchInfo?> DesktopResults = [];

    // Use the desktop suite's existing WPF application and STA. Keep each failure for its named check.
    internal static void RunDesktopChecks()
    {
        Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "desktop checks require an STA");
        foreach (var check in new Action[] { FocusReleaseChecks.TabAutomationName, TemplateManagerFooter, Confirmation, Badges, EntryPoints,
                     DoubleClickEntry, FavouriteEntry, SaveAndConnectEntry, EditorAndSettings })
        {
            try
            {
                check();
                DesktopResults[check] = null;
            }
            catch (Exception exception)
            {
                DesktopResults[check] = ExceptionDispatchInfo.Capture(exception);
            }
        }
    }

    internal static Action DesktopResult(Action check) => () =>
    {
        if (!DesktopResults.TryGetValue(check, out var failure))
            throw new InvalidOperationException($"The desktop suite did not run {check.Method.Name} before reporting its result.");
        failure?.Throw();
    };

    public static void RunAll(Action<string, Action> run)
    {
        run("S18 build boundary: the template manager keeps the four editing actions and Done, hiding Apply when no connections are selected",
            DesktopResult(TemplateManagerFooter));
        run("S18 labels: Production, Staging, Test and Development normalise case and spacing, show PROD/STAGE/TEST/DEV and an accessible name, and anything else is none or invalid",
            Labels);
        run("S18 storage: no label writes no Environment member (TD-01), a label round-trips, an unknown label makes the profile invalid, and the confirmation preference is saved only while off",
            Storage);
        run("S18 confirmation: on by default, asked only for Production, Connect first and Cancel the default and Esc",
            DesktopResult(Confirmation));
        run("S18 badges: text on the environment colour, collapsed for none, and text only (WindowText on Window) with the High Contrast tokens",
            DesktopResult(Badges));
        run("S18 entry points: Connect, Enter, Go to…, Recent and manual Reconnect ask before Production and cancel without connecting; other labels, an open tab and the option turned off don't ask",
            DesktopResult(EntryPoints));
        run("S18 double-click: Production asks once, Cancel opens no tab, confirming connects and Development never asks",
            DesktopResult(DoubleClickEntry));
        run("S18 Favourites: Production asks once, Cancel opens no tab, confirming connects and Development never asks",
            DesktopResult(FavouriteEntry));
        run("S18 Save & connect: cancelling Production keeps the saved label without opening a tab, confirming connects and Development never asks",
            DesktopResult(SaveAndConnectEntry));
        run("S18 editor and Settings: the editor offers None plus the four labels and keeps a label when edited; Settings switches the confirmation and saves it",
            DesktopResult(EditorAndSettings));
    }

    private static void TemplateManagerFooter()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-s18-templates-");
        try
        {
            var store = new TemplateStore(Path.Combine(folder.FullName, "templates.json"));
            var manager = new TemplateManagerDialog(store, []) { ShowActivated = false, ShowInTaskbar = false };
            try
            {
                manager.Show();
                Idle(manager);
                foreach (var name in new[] { "NewTemplateButton", "EditTemplateButton", "DuplicateTemplateButton", "DeleteTemplateButton" })
                {
                    Find<Button>(manager, name);
                }
                var done = Descendants<Button>(manager).Single(button => button.Content as string == "Done");
                Check(done.IsVisible && done.IsCancel, "Done stays available with no selection");
                var apply = Find<Button>(manager, "ApplyTemplateButton");
                Check(apply.Visibility == Visibility.Collapsed && manager.ApplyRequested is null,
                    "Apply to selected is unavailable without selected profiles");
            }
            finally { manager.Close(); }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Labels()
    {
        Check(ProfileEnvironment.All.SequenceEqual(["Production", "Staging", "Test", "Development"]), "four labels in editor order");
        Check(ProfileEnvironment.TryNormalize(null, out var none) && none is null &&
              ProfileEnvironment.TryNormalize("  ", out var blank) && blank is null,
            "null and blank are no label");
        Check(ProfileEnvironment.TryNormalize(" production ", out var production) && production == "Production" &&
              ProfileEnvironment.Normalize("STAGING") == "Staging",
            "case and spacing normalise to the label's own spelling");
        Check(!ProfileEnvironment.TryNormalize("Prod", out var unknown) && unknown is null && ProfileEnvironment.ShortLabel("Prod") == "",
            "an unknown value isn't a label");
        Check(ProfileEnvironment.ShortLabel("Production") == "PROD" && ProfileEnvironment.ShortLabel("Staging") == "STAGE" &&
              ProfileEnvironment.ShortLabel("Test") == "TEST" && ProfileEnvironment.ShortLabel("Development") == "DEV" &&
              ProfileEnvironment.ShortLabel(null) == "",
            "badges show PROD, STAGE, TEST and DEV");
        Check(ProfileEnvironment.AccessibleName("test") == "Test environment" && ProfileEnvironment.AccessibleName(null) == "",
            "screen readers hear the full label");

        var profile = new ConnectionProfile { Name = "Synthetic prod", Host = "prod.example.invalid", Environment = "Production" };
        var captured = SessionIdentity.Capture(profile);
        Check(captured.Environment == "Production" &&
              SessionIdentity.ForQuickConnect(new("quick.example.invalid", 3389, "")).Environment is null,
            "a saved session carries its label; Quick Connect never has one");
        Check(WorkspaceTab.AutomationName(captured, "Connected") == $"Synthetic prod session tab, Production environment, {captured.Address}, Connected" &&
              WorkspaceTab.AutomationName(captured with { Environment = null }, "Connected") == $"Synthetic prod session tab, {captured.Address}, Connected",
            "a labelled tab's name includes the environment; an unlabelled tab's name is unchanged");

        var status = new ProfileAutomationStatusConverter();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var id = Guid.NewGuid();
        var favourites = new HashSet<Guid> { id };
        var sessions = new Dictionary<Guid, string>();
        Check((string)status.Convert([id, sessions, favourites, "Staging"], typeof(string), null, culture) == "Staging environment, Favourite" &&
              (string)status.Convert([id, sessions, favourites, null!], typeof(string), null, culture) == "Favourite" &&
              (string)status.Convert([id, sessions, favourites], typeof(string), null, culture) == "Favourite",
            "a row's item status starts with its environment and is unchanged without one");
    }

    private static void Storage() => WithFolder(folder =>
    {
        var path = Path.Combine(folder, "connections.json");
        var store = new ProfileStore(path);
        var plain = new ConnectionProfile { Name = "Synthetic plain", Host = "plain.example.invalid" };
        var labelled = new ConnectionProfile { Name = "Synthetic prod", Host = "prod.example.invalid", Environment = "production" };
        store.Save([plain, labelled]);
        using (var document = JsonDocument.Parse(File.ReadAllText(path)))
        {
            var saved = Profiles(document.RootElement).ToArray();
            var plainJson = saved.Single(item => item.GetProperty("Name").GetString() == "Synthetic plain");
            var labelledJson = saved.Single(item => item.GetProperty("Name").GetString() == "Synthetic prod");
            Check(!plainJson.TryGetProperty("Environment", out _), "a profile without a label writes no Environment member (TD-01 rule 1)");
            Check(labelledJson.GetProperty("Environment").GetString() == "Production", "a label is saved in its own spelling");
        }
        var loaded = new ProfileStore(path).Load();
        Check(loaded.Single(item => item.Name == "Synthetic plain").Environment is null &&
              loaded.Single(item => item.Name == "Synthetic prod").Environment == "Production",
            "labels round-trip through the store");

        var invalid = new ConnectionProfile { Name = "Synthetic odd", Host = "odd.example.invalid", Environment = "Prod" };
        Check(!invalid.HasValidEnvironment && invalid.Environment is null && ProfileValidation.Validate(invalid, []) is not null,
            "an unknown label makes the profile invalid instead of being dropped silently");

        var settingsPath = Path.Combine(folder, "settings.json");
        var settingsStore = new AppSettingsStore(settingsPath);
        var settings = new AppSettings();
        Check(settings.ConfirmProductionConnections, "the confirmation is on by default");
        settingsStore.Save(settings);
        Check(!File.ReadAllText(settingsPath).Contains("ConfirmProductionConnections", StringComparison.Ordinal),
            "the default isn't written, so preferences are saved exactly as before");
        Check(new AppSettingsStore(settingsPath).Load().ConfirmProductionConnections, "a file without the member loads as on");
        settings.ConfirmProductionConnections = false;
        settingsStore.Save(settings);
        using (var document = JsonDocument.Parse(File.ReadAllText(settingsPath)))
        {
            Check(!document.RootElement.GetProperty("ConfirmProductionConnections").GetBoolean(), "turning it off is saved");
        }
        Check(!new AppSettingsStore(settingsPath).Load().ConfirmProductionConnections, "off survives a reload");
        settings.ConfirmProductionConnections = true;
        settingsStore.Save(settings);
        using var restored = JsonDocument.Parse(File.ReadAllText(settingsPath));
        Check(!restored.RootElement.TryGetProperty("ConfirmProductionConnections", out _) &&
              new AppSettingsStore(settingsPath).Load().ConfirmProductionConnections,
            "turning confirmation back on removes the stored override and restores the default");
    });

    private static void Confirmation()
    {
        Check(ProductionConfirmation.IsRequired("Production", true) && ProductionConfirmation.IsRequired("production", true),
            "Production asks while the option is on");
        Check(!ProductionConfirmation.IsRequired("Production", false) && !ProductionConfirmation.IsRequired("Staging", true) &&
              !ProductionConfirmation.IsRequired(null, true),
            "nothing else asks, and turning the option off stops asking");
        var dialog = ProductionConfirmation.Create("Synthetic prod", "prod.example.invalid");
        try
        {
            dialog.ShowActivated = false;
            dialog.Show();
            Idle(dialog);
            var buttons = Descendants<Button>(dialog).Where(button => button.Content is "Connect" or "Cancel").ToArray();
            Check(buttons.Length == 2 && (string)buttons[0].Content == "Connect" && (string)buttons[1].Content == "Cancel",
                "Connect comes first and Cancel last");
            Check(!buttons[0].IsDefault && !buttons[0].IsCancel && buttons[1].IsDefault && buttons[1].IsCancel,
                "Enter and Esc both cancel, so neither connects by accident");
            Check(dialog.Title == ProductionConfirmation.Title && dialog.SelectedChoice == -1 &&
                  ProductionConfirmation.Message("Synthetic prod", "prod.example.invalid").Contains("Settings", StringComparison.Ordinal),
                "the dialog names the profile and says where to turn it off");
        }
        finally { dialog.Close(); }
    }

    private static void Badges()
    {
        var badge = new EnvironmentBadge();
        Check(badge.Visibility == Visibility.Collapsed && badge.Label.Text == "", "no label shows nothing");
        badge.Environment = "Unknown";
        Check(badge.Visibility == Visibility.Collapsed && badge.Label.Text == "" &&
              ProfileEnvironment.AccessibleName("Unknown") == "", "an unknown value shows nothing");

        // High Contrast: the contrast palette maps every environment token to Window and WindowText (DesignTokenChecks).
        var host = new Window { ShowActivated = false, ShowInTaskbar = false, Width = 200, Height = 80, Content = badge };
        foreach (var environment in ProfileEnvironment.All)
        {
            host.Resources[ProfileEnvironment.BrushKey(environment)] = SystemColors.WindowBrush;
            host.Resources[ProfileEnvironment.TextBrushKey(environment)] = SystemColors.WindowTextBrush;
        }
        try
        {
            host.Show();
            foreach (var (environment, text) in new[] { ("Production", "PROD"), ("Staging", "STAGE"), ("Test", "TEST"), ("Development", "DEV") })
            {
                badge.Environment = environment;
                Idle(host);
                Check(badge.Visibility == Visibility.Visible && badge.Label.Text == text &&
                      AutomationProperties.GetName(badge.Label) == $"{environment} environment" && !badge.Focusable,
                    $"{environment} shows {text} with its accessible name");
                Check(badge.Background is SolidColorBrush fill && fill.Color == SystemColors.WindowColor &&
                      badge.Label.Foreground is SolidColorBrush ink && ink.Color == SystemColors.WindowTextColor,
                    $"{environment} in High Contrast is WindowText on Window, so the text carries the meaning");
            }
            host.Resources[ProfileEnvironment.BrushKey("Production")] = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
            badge.Environment = "Production";
            Idle(host);
            Check(badge.Background is SolidColorBrush themed && themed.Color == Color.FromRgb(0xC4, 0x2B, 0x1C),
                "the badge follows its colour token, so a theme change applies at once");
            badge.Environment = null;
            Check(badge.Visibility == Visibility.Collapsed && badge.Label.Text == "" && badge.ToolTip is null, "clearing the label hides the badge");
        }
        finally { host.Close(); }
    }

    private static void EntryPoints() => WithFolder(folder =>
    {
        using var boundPort = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
            System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
        boundPort.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var port = ((System.Net.IPEndPoint)boundPort.LocalEndPoint!).Port;
        var store = new ProfileStore(Path.Combine(folder, "connections.json"));
        store.Save(
        [
            new ConnectionProfile { Name = "Synthetic prod", Host = "127.0.0.1", Port = port, Group = "Synthetic", Environment = "Production" },
            new ConnectionProfile { Name = "Synthetic dev", Host = "127.0.0.1", Port = port, Group = "Synthetic", Environment = "Development" }
        ]);
        var settingsStore = new AppSettingsStore(Path.Combine(folder, "settings.json"));
        var window = new MainWindow(store, settingsStore) { ShowActivated = false, ShowInTaskbar = false };
        var asked = new List<string>();
        var answer = false;
        window.ProductionPrompt = profile => { asked.Add(profile.Name); return answer; };
        try
        {
            window.Show();
            Idle(window);
            var list = Find<ListBox>(window, "ConnectionsList");
            var tabs = Find<TabControl>(window, "WorkspaceTabs");
            var status = Find<TextBlock>(window, "StatusText");
            var connect = Registry(window).Get("connection.connect");
            var prod = window.Profiles.Single(profile => profile.Name == "Synthetic prod");
            var dev = window.Profiles.Single(profile => profile.Name == "Synthetic dev");

            var prodRow = Row(list, prod);
            Check(Descendants<EnvironmentBadge>(prodRow).Single().Label.Text == "PROD" &&
                  AutomationProperties.GetItemStatus(prodRow).StartsWith("Production environment", StringComparison.Ordinal),
                "the Production row shows PROD and screen readers hear Production environment");

            list.SelectedItem = prod;
            Idle(window);
            connect.Execute();
            Check(asked.Count == 1 && window.Tabs.Count == 0 && status.Text == "Didn't connect to Synthetic prod",
                "Connect asks, and Cancel opens no tab and says so");

            prodRow = Row(list, prod);
            prodRow.Focus();
            SendKey(prodRow, Key.Enter);
            Check(asked.Count == 2 && window.Tabs.Count == 0, "Enter on the row asks, and Cancel opens no tab");

            var paletteItems = (IReadOnlyList<PaletteItem>)typeof(MainWindow).GetMethod("BuildPaletteItems", Instance)!.Invoke(window, null)!;
            paletteItems.Single(item => item.Kind == PaletteItemKind.Connection && ReferenceEquals(item.SearchProfile, prod)).Execute();
            Check(asked.Count == 3 && window.Tabs.Count == 0, "Go to… asks, and Cancel opens no tab");

            typeof(MainWindow).GetMethod("RecentConnection_Click", Instance)!
                .Invoke(window, [new Button { DataContext = prod }, new RoutedEventArgs()]);
            Check(asked.Count == 4 && window.Tabs.Count == 0, "a Recent connection asks, and Cancel opens no tab");
            Check(asked.All(name => name == "Synthetic prod"), "only the Production profile was asked about");

            list.SelectedItem = dev;
            connect.Execute();
            Idle(window);
            var devTab = window.Tabs.Single();
            Check(asked.Count == 4 && devTab.HeaderBadge?.Label.Text == "DEV" && devTab.View?.EnvironmentBadge.Label.Text == "DEV" &&
                  devTab.View.ProductionStripe.Visibility == Visibility.Collapsed,
                "Development connects without asking and shows DEV on the tab and toolbar, without the Production line");
            CloseTab(window, devTab);

            answer = true;
            list.SelectedItem = prod;
            connect.Execute();
            Idle(window);
            var prodTab = window.Tabs.Single();
            Check(asked.Count == 5 && prodTab.Identity.Environment == "Production" && prodTab.HeaderBadge?.Label.Text == "PROD" &&
                  prodTab.View?.EnvironmentBadge.Label.Text == "PROD" && prodTab.View.ProductionStripe.Visibility == Visibility.Visible &&
                  AutomationProperties.GetName(prodTab.Container).Contains("Production environment", StringComparison.Ordinal),
                "Connect after confirming opens a tab labelled PROD on the tab and toolbar, named for screen readers");
            connect.Execute();
            Check(asked.Count == 5 && window.Tabs.Count == 1 && ReferenceEquals(tabs.SelectedItem, prodTab.Container),
                "an open Production tab is selected again without asking");
            CloseTab(window, prodTab);

            // Manual Reconnect: a tab opened before its profile was labelled Production asks once; a confirmed tab doesn't.
            answer = false;
            var reconnect = new FakeReconnect();
            var unlabelled = FakeTab(window, tabs, new SessionIdentity(Guid.NewGuid(), prod.Id, prod.Name, prod.Host, prod.Port, "", prod.Group), reconnect);
            Reconnect(window, unlabelled);
            Check(asked.Count == 6 && reconnect.Calls.Count == 0 && status.Text == "Didn't reconnect to Synthetic prod",
                "Reconnect of a tab opened before the label asks, and Cancel doesn't reconnect");
            answer = true;
            Reconnect(window, unlabelled);
            Check(asked.Count == 7 && reconnect.Calls.Single()?.Environment == "Production", "confirming reconnects with the labelled profile");
            var confirmed = FakeTab(window, tabs, SessionIdentity.Capture(prod), reconnect);
            Reconnect(window, confirmed);
            Check(asked.Count == 7 && reconnect.Calls.Count == 2, "a tab already confirmed reconnects without asking again");
            window.Tabs.Clear();
            tabs.Items.Clear();

            var setConfirm = typeof(MainWindow).GetMethod("SetConfirmProductionConnections", Instance)!;
            setConfirm.Invoke(window, [false]);
            Check(!settingsStore.Load().ConfirmProductionConnections, "turning the option off saves it");
            list.SelectedItem = prod;
            connect.Execute();
            Idle(window);
            Check(asked.Count == 7 && window.Tabs.Count == 1, "with the option off, Production connects without asking");
            CloseTab(window, window.Tabs.Single());
            setConfirm.Invoke(window, [true]);
            Check(settingsStore.Load().ConfirmProductionConnections, "turning it back on saves the default again");

            // The real dialog: Cancel (its default) opens no tab.
            window.ProductionPrompt = null;
            WithModal<ChoiceDialog>(window, connect.Execute, dialog =>
            {
                Check(dialog.Title == ProductionConfirmation.Title, "the real confirmation dialog appears");
                Descendants<Button>(dialog).Single(button => button.IsCancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Check(window.Tabs.Count == 0, "Cancel in the real dialog opens no tab");
        }
        finally
        {
            foreach (var tab in window.Tabs.Where(tab => tab.Session is not null).ToArray()) CloseTab(window, tab);
            window.Tabs.Clear();
            window.Close();
        }
    });

    private static void DoubleClickEntry() => CheckEntryPoint((window, profile, _) =>
        DoubleClick(window.ConnectionsList, profile));

    private static void DoubleClick(ListBox list, ConnectionProfile profile)
    {
        list.SelectedItem = profile;
        var row = Row(list, profile);
        row.Focus();
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, System.Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent,
            Source = row
        };
        // MouseDoubleClick is a direct event. Preserve the row as the original source for the list handler.
        row.RaiseEvent(click);
        if (!click.Handled) list.RaiseEvent(click);
    }

    private static void FavouriteEntry() => CheckEntryPoint((window, profile, _) =>
    {
        Check(window.FavoriteIds.SetEquals([profile.Id]), "only the target profile is a favourite");
        // Favourites filters the existing list. Start on the other row so the test also catches stale selection.
        var filter = Find<RadioButton>(window, "ShowFavoritesButton");
        filter.IsChecked = true;
        Idle(window);
        var list = window.ConnectionsList;
        Check(list.Items.Count == 1 && ReferenceEquals(list.Items[0], profile),
            "the Favourites filter displays only the target profile");
        DoubleClick(list, profile);
    }, favourite: true);

    private static void SaveAndConnectEntry() => CheckEntryPoint((window, profile, environment) =>
    {
        window.ConnectionsList.SelectedItem = profile;
        WithModal<ProfileDialog>(window,
            () => typeof(MainWindow).GetMethod("Edit_Click", Instance)!.Invoke(window, [window, new RoutedEventArgs()]),
            dialog =>
            {
                var box = Find<ComboBox>(dialog, "EnvironmentBox");
                Check((string)box.SelectedItem == "None", "the saved profile starts without a label");
                box.SelectedItem = environment;
                typeof(ProfileDialog).GetMethod("SaveAndConnect_Click", Instance)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
                Check(dialog.ConnectAfterSave && dialog.Profile.Environment == environment && !dialog.IsVisible,
                    "Save & connect accepts the edited label and requests a connection");
            });
    }, edit: true);

    private static void CheckEntryPoint(Action<MainWindow, ConnectionProfile, string> activate, bool favourite = false, bool edit = false)
    {
        foreach (var (environment, accept) in new[] { ("Production", false), ("Production", true), ("Development", false) })
        {
            WithFolder(folder =>
            {
                using var boundPort = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork,
                    System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                boundPort.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                var port = ((System.Net.IPEndPoint)boundPort.LocalEndPoint!).Port;
                var store = new ProfileStore(Path.Combine(folder, "connections.json"));
                var target = new ConnectionProfile
                {
                    Name = $"Synthetic {environment}", Host = "127.0.0.1", Port = port,
                    Environment = edit ? null : environment
                };
                var other = new ConnectionProfile { Name = "Synthetic other", Host = "127.0.0.1", Port = port };
                store.Save([other, target]);
                var settings = new AppSettingsStore(Path.Combine(folder, "settings.json"));
                if (favourite) settings.Save(new AppSettings { FavoriteProfileIds = [target.Id] });
                var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
                var asked = new List<string>();
                window.ProductionPrompt = profile =>
                {
                    Check(window.Tabs.Count == 0, "confirmation precedes opening a tab");
                    asked.Add(profile.Name);
                    return accept;
                };
                try
                {
                    window.Show();
                    Idle(window);
                    var profile = window.Profiles.Single(item => item.Id == target.Id);
                    if (favourite) window.ConnectionsList.SelectedItem = window.Profiles.Single(item => item.Id == other.Id);
                    activate(window, profile, environment);
                    Idle(window);
                    if (edit)
                    {
                        var saved = new ProfileStore(store.FilePath).Load().Single(item => item.Id == target.Id);
                        Check(saved.Name == target.Name && saved.Environment == environment &&
                              window.Profiles.Single(item => item.Id == target.Id).Environment == environment,
                            "the edited label survives on disk and in the window, including after Cancel");
                    }
                    if (environment == "Production")
                    {
                        Check(asked.SequenceEqual([target.Name]), "Production asks exactly once for the intended profile");
                        if (!accept)
                        {
                            Check(window.Tabs.Count == 0, "Cancel opens no tab");
                            if (!edit) Check(Find<TextBlock>(window, "StatusText").Text == $"Didn't connect to {target.Name}",
                                "Cancel reports the intended profile");
                            return;
                        }
                    }
                    else Check(asked.Count == 0, "Development never asks");
                    var tab = window.Tabs.Single();
                    Check(tab.Identity.Name == target.Name && tab.Identity.Environment == environment,
                        "the intended profile opens with its saved environment");
                }
                finally
                {
                    foreach (var tab in window.Tabs.ToArray()) CloseTab(window, tab);
                    window.Close();
                }
            });
        }
    }

    private static void EditorAndSettings()
    {
        var labelled = new ConnectionProfile { Name = "Synthetic stage", Host = "stage.example.invalid", Environment = "Staging" };
        var editor = new ProfileDialog(labelled, [labelled]) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var box = Find<ComboBox>(editor, "EnvironmentBox");
            Check(box.Items.Cast<string>().SequenceEqual(["None", "Production", "Staging", "Test", "Development"]),
                "the editor offers None and the four labels");
            Check((string)box.SelectedItem == "Staging" && editor.Profile.Environment == "Staging", "editing keeps the saved label selected");
        }
        finally { editor.Close(); }
        var created = new ProfileDialog { ShowActivated = false, ShowInTaskbar = false };
        try { Check((string)Find<ComboBox>(created, "EnvironmentBox").SelectedItem == "None", "a new connection starts with no label"); }
        finally { created.Close(); }

        var copy = typeof(MainWindow).GetMethod("CopyProfile", BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(ConnectionProfile), typeof(ConnectionProfile)])!;
        var target = new ConnectionProfile { Name = "Synthetic target", Host = "target.example.invalid", Environment = "Test" };
        copy.Invoke(null, [labelled, target]);
        Check(target.Environment == "Staging", "applying an edit copies the label");
        copy.Invoke(null, [new ConnectionProfile { Name = "Synthetic none", Host = "none.example.invalid" }, target]);
        Check(target.Environment is null, "removing the label in the editor clears it");

        var changes = new List<bool>();
        var settings = new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }, confirmProduction: true, setConfirmProduction: changes.Add) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            var option = Find<CheckBox>(settings, "ConfirmProductionBox");
            Check(option.IsChecked == true && option.IsEnabled && changes.Count == 0, "Settings shows the option on without saving anything");
            option.IsChecked = false;
            option.IsChecked = true;
            Check(changes.SequenceEqual([false, true]), "each change is applied at once");
        }
        finally { settings.Close(); }
        var unavailable = new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }) { ShowActivated = false, ShowInTaskbar = false };
        try { Check(!Find<CheckBox>(unavailable, "ConfirmProductionBox").IsEnabled, "without a handler the option is unavailable"); }
        finally { unavailable.Close(); }
    }

    private sealed class FakeReconnect : ISessionReconnectTarget
    {
        public List<SessionIdentity?> Calls { get; } = [];
        public void ReconnectWithIdentity(SessionIdentity? identity) => Calls.Add(identity);
    }

    private static WorkspaceTab FakeTab(MainWindow window, TabControl tabs, SessionIdentity identity, FakeReconnect reconnect)
    {
        var tab = new WorkspaceTab(identity, null!)
        {
            ReconnectTarget = reconnect,
            Container = new TabItem { Header = identity.Name, Content = new Border() }
        };
        tab.Container.Tag = tab;
        window.Tabs.Add(tab);
        tabs.Items.Add(tab.Container);
        return tab;
    }

    private static void Reconnect(MainWindow window, WorkspaceTab tab) =>
        typeof(MainWindow).GetMethod("ReconnectTab", Instance)!.Invoke(window, [tab]);

    private static void CloseTab(MainWindow window, WorkspaceTab tab)
    {
        typeof(MainWindow).GetMethod("CloseTab", Instance)!.Invoke(window, [tab, false]);
        Idle(window);
    }

    private static ListBoxItem Row(ListBox list, ConnectionProfile profile)
    {
        Idle(list);
        return Descendants<ListBoxItem>(list).SingleOrDefault(item => ReferenceEquals(item.DataContext, profile))
            ?? throw new InvalidOperationException($"No row for {profile.Name}.");
    }

    private static IEnumerable<JsonElement> Profiles(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array ? root.EnumerateArray()
            : root.EnumerateObject().First(property => property.Value.ValueKind == JsonValueKind.Array).Value.EnumerateArray();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var pending = new Queue<DependencyObject>([root]);
        while (pending.TryDequeue(out var current))
        {
            if (current is T match) yield return match;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
            {
                pending.Enqueue(VisualTreeHelper.GetChild(current, index));
            }
        }
    }

    private static void SendKey(FrameworkElement element, Key key)
    {
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, System.Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(input);
        if (!input.Handled)
        {
            input.RoutedEvent = Keyboard.KeyDownEvent;
            element.RaiseEvent(input);
        }
    }

    private static void WithModal<T>(Window owner, Action open, Action<T> drive) where T : Window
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
        Check(found, $"a {typeof(T).Name} opened");
    }

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", Instance)!.GetValue(owner)!;

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static void Idle(UIElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void WithFolder(Action<string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-s18-");
        try { check(directory.FullName); }
        finally { directory.Delete(recursive: true); }
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"S18 check failed: {scenario}");
    }
}
