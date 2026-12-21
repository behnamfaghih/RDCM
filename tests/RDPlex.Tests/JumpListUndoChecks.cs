using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// S19 (A6, A20): the jump list, --connect and single-step undo. Synthetic identifiers and profiles in temporary folders
/// only. The jump list is checked through a publisher double: no shell item is ever registered, no pipe is opened, and no
/// Remote Desktop host is contacted (opening a new session is left to the resolver check and manual validation).
/// </summary>
internal static class JumpListUndoChecks
{
    private static readonly Guid SyntheticId = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    public static void RunAll(Action<string, Action> run)
    {
        run("S19 --connect parsing: only '--connect' and one 36-character identifier are accepted, other arguments are ignored as in 1.5.3, and malformed, empty or extra values are refused without echoing them",
            Parsing);
        run("S19 hand-off message and pipe name: exactly one identifier crosses the per-session pipe, anything else is ignored, and the pipe name holds no folder text",
            HandOffMessage);
        run("S19 --connect outcome: an open dialog wins, unknown and empty identifiers open nothing, an open tab is selected, otherwise the connection opens",
            Outcomes);
        run("S19 jump list content: favourites by name then recents, no repeats or missing connections, capped, names only on one line, each item runs --connect with its identifier",
            JumpListItems);
        run("S19 undo plans: edit, remove, add, import, bulk edit, move and bulk remove are undone exactly with a recovery point first; capture writes nothing",
            UndoEachOperation);
        run("S19 undo guards: refused after an outside change or a second change, writing nothing; one step only; no undo for data RDPlex can't vouch for",
            UndoGuards);
        run("S19 undo references: favourites and recent entries removed with a connection come back with it, and later choices for others are kept",
            UndoReferences);
    }

    private static void Parsing()
    {
        var id = SyntheticId.ToString("D");
        Check(ConnectHandoff.Parse(null) == StartupRequest.None && ConnectHandoff.Parse([]) == StartupRequest.None &&
              ConnectHandoff.Parse(["--verbose"]) == StartupRequest.None && ConnectHandoff.Parse([id]) == StartupRequest.None,
            "without --connect the arguments are ignored, as before");
        Check(ConnectHandoff.Parse(["--connect", id]) == new StartupRequest(StartupRequestKind.Connect, SyntheticId) &&
              ConnectHandoff.Parse(["--CONNECT", id.ToUpperInvariant()]) == new StartupRequest(StartupRequestKind.Connect, SyntheticId),
            "--connect with a 36-character identifier is a request for that connection");
        Check(ConnectHandoff.Arguments(SyntheticId) == $"--connect {id}" &&
              ConnectHandoff.Parse(ConnectHandoff.Arguments(SyntheticId).Split(' ')).ProfileId == SyntheticId,
            "the jump list's arguments parse back to the same identifier");
        string[][] malformed =
        [
            ["--connect"], ["--connect", ""], ["--connect", $"{{{id}}}"], ["--connect", SyntheticId.ToString("N")],
            ["--connect", $" {id}"], ["--connect", $"{id} "], ["--connect", Guid.Empty.ToString("D")], ["--connect", id, "--connect"],
            ["--connect", id, "extra"], ["extra", "--connect", id], ["--connect", "zzzzzzzz-zzzz-zzzz-zzzz-zzzzzzzzzzzz"],
            ["--connect", "--connect"], ["--connect", new string('a', 4096)], ["--connect", $"{id[..35]}\u0000"]
        ];
        foreach (var args in malformed)
        {
            Check(ConnectHandoff.Parse(args) == StartupRequest.Invalid,
                $"'{string.Join(" ", args.Select(arg => arg.Length > 40 ? "…" : arg.Replace("\0", "\\0")))}' is refused");
        }
        Check(!ConnectHandoff.MalformedMessage.Contains("zzzz", StringComparison.Ordinal) &&
              ConnectHandoff.MalformedMessage.Contains("Nothing was opened", StringComparison.Ordinal),
            "the refusal says nothing was opened and never repeats the value");
    }

