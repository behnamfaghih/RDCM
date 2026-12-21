using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B11: reopen the saved connections that had tabs when RDCM last closed (opt-in). Synthetic data in temporary folders;
/// the tabs aim at a reserved loopback port that never answers.
/// </summary>
internal static class ReopenSessionChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>The two settings members: omitted while off or empty, normalised, read back, and dropped while off.</summary>
    public static void Settings()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b11-settings-");
        try
        {
            var path = Path.Combine(folder.FullName, "settings.json");
            var store = new AppSettingsStore(path);
            store.Save(new AppSettings());
            var text = File.ReadAllText(path);
            Require(!text.Contains("ReopenSessionsAtStartup", StringComparison.Ordinal) && !text.Contains("LastSessions", StringComparison.Ordinal),
                "A default file writes neither member.");

            var ids = Enumerable.Range(0, AppSettings.MaxReopenedSessions + 3).Select(_ => Guid.NewGuid()).ToList();
            var settings = new AppSettings { ReopenSessionsAtStartup = true, LastSessions = [ids[0], Guid.Empty, ids[0], .. ids.Skip(1)] };
            settings.Normalize();
            Require(settings.LastSessions!.SequenceEqual(ids.Take(AppSettings.MaxReopenedSessions)),
                "The sessions keep their order without empty or repeated ids, at most the limit.");
            store.Save(settings);
            var read = new AppSettingsStore(path).Load();
            Require(read.ReopenSessionsAtStartup && read.LastSessions!.SequenceEqual(ids.Take(AppSettings.MaxReopenedSessions)),
                "Both are saved and read back.");

            File.WriteAllText(path, $$"""{"LastSessions":["{{ids[0]}}"]}""");
            var off = new AppSettingsStore(path).Load();
            Require(!off.ReopenSessionsAtStartup && off.LastSessions is null, "A list without the option is dropped when read.");
            var none = new AppSettings { ReopenSessionsAtStartup = true, LastSessions = [] };
            none.Normalize();
            Require(none.LastSessions is null, "No sessions are no member.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>The Settings option, the tabs recorded on close, and the tabs reopened at the next start.</summary>
    public static void Desktop()
    {
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var folder = Directory.CreateTempSubdirectory("rdcm-b11-desktop-");
        var profilesPath = Path.Combine(folder.FullName, "connections.json");
        var settingsPath = Path.Combine(folder.FullName, "settings.json");
        var alpha = new ConnectionProfile { Name = "Alpha", Host = "127.0.0.1", Port = port };
        var bravo = new ConnectionProfile { Name = "Bravo", Host = "127.0.0.1", Port = port, Environment = ProfileEnvironment.Production };
        var charlie = new ConnectionProfile { Name = "Charlie", Host = "127.0.0.1", Port = port };
        new ProfileStore(profilesPath).Save([alpha, bravo, charlie]);
        MainWindow? current = null;
        try
        {
            SettingsOption();

            // Off: tabs are never recorded.
            Run(window =>
            {
                Open(window, charlie);
                Open(window, alpha);
            });
            Require(!File.ReadAllText(settingsPath).Contains("LastSessions", StringComparison.Ordinal), "While off, closing records no tabs.");

            // On: the saved connections' tabs are recorded on close, in tab order; Quick Connect isn't.
            EditSettings(settings => settings.ReopenSessionsAtStartup = true);
            Run(window =>
            {
                Open(window, charlie);
                typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!.Invoke(window, [new QuickConnectEndpoint("127.0.0.1", port, "")]);
                Open(window, alpha);
                window.ProductionPrompt = _ => true;
                Open(window, bravo);
                Require(window.Tabs.Count == 4, "Four tabs are open before closing.");
            });
            Require(new AppSettingsStore(settingsPath).Load().LastSessions!.SequenceEqual([charlie.Id, alpha.Id, bravo.Id]),
                "Closing records the saved connections' tabs in tab order, without Quick Connect.");

            // The next start reopens them in order; a connection no longer saved is skipped, and Production still asks.
            EditSettings(settings => settings.LastSessions = [charlie.Id, Guid.NewGuid(), alpha.Id, bravo.Id]);
            var asked = new List<string>();
            Run(window =>
            {
                Require(window.Tabs.Select(tab => tab.Identity.ProfileId).SequenceEqual([charlie.Id, alpha.Id]) && asked.SequenceEqual(["Bravo"]),
                    $"Startup reopens Charlie and Alpha in order, and asks for Bravo, found {string.Join(", ", window.Tabs.Select(tab => tab.Identity.Name))}.");
                var status = ((TextBlock)window.FindName("StatusText")).Text;
                Require(status == "Reopened 2 of 4 session(s) from last time. 1 is no longer saved.",
                    $"The status bar says what happened, after the shown tab's own status: {status}");
            }, prompt: profile => { asked.Add(profile.Name); return false; });
            Require(new AppSettingsStore(settingsPath).Load().LastSessions!.SequenceEqual([charlie.Id, alpha.Id]),
                "The next close records the tabs it then has.");

            // "--connect <id>" at startup, queued as App queues it, runs after the reopen and selects its tab.
            EditSettings(settings => settings.LastSessions = [charlie.Id, alpha.Id]);
            Run(window =>
            {
                Require(window.Tabs.Select(tab => tab.Identity.ProfileId).SequenceEqual([charlie.Id, alpha.Id]) &&
                        ReferenceEquals(((TabControl)window.FindName("WorkspaceTabs")).SelectedItem, window.Tabs[1].Container),
                    $"A startup request selects its reopened tab, found {string.Join(", ", window.Tabs.Select(tab => tab.Identity.Name))}.");
            }, requested: [alpha.Id]);

            // A request handled before the reopen (such as an early jump list request) keeps its tab first and selected,
            // and a Production connection it declined isn't asked about again.
            EditSettings(settings => settings.LastSessions = [charlie.Id, alpha.Id, bravo.Id]);
            asked.Clear();
            Run(window =>
            {
                Require(window.Tabs.Select(tab => tab.Identity.ProfileId).SequenceEqual([alpha.Id, charlie.Id]) && asked.SequenceEqual(["Bravo"]) &&
                        ReferenceEquals(((TabControl)window.FindName("WorkspaceTabs")).SelectedItem, window.Tabs[0].Container),
                    $"The requested tab stays first and selected, and Bravo is asked about once, found {string.Join(", ", window.Tabs.Select(tab => tab.Identity.Name))}.");
            }, prompt: profile => { asked.Add(profile.Name); return false; }, requested: [alpha.Id, bravo.Id], early: true);

            // A request that arrives while the reopen's Production question is open (its dialog runs the queue) isn't lost:
            // it runs after the reopen and its tab is the one shown.
            EditSettings(settings => settings.LastSessions = [charlie.Id, bravo.Id]);
            asked.Clear();
            var outcomes = new List<ConnectOutcome>();
            Run(window =>
            {
                Require(window.Tabs.Select(tab => tab.Identity.ProfileId).SequenceEqual([charlie.Id, alpha.Id]) && asked.SequenceEqual(["Bravo"]) &&
                        outcomes.SequenceEqual([ConnectOutcome.Busy]) &&
                        ReferenceEquals(((TabControl)window.FindName("WorkspaceTabs")).SelectedItem, window.Tabs[1].Container),
                    $"The request waits for the reopen and its tab is shown, found {string.Join(", ", window.Tabs.Select(tab => tab.Identity.Name))}.");
            }, prompt: profile =>
            {
                outcomes.Add(current!.HandleConnectRequest(alpha.Id));
                asked.Add(profile.Name);
                return false;
            });
            EditSettings(settings => settings.LastSessions = [charlie.Id, alpha.Id]);

            // After an unexpected error nothing is recorded, so a session that crashes RDCM isn't reopened at every start.
            Run(window =>
            {
                Require(window.Tabs.Count == 2, "With the option on, the tabs reopen.");
                window.PrepareForFatalExit();
            });
            Require(new AppSettingsStore(settingsPath).Load() is { ReopenSessionsAtStartup: true, LastSessions: null },
                "Closing after an unexpected error keeps the option and forgets the tabs.");
            EditSettings(settings => settings.LastSessions = [charlie.Id, alpha.Id]);

            // Turned off in Settings: the list goes at once, and the next start opens nothing.
            Run(window =>
            {
                Require(window.Tabs.Count == 2, "With the option on, the tabs reopen.");
                typeof(MainWindow).GetMethod("SetReopenSessions", NonPublicInstance)!.Invoke(window, [false]);
                Require(new AppSettingsStore(settingsPath).Load() is { ReopenSessionsAtStartup: false, LastSessions: null },
                    "Turning it off saves at once and forgets the tabs.");
            });
            Run(window => Require(window.Tabs.Count == 0, "Off, the next start opens no tab."));

            // The demo never reopens.
            EditSettings(settings => (settings.ReopenSessionsAtStartup, settings.LastSessions) = (true, [alpha.Id]));
            Run(window => Require(window.Tabs.Count == 0, "The demo never reopens sessions."), demo: true);
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        void Run(Action<MainWindow> act, Func<ConnectionProfile, bool>? prompt = null, bool demo = false, Guid[]? requested = null,
            bool early = false)
        {
            var window = new MainWindow(new ProfileStore(profilesPath), new AppSettingsStore(settingsPath))
                { ShowActivated = false, ShowInTaskbar = false, IsDemo = demo, ProductionPrompt = prompt };
            current = window;
            window.Show();
            // As App queues "--connect <id>" after Show; early, ahead of the reopen Loaded queued.
            foreach (var id in requested ?? [])
                window.Dispatcher.BeginInvoke(early ? DispatcherPriority.Loaded : DispatcherPriority.ContextIdle, () => window.HandleConnectRequest(id));
            try
            {
                // The reopen runs at ContextIdle after Loaded.
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
                act(window);
            }
            finally
            {
                // Close as "Disconnect all & exit" would, without its question.
                typeof(MainWindow).GetField("_allowClose", NonPublicInstance)!.SetValue(window, true);
                window.Close();
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            }
        }

        // A store saves only over the file it read.
        void EditSettings(Action<AppSettings> change)
        {
            var store = new AppSettingsStore(settingsPath);
            var settings = store.Load();
            change(settings);
            store.Save(settings);
        }

        static void Open(MainWindow window, ConnectionProfile profile) =>
            typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!
                .Invoke(window, [window.Profiles.Single(item => item.Id == profile.Id)]);
    }

    private static void SettingsOption()
    {
        var changes = new List<bool>();
        var dialog = new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }, reopenSessions: false, setReopenSessions: changes.Add)
            { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            dialog.Show();
            var option = (CheckBox)dialog.FindName("ReopenSessionsBox");
            Require(option.IsChecked == false && option.IsEnabled && changes.Count == 0, "Settings shows the option off without saving anything.");
            Require(new CheckBoxAutomationPeer(option).GetName() == "Reopen my sessions when RDPlex starts" &&
                    AutomationProperties.GetHelpText(option).Contains("Production", StringComparison.Ordinal) &&
                    option.Focusable && option.IsTabStop, "The option is named, explained and keyboard reachable.");
            option.IsChecked = true;
            option.IsChecked = false;
            Require(changes.SequenceEqual([true, false]), "Each change is applied at once.");
        }
        finally
        {
            dialog.Close();
        }
        var unavailable = new SettingsDialog("System", false, _ => { }, _ => { }, _ => { }) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            Require(!((CheckBox)unavailable.FindName("ReopenSessionsBox")).IsEnabled, "Without a handler (the demo) the option is unavailable.");
        }
        finally
        {
            unavailable.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Reopen sessions check failed: {message}");
    }
}
