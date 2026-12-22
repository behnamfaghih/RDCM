using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

/// <summary>
/// S15 (A3): multi-select and bulk edit. Synthetic profiles in temporary folders only; no Remote Desktop host is
/// contacted. Session tabs are synthetic (no ActiveX control), so the reconnect prompt for a live session is a manual check.
/// </summary>
internal static class BulkEditChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("S15 selection rules: 'N selected' only for two or more, single-only and all-selected reasons, tag splitting and Keep current labels",
            SelectionRules);
        run("S15 bulk edit plan: only the fields set change, mixed groups, usernames, tags and resources stay mixed, all-default resources write no member, and invalid edits are refused",
            MixedValues);
        run("S15 bulk apply: a recovery point of the reviewed profiles is saved first, the file keeps 1.5.3's members, and restoring it undoes the edit and the removal",
            ApplyAndRecover);
        run("S15 stale bulk reviews: a newer save, an outside change or another store refuses Apply, writes nothing and keeps no recovery point",
            StaleReviews);
    }

    private static void SelectionRules()
    {
        Check(ProfileSelection.Announcement(0) == "" && ProfileSelection.Announcement(1) == "" &&
              ProfileSelection.Announcement(2) == "2 selected" && ProfileSelection.Announcement(12) == "12 selected",
            "'N selected' is announced only for two or more connections");
        Check(ProfileSelection.SingleOnlyReason(0) == "Select a connection first." && ProfileSelection.SingleOnlyReason(1) is null &&
              ProfileSelection.SingleOnlyReason(3)!.StartsWith("3 connections are selected.", StringComparison.Ordinal),
            "single-connection commands explain a multiple selection");
        Check(ProfileSelection.AllSelectedReason(1, minimum: 2)!.Contains("Ctrl or Shift", StringComparison.Ordinal) &&
              ProfileSelection.AllSelectedReason(2, minimum: 2) is null && ProfileSelection.AllSelectedReason(1) is null &&
              ProfileSelection.AllSelectedReason(0) == "Select a connection first.",
            "commands for every selected connection explain what to select");
        Check(BulkEditDialog.SplitTags(" a, b;;c ,").SequenceEqual(["a", "b", "c"]), "tags split on commas and semicolons, ignoring blanks");
        Check(BulkEditDialog.Choices(RdpResource.Drives, null)[0].Label == "Keep current (mixed)" &&
              BulkEditDialog.Choices(RdpResource.Drives, RedirectionPreference.Allow)[0].Label == "Keep current (Allow all)" &&
              BulkEditDialog.Choices(RdpResource.Clipboard, RedirectionPreference.Default)[0].Value is null,
            "Keep current names the shared value or 'mixed' and changes nothing");
    }

    private static void MixedValues()
    {
        var (alpha, beta, gamma) = Fixture();
        var current = new[] { alpha, beta, gamma };
        var shared = SharedProfileValues.From([alpha, beta]);
        Check(shared.Group is null && shared.Username is null && shared.Resources[RdpResource.Drives] is null &&
              shared.Resources[RdpResource.Clipboard] == RedirectionPreference.Default &&
              shared.CommonTags.SequenceEqual(["web"]) && shared.AnyTags.Contains("db"),
            "the shared values report mixed groups, usernames and drives, and the common and partial tags");

        var tags = ProfileChangePlan.BulkEdit(current, [alpha.Id, beta.Id], new() { AddTags = ["prod"], RemoveTags = ["db"] });
        Check(tags.Kind == ProfileChangeKind.BulkEdit && tags.CanApply && tags.ChangedIds.SequenceEqual([alpha.Id, beta.Id]) &&
              tags.Rows.Select(row => row.Action).SequenceEqual(["Change", "Change"]), "a tag edit changes both selected profiles");
        Check(tags.After[0].Group == "Alpha" && tags.After[1].Group == "Beta" && tags.After[0].Username == "alice" &&
              tags.After[1].Username == "" && tags.After[0].LocalResources == alpha.LocalResources && tags.After[1].LocalResources is null,
            "fields the edit doesn't set keep each profile's own value");
        Check(tags.After[0].Tags!.SequenceEqual(["prod", "web"]) && tags.After[1].Tags!.SequenceEqual(["prod", "web"]),
            "tags are added and removed per profile, in the store's sorted order");
        Check(Same(tags.After[2], gamma) && Same(tags.Before[0], alpha), "an unselected profile and the reviewed originals are unchanged");

        var drives = ProfileChangePlan.BulkEdit(current, [alpha.Id, beta.Id],
            new() { Resources = new Dictionary<RdpResource, RedirectionPreference> { [RdpResource.Drives] = RedirectionPreference.Default } });
        Check(drives.ChangedIds.SequenceEqual([alpha.Id]) && drives.After[0].LocalResources is null &&
              drives.Rows.Select(row => row.Action).SequenceEqual(["Change", "Keep"]),
            "all-default resources write no LocalResources member, and a matching profile is kept");

        var blank = ProfileChangePlan.BulkEdit(current, [alpha.Id], new() { Group = "  " });
        Check(blank.After[0].Group == "General", "a blank group becomes General, as in the editor");
        var missing = ProfileChangePlan.BulkEdit(current, [alpha.Id, Guid.NewGuid()], new() { Username = "ops" });
        Check(missing.ChangedIds.SequenceEqual([alpha.Id]) && missing.Rows[^1].Action == "Skip" &&
              missing.Rows[^1].Reason.Contains("no longer saved", StringComparison.Ordinal),
            "a selected profile that is no longer saved is skipped with its reason");
        var gone = ProfileChangePlan.BulkRemove(current, [Guid.NewGuid()]);
        Check(!gone.CanApply && gone.Rows.Single().Action == "Skip", "removing only profiles that are gone can't be applied");

        Fails<ArgumentException>(() => ProfileChangePlan.BulkEdit(current, [alpha.Id], new() { AddTags = ["x"], RemoveTags = ["X"] }));
        Fails<ArgumentException>(() => ProfileChangePlan.BulkEdit(current, [alpha.Id], new() { Group = "a\nb" }));
        Fails<ArgumentException>(() => ProfileChangePlan.BulkEdit(current, [alpha.Id], new() { Username = "a\rb" }));
    }

    private static void ApplyAndRecover() => WithStore((store, _) =>
    {
        var (alpha, beta, gamma) = Fixture();
        alpha.LocalResources = null;
        store.Save([alpha, beta, gamma]);
        var plan = store.PreviewBulkEdit(store.Load(), [alpha.Id, beta.Id], new() { Group = "Moved" });
        Check(store.GetRecoveryPoints().Count == 0, "reviewing writes no recovery point");
        var point = store.Apply(plan);
        var saved = store.Load();
        Check(saved.Select(profile => profile.Group).SequenceEqual(["Moved", "Moved", "Gamma"]) &&
              saved[0].Username == "alice" && saved[1].Tags!.SequenceEqual(["db", "web"]), "Apply saves only the reviewed change");
        Check(!File.ReadAllText(store.FilePath).Contains("LocalResources", StringComparison.Ordinal),
            "profiles without resources still have no LocalResources member, so 1.5.3 reads them unchanged");
        var before = store.ReadRecoveryPoint(point);
        Check(before.Select(profile => profile.Group).SequenceEqual(["Alpha", "Beta", "Gamma"]), "the recovery point holds the profiles before the edit");

        var remove = store.PreviewBulkRemove(store.Load(), [alpha.Id, gamma.Id]);
        Check(remove.Kind == ProfileChangeKind.BulkRemove && remove.Rows.All(row => row.Action == "Remove"), "the removal lists each profile");
        var removalPoint = store.Apply(remove);
        Check(store.Load().Single().Id == beta.Id && store.ReadRecoveryPoint(removalPoint).Count == 3,
            "the removal keeps the rest and its recovery point holds all three");

        store.Apply(store.PreviewRestore(store.Load(), removalPoint));
        Check(store.Load().Select(profile => profile.Id).SequenceEqual([alpha.Id, beta.Id, gamma.Id]), "restoring brings removed profiles back with their ids");
        store.Apply(store.PreviewRestore(store.Load(), point));
        Check(store.Load().Select(profile => profile.Group).SequenceEqual(["Alpha", "Beta", "Gamma"]), "restoring the first point undoes the edit");
    });

    private static void StaleReviews() => WithStore((store, directory) =>
    {
        var (alpha, beta, gamma) = Fixture();
        store.Save([alpha, beta, gamma]);
        var edit = store.PreviewBulkEdit(store.Load(), [alpha.Id, beta.Id], new() { Group = "Moved" });
        var remove = store.PreviewBulkRemove(store.Load(), [alpha.Id]);
        store.Save([alpha, beta, gamma, Profile("Newer save", "Delta")]);
        Fails<ProfileSourceChangedException>(() => store.Apply(edit));
        Fails<ProfileSourceChangedException>(() => store.Apply(remove));
        Check(store.Load().Count == 4, "a newer save is kept");

        edit = store.PreviewBulkEdit(store.Load(), [alpha.Id], new() { Username = "ops" });
        var outside = Profile("External change", "Outside");
        ProfileStore.Export(store.FilePath, [outside]);
        var outsideBytes = File.ReadAllBytes(store.FilePath);
        Fails<ProfileSourceChangedException>(() => store.Apply(edit));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(outsideBytes), "an outside change is kept byte for byte");

        var other = new ProfileStore(Path.Combine(directory, "other.json"));
        other.Load();
        Fails<ProfileSourceChangedException>(() => other.Apply(store.PreviewBulkRemove(store.Load(), [outside.Id])));
        Check(store.GetRecoveryPoints().Count == 0 && other.GetRecoveryPoints().Count == 0, "refused changes keep no recovery point");
    });

    /// <summary>Selection, announcement and command availability in the real main window.</summary>
    public static void SelectionDesktop() => WithStore((store, directory) =>
    {
        var (alpha, beta, gamma) = Fixture();
        // A13: Wake is offered only when a selected connection has a MAC address; alpha is in every non-empty selection here.
        alpha.WakeOnLan = new ProfileWakeOnLan { MacAddress = "00-00-5E-00-53-01" };
        store.Save([alpha, beta, gamma]);
        var owner = new MainWindow(store, new AppSettingsStore(Path.Combine(directory, "settings.json"))) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            owner.Show();
            Idle(owner);
            var list = Find<ListBox>(owner, "ConnectionsList");
            var count = Find<TextBlock>(owner, "SelectionCountText");
            var registry = Registry(owner);
            Check(list.SelectionMode == SelectionMode.Extended, "the connection list uses Extended selection, so Shift and Ctrl extend it");
            Check(AutomationProperties.GetLiveSetting(count) == AutomationLiveSetting.Polite, "the selection count is a polite live region");

            var states = new Dictionary<int, Dictionary<string, bool>>();
            foreach (var selected in new[] { 0, 1, 2 })
            {
                Select(owner, list, new[] { alpha, beta, gamma }[..selected]);
                states[selected] = registry.Commands.ToDictionary(command => command.Id, command => command.CanExecute());
                Check(count.Text == ProfileSelection.Announcement(selected) &&
                      count.Visibility == (selected > 1 ? Visibility.Visible : Visibility.Collapsed),
                    $"with {selected} selected the list shows '{count.Text}' ({count.Visibility})");
                Check(states[selected]["connection.edit"] == (selected == 1) && states[selected]["connection.connect"] == (selected == 1),
                    $"Edit and Connect need exactly one connection ({selected} selected)");
            }

            // Every command whose availability follows the selection declares how it treats several connections.
            foreach (var command in registry.Commands)
            {
                var changes = states[0][command.Id] != states[1][command.Id] || states[1][command.Id] != states[2][command.Id];
                Check(!changes || command.MultiSelection != MultiSelectionBehaviour.NotSelectionBased,
                    $"{command.Id} follows the selection but declares no multi-selection behaviour");
                if (command.MultiSelection == MultiSelectionBehaviour.SingleOnly)
                {
                    Check(states[1][command.Id] && !states[2][command.Id], $"{command.Id} runs for exactly one connection");
                }
                if (command.MultiSelection == MultiSelectionBehaviour.AllSelected)
                {
                    Check(states[2][command.Id], $"{command.Id} runs for every selected connection");
                }
            }
            foreach (var id in new[] { "connection.connect", "connection.edit", "connection.duplicate", "connection.favorite" })
            {
                Check(registry.Get(id).MultiSelection == MultiSelectionBehaviour.SingleOnly &&
                      registry.Get(id).UnavailableReason?.Invoke()?.StartsWith("2 connections are selected.", StringComparison.Ordinal) == true,
                    $"{id} is single-only and Go to… explains why with two selected");
            }
            Check(registry.Get("connection.bulkedit").MultiSelection == MultiSelectionBehaviour.AllSelected &&
                  registry.Get("connection.remove").MultiSelection == MultiSelectionBehaviour.AllSelected,
                "Edit together and Remove act on every selected connection");

            // The context menu follows the same rules and names the removal's size.
            var menu = list.ContextMenu!.Items.OfType<MenuItem>().ToArray();
            Check(menu.Where(item => Equals(item.Tag, "single")).All(item => !item.IsEnabled) &&
                  Find<MenuItem>(owner, "BulkEditMenuItem").IsEnabled && Find<MenuItem>(owner, "ListRemoveMenuItem").IsEnabled &&
                  AutomationProperties.GetName(Find<MenuItem>(owner, "ListRemoveMenuItem")) == "Remove 2 selected connections",
                "with two selected the menu offers Edit together and 'Remove 2 selected connections' only");

            // Enter on a list item with several selected explains instead of connecting.
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(owner.Profiles.First(profile => profile.Id == alpha.Id));
            Check(item is not null, "the selected connection has a list item");
            SendKey(item!, Key.Enter);
            Idle(owner);
            Check(owner.Tabs.Count == 0 && Find<TextBlock>(owner, "StatusText").Text.StartsWith("2 connections are selected.", StringComparison.Ordinal),
                "Enter with two selected opens no tab and says why");

            // Select All, isolated in two boundaries. WPF's ListBox binds Ctrl+A to its own private SelectAllCommand
            // (not ApplicationCommands.SelectAll), whose handler calls ListBox.SelectAll() in Extended mode.
            // Boundary 1, RDCM's part: selecting every connection updates the count, the commands and the menu.
            Select(owner, list, [alpha, beta]);
            list.SelectAll();
            Idle(owner);
            Check(list.SelectedItems.Count == 3 && count.Text == "3 selected" && count.Visibility == Visibility.Visible,
                $"selecting every connection announces it: {list.SelectedItems.Count} selected, '{count.Text}'");
            Check(!registry.Get("connection.edit").CanExecute() && !registry.Get("connection.connect").CanExecute() &&
                  AutomationProperties.GetName(Find<MenuItem>(owner, "ListRemoveMenuItem")) == "Remove 3 selected connections",
                "with every connection selected Edit and Connect wait for one, and Remove names all three");

            // Boundary 2, the Ctrl+A route: the list's own Select All command is available in Extended mode and selects all.
            var selectAll = typeof(ListBox).GetField("SelectAllCommand", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as RoutedCommand;
            Check(selectAll is not null, "WPF's ListBox exposes the Select All command that Ctrl+A runs");
            Select(owner, list, [alpha]);
            Check(selectAll!.CanExecute(null, list), "the connection list accepts Select All (Ctrl+A) in Extended mode");
            selectAll.Execute(null, list);
            Idle(owner);
            Check(list.SelectedItems.Count == 3 && count.Text == "3 selected", $"Ctrl+A's command selects every connection: '{count.Text}'");
            Check(owner.Tabs.Count == 0, "selection never opens or closes a session");
        }
        finally
        {
            owner.Close();
        }
    });

    /// <summary>Bulk edit and removal through the real dialogs, review and store.</summary>
    public static void BulkDesktop() => WithStore((store, directory) =>
    {
        var (alpha, beta, gamma) = Fixture();
        store.Save([alpha, beta, gamma]);
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new AppSettings
        {
            FavoriteProfileIds = [alpha.Id, gamma.Id],
            RecentConnections = [new RecentConnection { ProfileId = beta.Id, LastConnected = DateTimeOffset.UnixEpoch }]
        });
        var owner = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        var tabs = Find<TabControl>(owner, "WorkspaceTabs");
        WorkspaceTab? tab = null;
        try
        {
            owner.Show();
            Idle(owner);
            var list = Find<ListBox>(owner, "ConnectionsList");
            var registry = Registry(owner);
            var identity = SessionIdentity.Capture(alpha);
            tab = new WorkspaceTab(identity, null!)
            {
                Container = new TabItem { Header = alpha.Name, Content = new Border() },
                Snapshot = new(1, RdpSessionState.Connected, RdpEndReason.None, "Synthetic session", null, identity, null)
            };
            tab.Container.Tag = tab;
            owner.Tabs.Add(tab);
            tabs.Items.Add(tab.Container);
            Invoke(owner, "UpdateWorkspace");
            Select(owner, list, [alpha, beta]);
            var original = File.ReadAllBytes(store.FilePath);

            // Cancel in the editor writes nothing; it shows mixed values.
            Drive(owner, registry.Get("connection.bulkedit").Execute, window =>
            {
                var dialog = Expect<BulkEditDialog>(window);
                Check(Find<TextBlock>(dialog, "SelectionSummary").Text.StartsWith("2 connections selected.", StringComparison.Ordinal) &&
                      Find<TextBlock>(dialog, "GroupCurrent").Text.Contains("mixed", StringComparison.Ordinal) &&
                      Find<TextBlock>(dialog, "UsernameCurrent").Text.Contains("mixed", StringComparison.Ordinal) &&
                      Find<TextBlock>(dialog, "TagsCurrent").Text.Contains("On some", StringComparison.Ordinal) &&
                      Find<ComboBox>(dialog, "DrivesChoice").SelectedItem?.ToString() == "Keep current (mixed)" &&
                      Find<ComboBox>(dialog, "ClipboardChoice").SelectedItem?.ToString() == "Keep current (Default)",
                    "the editor names the selection and its mixed and shared values");
                Click(dialog, "CancelButton");
            });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(original) && store.GetRecoveryPoints().Count == 0, "Cancel in the editor writes nothing");

            // Cancel in the review writes nothing.
            Drive(owner, registry.Get("connection.bulkedit").Execute, window =>
            {
                Find<TagField>(window, "AddTagsField").Input.Text = "prod";
                Click(Expect<BulkEditDialog>(window), "ReviewButton");
            }, window =>
            {
                var review = Expect<ProfileReviewDialog>(window);
                Check(review.Plan is { Kind: ProfileChangeKind.BulkEdit, CanApply: true } &&
                      review.Title == "Review changes to selected connections" &&
                      (string)Find<Button>(review, "ApplyButton").Content == "_Apply changes" &&
                      review.Plan.Rows.Count(row => row.Action == "Change") == 2, "Review changes opens the bulk review");
                Click(review, "CancelButton");
            });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(original) && store.GetRecoveryPoints().Count == 0, "Cancel in the review writes nothing");

            // Data changed outside RDCM while reviewing: Apply is refused and the outside change is kept.
            Drive(owner, registry.Get("connection.bulkedit").Execute, window =>
            {
                Find<ComboBox>(window, "GroupBox").Text = "Moved";
                Click(Expect<BulkEditDialog>(window), "ReviewButton");
            }, window =>
            {
                ProfileStore.Export(store.FilePath, [Profile("External change", "Outside")]);
                Click(Expect<ProfileReviewDialog>(window), "ApplyButton");
            }, window =>
            {
                Check(window is ChoiceDialog && window.Title == "Connections changed", $"a stale review reports 'Profiles changed', not '{window.Title}'");
                window.Close();
            });
            Check(store.GetRecoveryPoints().Count == 0 && owner.Profiles.Select(profile => profile.Group).OrderBy(group => group)
                    .SequenceEqual(["Alpha", "Beta", "Gamma"]), "a stale review writes no recovery point and leaves the list as it was");
            Check(new ProfileStore(store.FilePath).Load().Single().Name == "External change", "the outside change is kept");
            File.WriteAllBytes(store.FilePath, original);

            // Apply: mixed values the edit doesn't set stay mixed; a recovery point holds the profiles before it.
            Drive(owner, registry.Get("connection.bulkedit").Execute, window =>
            {
                Find<TagField>(window, "AddTagsField").Input.Text = "prod";
                Find<CheckBox>(window, "ChangeUsername").IsChecked = true;
                Find<TextBox>(window, "UsernameBox").Text = "ops";
                Find<ComboBox>(window, "ClipboardChoice").SelectedIndex = 3;
                Click(Expect<BulkEditDialog>(window), "ReviewButton");
            }, window => Click(Expect<ProfileReviewDialog>(window), "ApplyButton"));
            var saved = new ProfileStore(store.FilePath).Load().ToDictionary(profile => profile.Id);
            Check(saved[alpha.Id].Group == "Alpha" && saved[beta.Id].Group == "Beta" && saved[gamma.Id].Group == "Gamma",
                "groups the edit didn't set stay mixed");
            Check(saved[alpha.Id].Username == "ops" && saved[beta.Id].Username == "ops" && saved[gamma.Id].Username == "",
                "the username changes on the selected profiles only");
            Check(saved[alpha.Id].Tags!.SequenceEqual(["prod", "web"]) && saved[beta.Id].Tags!.SequenceEqual(["db", "prod", "web"]),
                "tags are added to each selected profile's own tags");
            Check(saved[alpha.Id].LocalResources is { Clipboard: RedirectionPreference.Block, Drives: RedirectionPreference.Allow } &&
                  saved[beta.Id].LocalResources is { Clipboard: RedirectionPreference.Block, Drives: RedirectionPreference.Default } &&
                  saved[gamma.Id].LocalResources is null, "the clipboard changes and each profile keeps its own drives");
            var points = store.GetRecoveryPoints();
            Check(points.Count == 1 && store.ReadRecoveryPoint(points[0]).First(profile => profile.Id == alpha.Id).Username == "alice",
                "Apply saved one recovery point holding the profiles before the edit");
            Check(list.SelectedItems.Count == 2 && Find<TextBlock>(owner, "SelectionCountText").Text == "2 selected",
                "the edited connections stay selected and announced");
            Check(owner.Tabs.Single() == tab && tab.Identity == identity && tab.Identity.Username == "alice" && tabs.Items.Contains(tab.Container),
                "the open session tab stays open with the settings it started with");
            Check(Find<TextBlock>(owner, "StatusText").Text.StartsWith("Changed 2 connection(s). A recovery point was saved.", StringComparison.Ordinal),
                "the status reports the change and the recovery point");

            // Delete with two selected reviews removing both.
            Drive(owner, registry.Get("connection.remove").Execute, window =>
            {
                var review = Expect<ProfileReviewDialog>(window);
                Check(review.Plan is { Kind: ProfileChangeKind.BulkRemove } && review.Title == "Review removal of selected connections" &&
                      (string)Find<Button>(review, "ApplyButton").Content == "_Remove connections" &&
                      review.Plan.Rows.Count(row => row.Action == "Remove") == 2, "Remove with two selected opens the removal review");
                Click(review, "ApplyButton");
            });
            Check(owner.Profiles.Single().Id == gamma.Id && new ProfileStore(store.FilePath).Load().Single().Id == gamma.Id,
                "the selected profiles are removed from the list and the file");
            Check(owner.FavoriteIds.SetEquals([gamma.Id]) && settings.Load().RecentConnections.Count == 0,
                "removed profiles leave Favourites and Recent");
            points = store.GetRecoveryPoints();
            Check(points.Count == 2 && store.ReadRecoveryPoint(points[0]).Count == 3, "the removal saved a recovery point of all three first");
            Check(owner.Tabs.Single() == tab && tab.Identity == identity && tabs.Items.Contains(tab.Container),
                "the session tab of a removed profile stays open");
            Check(Find<TextBlock>(owner, "StatusText").Text.Contains("open sessions stay connected", StringComparison.Ordinal),
                "the status says open sessions stay connected");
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

    private static (ConnectionProfile Alpha, ConnectionProfile Beta, ConnectionProfile Gamma) Fixture()
    {
        var alpha = Profile("Synthetic alpha", "Alpha");
        alpha.Username = "alice";
        alpha.Tags = ["web"];
        alpha.LocalResources = new RdpLocalResources { Drives = RedirectionPreference.Allow };
        var beta = Profile("Synthetic beta", "Beta");
        beta.Tags = ["db", "web"];
        return (alpha, beta, Profile("Synthetic gamma", "Gamma"));
    }

    private static ConnectionProfile Profile(string name, string group) =>
        new() { Name = name, Host = $"{group.ToLowerInvariant()}.example.invalid", Group = group };

    private static bool Same(ConnectionProfile left, ConnectionProfile right) =>
        left.Id == right.Id && left.Name == right.Name && left.Group == right.Group && left.Username == right.Username &&
        (left.Tags ?? []).SequenceEqual(right.Tags ?? []) && left.LocalResources == right.LocalResources;

    private static void Select(MainWindow owner, ListBox list, IEnumerable<ConnectionProfile> profiles)
    {
        list.SelectedItems.Clear();
        var ids = profiles.Select(profile => profile.Id).ToHashSet();
        foreach (var profile in owner.Profiles.Where(profile => ids.Contains(profile.Id))) list.SelectedItems.Add(profile);
        Idle(owner);
    }

    /// <summary>Opens a modal flow and runs one step on each dialog it shows, in order.</summary>
    private static void Drive(MainWindow owner, Action open, params Action<Window>[] steps)
    {
        var index = 0;
        var attempts = 0;
        var done = false;
        Window? last = null;
        ExceptionDispatchInfo? failure = null;
        void Next() => owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Step);
        void Step()
        {
            if (done || failure is not null || index >= steps.Length) return;
            var modal = Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.Owner == owner && window.IsVisible);
            if (modal is null || ReferenceEquals(modal, last))
            {
                if (++attempts < 500) Next();
                return;
            }
            last = modal;
            attempts = 0;
            try
            {
                steps[index++](modal);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal.Close();
                return;
            }
            if (index < steps.Length) Next();
        }
        Next();
        try
        {
            open();
            Idle(owner);
        }
        finally
        {
            done = true;
        }
        failure?.Throw();
        Check(index == steps.Length, $"the flow showed {index} of {steps.Length} expected dialogs");
    }

    private static T Expect<T>(Window window) where T : Window =>
        window as T ?? throw new InvalidOperationException($"Expected {typeof(T).Name}, found {window.GetType().Name} '{window.Title}'.");

    private static void Click(Window window, string name) =>
        ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(window, name))).Invoke();

    private static void SendKey(FrameworkElement element, Key key)
    {
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(input);
        if (!input.Handled)
        {
            input.RoutedEvent = Keyboard.KeyDownEvent;
            element.RaiseEvent(input);
        }
    }

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Invoke(MainWindow owner, string method) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes)!.Invoke(owner, null);

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-s15-");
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
        if (!condition) throw new InvalidOperationException($"S15 check failed: {scenario}");
    }

    private static void Fails<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