    private static void HandOffMessage()
    {
        var message = ConnectHandoff.Encode(SyntheticId);
        Check(message.Length == ConnectHandoff.MessageLength && ConnectHandoff.TryDecode(message, out var decoded) && decoded == SyntheticId,
            "a request round-trips as exactly one identifier");
        byte[][] rejected =
        [
            [], [.. message, (byte)'\n'], message[..^1], Encoding.ASCII.GetBytes($"CONNECT {SyntheticId:D}"),
            Encoding.ASCII.GetBytes($"connect {Guid.Empty:D}"), Encoding.ASCII.GetBytes($"connect {SyntheticId:N}xxxx"),
            Encoding.ASCII.GetBytes($"connect {SyntheticId:D}"[..43] + "\u0001"), Encoding.UTF8.GetBytes($"connect {SyntheticId:D}"[..42] + "é")
        ];
        foreach (var bytes in rejected)
        {
            Check(!ConnectHandoff.TryDecode(bytes, out var id) && id == Guid.Empty, $"a {bytes.Length}-byte malformed message is ignored");
        }
        Fails<ArgumentException>(() => ConnectHandoff.Encode(Guid.Empty));

        var folder = Path.Combine(Path.GetTempPath(), "rdcm-s19-folder-name");
        var instance = SingleInstanceGuard.NameFor(folder);
        var pipe = ConnectHandoff.PipeNameFor(instance, 3);
        Check(pipe == $"{instance[6..]}.3.connect" && pipe != ConnectHandoff.PipeNameFor(instance, 4) &&
              pipe != ConnectHandoff.PipeNameFor(SingleInstanceGuard.NameFor(folder + "-other"), 3),
            "each data folder and Windows session has its own pipe");
        Check(!pipe.Contains("folder", StringComparison.OrdinalIgnoreCase) && !pipe.Contains('\\'), "the pipe name holds a hash, not the folder path");
    }

    private static void Outcomes()
    {
        var alpha = Profile("Synthetic alpha", "Alpha");
        var beta = Profile("Synthetic beta", "Beta");
        ConnectionProfile[] profiles = [alpha, beta];
        Check(ConnectHandoff.Resolve(alpha.Id, profiles, [], dialogOpen: true) == ConnectOutcome.Busy, "an open dialog opens nothing");
        Check(ConnectHandoff.Resolve(SyntheticId, profiles, [], dialogOpen: false) == ConnectOutcome.Unknown &&
              ConnectHandoff.Resolve(Guid.Empty, profiles, [null], dialogOpen: false) == ConnectOutcome.Unknown &&
              ConnectHandoff.Resolve(alpha.Id, [], [alpha.Id], dialogOpen: false) == ConnectOutcome.Unknown,
            "an identifier that isn't saved opens nothing, even when a tab once used it");
        Check(ConnectHandoff.Resolve(alpha.Id, profiles, [null, alpha.Id], dialogOpen: false) == ConnectOutcome.SelectTab,
            "a connection with an open tab selects that tab");
        Check(ConnectHandoff.Resolve(beta.Id, profiles, [null, alpha.Id], dialogOpen: false) == ConnectOutcome.OpenTab,
            "a saved connection without a tab opens one");
    }

    private static void JumpListItems()
    {
        var zulu = Profile("Zulu server", "Secret group");
        var alpha = Profile("alpha server", "Secret group");
        var recent = Profile("Recent server", "Secret group");
        var gone = Guid.NewGuid();
        foreach (var profile in new[] { zulu, alpha, recent })
        {
            profile.Username = "synthetic-user";
            profile.Notes = "synthetic note";
            profile.Tags = ["synthetic-tag"];
        }
        var recents = new[] { recent.Id, alpha.Id, gone }.Select((id, index) =>
            new RecentConnection { ProfileId = id, LastConnected = DateTimeOffset.UnixEpoch.AddDays(-index) }).ToArray();
        var entries = JumpListContent.Build([zulu, alpha, recent], new HashSet<Guid> { zulu.Id, alpha.Id, gone }, recents);
        Check(entries.Select(entry => (entry.Category, entry.Title)).SequenceEqual(
                [("Favourites", "alpha server"), ("Favourites", "Zulu server"), ("Recent", "Recent server")]),
            "favourites in name order, then recents not already shown; missing connections are skipped");
        Check(entries.All(entry => ConnectHandoff.Parse(entry.Arguments.Split(' ')) is { Kind: StartupRequestKind.Connect } request &&
                                   request.ProfileId == entry.ProfileId),
            "each item runs --connect with its own identifier");
        var text = string.Join("|", entries.Select(entry => $"{entry.Category}|{entry.Title}|{entry.Arguments}"));
        foreach (var detail in new[] { ".example.invalid", "synthetic-user", "synthetic note", "synthetic-tag", "Secret group" })
        {
            Check(!text.Contains(detail, StringComparison.OrdinalIgnoreCase), $"the jump list never shows '{detail}'");
        }

        var many = Enumerable.Range(0, 20).Select(index => Profile($"Server {index:00}", "Many")).ToArray();
        var capped = JumpListContent.Build(many, many.Take(15).Select(profile => profile.Id).ToHashSet(),
            many.Reverse().Select((profile, index) => new RecentConnection { ProfileId = profile.Id, LastConnected = DateTimeOffset.UnixEpoch.AddDays(-index) }));
        Check(capped.Count(entry => entry.Category == JumpListContent.FavouritesCategory) == JumpListContent.MaxFavourites &&
              capped.Count(entry => entry.Category == JumpListContent.RecentCategory) == JumpListContent.MaxRecent &&
              capped.Where(entry => entry.Category == JumpListContent.RecentCategory).Select(entry => entry.Title)
                  .SequenceEqual(["Server 19", "Server 18", "Server 17", "Server 16", "Server 15"]),
            "at most 10 favourites and 5 recents, most recent first");

        // Built from code points so no invisible or line-separator character sits raw in this source file.
        var messyName = string.Concat(" Line\r\nbreak\t", (char)0x200B, "name", (char)0x2028, "end", (char)0x2029, (char)0x85, " ");
        Check(JumpListContent.Title(messyName) == "Line break name end",
            "control, formatting and line-separator characters become single spaces");
        var longTitle = JumpListContent.Title(new string('x', 200));
        Check(longTitle.Length == JumpListContent.MaxTitleLength && longTitle.EndsWith('…'), "a long name is shortened with an ellipsis");
        var emoji = JumpListContent.Title(new string('x', 78) + "😀😀");
        Check(emoji.EndsWith('…') && !char.IsHighSurrogate(emoji[^2]), "shortening never splits a character");
    }

    private static void UndoEachOperation() => WithStore((store, directory) =>
    {
        var (alpha, beta, gamma) = Fixture();
        store.Save([alpha, beta, gamma]);
        var current = store.Load();

        // Ordinary saves: edit, remove and add.
        current = UndoRestores(store, current, () =>
        {
            var edited = current.Select(profile => profile.Copy()).ToList();
            edited[0].Name = "Renamed alpha";
            edited[0].Username = "changed";
            store.Save(edited);
            return edited;
        }, "edit");
        current = UndoRestores(store, current, () => { var left = current.Skip(1).ToList(); store.Save(left); return left; }, "remove");
        current = UndoRestores(store, current, () =>
        {
            var added = current.Append(Profile("Synthetic added", "Delta")).ToList();
            store.Save(added);
            return added;
        }, "add");

        // Reviewed changes: import, bulk edit, move and bulk remove.
        var import = Path.Combine(directory, "import.json");
        ProfileStore.Export(import, [Profile("Synthetic imported", "Imported")]);
        current = UndoRestores(store, current, () => Applied(store, store.PreviewImport(current, import)), "import");
        current = UndoRestores(store, current, () =>
            Applied(store, store.PreviewBulkEdit(current, [alpha.Id, beta.Id], new() { Username = "ops", AddTags = ["prod"] })), "bulk edit");
        current = UndoRestores(store, current, () => Applied(store, store.PreviewMoveToGroup(current, [alpha.Id, gamma.Id], "Parent/Child")), "move");
        current = UndoRestores(store, current, () => Applied(store, store.PreviewBulkRemove(current, [alpha.Id, gamma.Id])), "bulk remove");

        var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order().ToArray();
        var bytes = File.ReadAllBytes(store.FilePath);
        Check(ProfileUndo.Capture(store, "nothing", current, [alpha.Id], []) is not null &&
              Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order().SequenceEqual(files) &&
              File.ReadAllBytes(store.FilePath).SequenceEqual(bytes), "capturing an undo step writes nothing");
    });

    private static void UndoGuards() => WithStore((store, directory) =>
    {
        var (alpha, beta, gamma) = Fixture();
        store.Save([alpha, beta, gamma]);
        var before = store.Load();
        store.Save([alpha, beta]);
        var first = ProfileUndo.Capture(store, "removed gamma", before, [], [])!;

        // A second change ends the first step; only the second can be undone, once.
        var afterFirst = store.Load();
        store.Save([alpha]);
        var second = ProfileUndo.Capture(store, "removed beta", afterFirst, [], [])!;
        var points = store.GetRecoveryPoints().Count;
        Fails<ProfileUndoUnavailableException>(() => store.PreviewUndo(store.Load(), first));
        Check(store.GetRecoveryPoints().Count == points && store.Load().Single().Id == alpha.Id, "a refused undo writes nothing");
        store.Apply(store.PreviewUndo([alpha], second));
        Check(store.Load().Select(profile => profile.Id).SequenceEqual([alpha.Id, beta.Id]), "the second change is undone; the first stays");
        var restoredBytes = File.ReadAllBytes(store.FilePath);
        points = store.GetRecoveryPoints().Count;
        Fails<ProfileUndoUnavailableException>(() => store.PreviewUndo(store.Load(), second));
        Fails<ProfileUndoUnavailableException>(() => store.PreviewUndo(store.Load(), first));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(restoredBytes) && store.GetRecoveryPoints().Count == points,
            "restoring an earlier revision never revives its undo step or writes another recovery point");

        // An outside change ends the step and is kept byte for byte.
        var lastBefore = store.Load();
        store.Save([alpha]);
        var outsideStep = ProfileUndo.Capture(store, "removed beta", lastBefore, [], [])!;
        Fails<ProfileUndoUnavailableException>(() => store.PreviewUndo([alpha], second));
        Check(store.PreviewUndo([alpha], outsideStep).CanApply,
            "saving the same profiles again leaves only the latest undo step available");
        ProfileStore.Export(store.FilePath, [Profile("External change", "Outside")]);
        var outside = File.ReadAllBytes(store.FilePath);
        points = store.GetRecoveryPoints().Count;
        Fails<ProfileUndoUnavailableException>(() => store.PreviewUndo([alpha], outsideStep));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(outside) && store.GetRecoveryPoints().Count == points,
            "an outside change is kept and no recovery point is written");

        // A plan bound before an outside change is refused at Apply too.
        var reopened = new ProfileStore(store.FilePath);
        var reloaded = reopened.Load();
        reopened.Save([.. reloaded, alpha]);
        var late = ProfileUndo.Capture(reopened, "added alpha", reloaded, [], [])!;
        var plan = reopened.PreviewUndo([.. reloaded, alpha], late);
        ProfileStore.Export(reopened.FilePath, [beta]);
        Fails<ProfileSourceChangedException>(() => reopened.Apply(plan));
        Check(new ProfileStore(reopened.FilePath).Load().Single().Id == beta.Id, "a change between preview and apply is kept");

        // No undo when the store can't vouch for the file: nothing saved yet, or recovered from the backup.
        var empty = new ProfileStore(Path.Combine(directory, "empty", "connections.json"));
        empty.Load();
        Check(ProfileUndo.Capture(empty, "nothing", [], [], []) is null, "no undo before RDPlex has saved the file");
        var damaged = new ProfileStore(Path.Combine(directory, "damaged.json"));
        damaged.Load();
        damaged.Save([alpha]);
        damaged.Save([alpha, beta]);
        File.WriteAllText(damaged.FilePath, "[ damaged");
        var recovered = new ProfileStore(damaged.FilePath);
        recovered.Load();
        Check(recovered.RecoveredFromBackup && ProfileUndo.Capture(recovered, "nothing", [], [], []) is null,
            "no undo against connections recovered from the backup");
    });

    private static void UndoReferences() => WithStore((store, _) =>
    {
        var (alpha, beta, gamma) = Fixture();
        store.Save([alpha, beta, gamma]);
        var before = store.Load();
        var recents = new[]
        {
            new RecentConnection { ProfileId = alpha.Id, LastConnected = DateTimeOffset.UnixEpoch.AddDays(2) },
            new RecentConnection { ProfileId = gamma.Id, LastConnected = DateTimeOffset.UnixEpoch.AddDays(1) }
        };
        store.Save([gamma]);
        var undo = ProfileUndo.Capture(store, "removed 2", before, [alpha.Id, beta.Id, SyntheticId], recents)!;
        Check(!undo.Favourites.Contains(SyntheticId), "references to connections that weren't saved are dropped");

        // Only alpha comes back here; gamma's recent entry was updated since and beta stays as it is now.
        var currentRecents = new[] { new RecentConnection { ProfileId = gamma.Id, LastConnected = DateTimeOffset.UnixEpoch.AddDays(5) } };
        var (favourites, restored) = undo.RestoreReferences(new HashSet<Guid> { gamma.Id }, currentRecents, new HashSet<Guid> { alpha.Id });
        Check(favourites.SetEquals([alpha.Id, gamma.Id]), "the restored connection is a favourite again; others keep their state");
        Check(restored.Select(recent => recent.ProfileId).SequenceEqual([gamma.Id, alpha.Id]) &&
              restored[0].LastConnected == DateTimeOffset.UnixEpoch.AddDays(5),
            "its recent entry comes back in time order and newer entries are kept");
    });

    /// <summary>Through the real window: the jump list double, Ctrl+Z, the status action and --connect requests.</summary>
    public static void Desktop() => WithStore((store, directory) =>
    {
        var (alpha, beta, gamma) = Fixture();
        store.Save([alpha, beta, gamma]);
        var saved = new ProfileStore(store.FilePath).Load().Select(Describe).ToArray();
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new AppSettings
        {
            FavoriteProfileIds = [alpha.Id],
            RecentConnections = [new RecentConnection { ProfileId = beta.Id, LastConnected = DateTimeOffset.UnixEpoch }]
        });
        var publisher = new RecordingPublisher();
        var owner = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false, JumpListPublisher = publisher };
        var tabs = Find<TabControl>(owner, "WorkspaceTabs");
        WorkspaceTab? tab = null;
        try
        {
            owner.Show();
            Idle(owner);
            owner.ShortcutModifiers = () => ModifierKeys.Control;
            var list = Find<ListBox>(owner, "ConnectionsList");
            var status = Find<TextBlock>(owner, "StatusText");
            var action = Find<Button>(owner, "StatusActionButton");
            var undo = Registry(owner).Get("connection.undo");
            Check(undo.Shortcut == new Shortcut(Key.Z, ModifierKeys.Control) && !undo.AllowInTextInput && !undo.CanExecute(),
                "Ctrl+Z is registered, leaves text fields alone, and has nothing to undo at first");
            Check(publisher.Last.Select(entry => (entry.Category, entry.Title)).SequenceEqual(
                    [("Favourites", alpha.Name), ("Recent", beta.Name)]), "the jump list shows the favourite and the recent connection by name");

            // Remove two, then Ctrl+Z brings them back with their favourite and recent entries.
            ApplyBulk(owner, store.PreviewBulkRemove(owner.Profiles, [alpha.Id, beta.Id]));
            Check(owner.Profiles.Single().Id == gamma.Id && owner.FavoriteIds.Count == 0 && publisher.Last.Count == 0,
                "the removal leaves Favourites, Recent and the jump list");
            Check(action.Visibility == Visibility.Visible && Equals(action.Content, "Undo") &&
                  System.Windows.Automation.AutomationProperties.GetName(action) == "Undo the last change (removed 2 connection(s))",
                "the status offers a named Undo");
            var points = store.GetRecoveryPoints().Count;
            SendKey(list, Key.Z);
            Check(owner.Profiles.Select(profile => profile.Id).SequenceEqual([alpha.Id, beta.Id, gamma.Id]) &&
                  new ProfileStore(store.FilePath).Load().Select(Describe).SequenceEqual(saved), "Ctrl+Z puts the connections and the file back");
            Check(store.GetRecoveryPoints().Count == points + 1, "Undo saved a recovery point first");
            Check(owner.FavoriteIds.SetEquals([alpha.Id]) && settings.Load().RecentConnections.Single().ProfileId == beta.Id,
                "the favourite and the recent entry come back");
            Check(publisher.Last.Select(entry => entry.Title).SequenceEqual([alpha.Name, beta.Name]), "the jump list comes back");
            Check(status.Text.StartsWith("Undone: removed 2 connection(s).", StringComparison.Ordinal) && !undo.CanExecute(),
                "the status reports the undo, and there is no second step");
            var afterUndo = File.ReadAllBytes(store.FilePath);
            SendKey(list, Key.Z);
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(afterUndo) && store.GetRecoveryPoints().Count == points + 1,
                "a second Ctrl+Z changes nothing");

            // --connect: an open tab is selected; an unknown identifier opens nothing.
            var identity = SessionIdentity.Capture(beta);
            tab = new WorkspaceTab(identity, null!)
            {
                Container = new TabItem { Header = beta.Name, Content = new Border() },
                Snapshot = new(1, RdpSessionState.Connected, RdpEndReason.None, "Synthetic session", null, identity, null)
            };
            tab.Container.Tag = tab;
            owner.Tabs.Add(tab);
            tabs.Items.Add(tab.Container);
            var other = new TabItem { Header = "Synthetic other", Content = new Border() };
            tabs.Items.Add(other);
            tabs.SelectedItem = other;
            Idle(owner);
            Check(owner.HandleConnectRequest(beta.Id) == ConnectOutcome.SelectTab && ReferenceEquals(tabs.SelectedItem, tab.Container) &&
                  owner.Tabs.Count == 1 && list.SelectedItem is ConnectionProfile { } selected && selected.Id == beta.Id,
                "--connect for a connection with an open tab selects that tab and the connection");
            tabs.Items.Remove(other);
            Idle(owner);
            Check(owner.HandleConnectRequest(SyntheticId) == ConnectOutcome.Unknown && owner.Tabs.Count == 1 &&
                  status.Text == ConnectHandoff.UnknownMessage, "an unknown identifier opens nothing and says so");

            // Text fields keep their own Ctrl+Z; an outside change ends the undo step.
            ApplyBulk(owner, store.PreviewBulkRemove(owner.Profiles, [gamma.Id]));
            Check(undo.CanExecute(), "the removal offers Undo");
            SendKey(Find<TextBox>(owner, "SearchBox"), Key.Z);
            Check(owner.Profiles.All(profile => profile.Id != gamma.Id), "Ctrl+Z in the search box doesn't undo a connection change");
            ProfileStore.Export(store.FilePath, [Profile("External change", "Outside")]);
            var outside = File.ReadAllBytes(store.FilePath);
            points = store.GetRecoveryPoints().Count;
            SendKey(list, Key.Z);
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(outside) && store.GetRecoveryPoints().Count == points &&
                  status.Text == new ProfileUndoUnavailableException().Message && !undo.CanExecute(),
                "after an outside change Undo is refused, points to Restore profiles, and writes nothing");
        }
        finally
        {
            if (tab is not null)
            {
                owner.Tabs.Remove(tab);
                tabs.Items.Remove(tab.Container);
            }
            owner.Close();
        }
    });

    private sealed class RecordingPublisher : IJumpListPublisher
    {
        public IReadOnlyList<JumpListEntry> Last { get; private set; } = [];
        public void Publish(IReadOnlyList<JumpListEntry> entries) => Last = entries;
    }

    /// <summary>Applies one change, captures its undo step, and checks Undo puts back exactly the list from before.</summary>
    private static List<ConnectionProfile> UndoRestores(ProfileStore store, List<ConnectionProfile> before,
        Func<List<ConnectionProfile>> change, string operation)
    {
        var after = change();
        var undo = ProfileUndo.Capture(store, operation, before, [], []);
        Check(undo is not null, $"{operation} offers Undo");
        var plan = store.PreviewUndo(after, undo!);
        Check(plan.Kind == ProfileChangeKind.Undo && plan.CanApply, $"{operation} has an applicable undo plan");
        var point = store.Apply(plan);
        var saved = store.Load();
        Check(saved.Select(Describe).SequenceEqual(before.Select(Describe)), $"undoing {operation} puts back every profile, in order");
        Check(store.GetRecoveryPoints().Any(item => item.FilePath == point.FilePath) &&
              store.ReadRecoveryPoint(point).Select(profile => profile.Id).SequenceEqual(after.Select(profile => profile.Id)),
            $"undoing {operation} saved a recovery point of the list it replaced");
        return saved;
    }

    private static List<ConnectionProfile> Applied(ProfileStore store, ProfileChangePlan plan)
    {
        Check(plan.CanApply, $"the {plan.Kind} fixture changes something");
        store.Apply(plan);
        return store.Load();
    }

    private static string Describe(ConnectionProfile profile) =>
        $"{profile.Id}|{profile.Name}|{profile.Host}|{profile.Group}|{profile.Username}|{string.Join(",", profile.Tags ?? [])}|{profile.LocalResources}";

    private static (ConnectionProfile Alpha, ConnectionProfile Beta, ConnectionProfile Gamma) Fixture()
    {
        var alpha = Profile("Synthetic alpha", "Alpha");
        alpha.Username = "alice";
        alpha.Tags = ["web"];
        return (alpha, Profile("Synthetic beta", "Beta"), Profile("Synthetic gamma", "Gamma"));
    }

    private static ConnectionProfile Profile(string name, string group) =>
        new() { Name = name, Host = $"{group.ToLowerInvariant().Replace(' ', '-')}.example.invalid", Group = group };

    private static void ApplyBulk(MainWindow owner, ProfileChangePlan plan)
    {
        typeof(MainWindow).GetMethod("ApplyBulkChange", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, [plan]);
        Idle(owner);
    }

    /// <summary>A key through the window's own handler, as BulkEditChecks sends Enter.</summary>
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
        var directory = Directory.CreateTempSubdirectory("rdcm-s19-");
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

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"S19 check failed: {scenario}");
    }

    private static void Fails<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
