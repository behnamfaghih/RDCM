using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;

/// <summary>A5: each saved connection's row says when its last attempt was and how it ended, kept in settings.json.</summary>
internal static class LastAttemptChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.NonPublic | BindingFlags.Instance;

    public static void Desktop()
    {
        // A reserved loopback port: nothing listens, so the tabs never reach a remote computer.
        using var reserved = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        reserved.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)reserved.LocalEndPoint!).Port;
        var directory = Directory.CreateTempSubdirectory("rdcm-a5-");
        try
        {
            var store = new ProfileStore(Path.Combine(directory.FullName, "connections.json"));
            store.Load();
            store.Save(
            [
                new ConnectionProfile { Name = "Synthetic first", Host = "127.0.0.1", Port = port, Group = "Lab" },
                new ConnectionProfile { Name = "Synthetic second", Host = "127.0.0.1", Port = port, Username = "lab\\synthetic", Group = "Lab" }
            ]);
            var settingsPath = Path.Combine(directory.FullName, "settings.json");
            var owner = new MainWindow(store, new AppSettingsStore(settingsPath)) { ShowActivated = false, ShowInTaskbar = false };
            try
            {
                owner.Show();
                Idle(owner);
                var list = Find<ListBox>(owner, "ConnectionsList");
                var first = owner.Profiles.Single(profile => profile.Name == "Synthetic first");
                var second = owner.Profiles.Single(profile => profile.Name == "Synthetic second");
                Check(RowText(list, first) == "" && !ItemStatus(list, first).Contains("Last attempt") &&
                      TipLine(list, first).Visibility == Visibility.Collapsed &&
                      (!File.Exists(settingsPath) || !File.ReadAllText(settingsPath).Contains("LastAttempts")),
                    "nothing is shown or saved before the first attempt");

                // A failed attempt stays on the row after its tab closes, and in settings.json.
                var sequence = 1_000_000L;
                var before = DateTimeOffset.Now;
                var tab = Open(owner, first);
                Apply(owner, tab, RdpSessionState.Connecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Failed, ++sequence, RdpEndReason.ConnectFailed, RdpFailureCategory.AddressNotFound);
                CloseAll(owner);
                var after = DateTimeOffset.Now;
                var saved = Saved(settingsPath, first);
                Check(saved is { Outcome: "Failed", Failure: "AddressNotFound" } && saved.At >= before.AddSeconds(-1) && saved.At <= after.AddSeconds(1),
                    $"the failure is saved with its category and time (outcome {saved?.Outcome}, failure {saved?.Failure})");
                Check(RowText(list, first) == $"Couldn't find the remote computer · {When(saved!)}" &&
                      ItemStatus(list, first).Contains("Last attempt failed"),
                    $"the row's tooltip and status say how the last attempt ended (tooltip line: {RowText(list, first)}; status: {ItemStatus(list, first)})");
                Check(ShownTipLine(list, first) == $"Last attempt: Couldn't find the remote computer · {When(saved!)}",
                    $"the tooltip shows the line once something is known (shown: {ShownTipLine(list, first)})");
                Check(ShownTipLine(list, second) == "", $"a connection never tried has no line in its tooltip (shown: {ShownTipLine(list, second)})");

                // A connection replaces it; a later disconnection by the user doesn't.
                tab = Open(owner, first);
                Apply(owner, tab, RdpSessionState.Connecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Connected, ++sequence);
                Apply(owner, tab, RdpSessionState.Disconnected, ++sequence, RdpEndReason.UserDisconnected);
                saved = Saved(settingsPath, first);
                Check(saved is { Outcome: "Connected", Failure: null } && RowText(list, first) == $"Connected · {When(saved)}" &&
                      !ItemStatus(list, first).Contains("Last attempt failed"),
                    $"a connection is the last attempt, and disconnecting keeps it (tooltip line: {RowText(list, first)})");

                // A disconnection the user asked for that ends in a control error isn't a failed attempt.
                Apply(owner, tab, RdpSessionState.Connecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Connected, ++sequence);
                Apply(owner, tab, RdpSessionState.Disconnecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Failed, ++sequence, RdpEndReason.ControlError);
                saved = Saved(settingsPath, first);
                Check(saved is { Outcome: "Connected" } && !ItemStatus(list, first).Contains("Last attempt failed"),
                    $"a failed disconnection keeps Connected (outcome {saved?.Outcome})");

                // The control failing without a category is a Remote Desktop problem, not "Couldn't connect".
                Apply(owner, tab, RdpSessionState.Connecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Connected, ++sequence);
                Apply(owner, tab, RdpSessionState.Failed, ++sequence, RdpEndReason.ControlError);
                saved = Saved(settingsPath, first);
                Check(saved is { Outcome: "Failed", Failure: "ClientError" } && RowText(list, first) == $"Remote Desktop problem · {When(saved)}",
                    $"a control error is recorded as a Remote Desktop problem (tooltip line: {RowText(list, first)})");

                // A connection lost later is recorded as lost.
                Apply(owner, tab, RdpSessionState.Connecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Connected, ++sequence);
                Apply(owner, tab, RdpSessionState.Failed, ++sequence, RdpEndReason.ConnectionLost, RdpFailureCategory.TimedOut);
                saved = Saved(settingsPath, first);
                Check(saved is { Outcome: "ConnectionLost", Failure: "TimedOut" } && RowText(list, first) == $"Connection lost · {When(saved)}",
                    $"a lost connection is recorded as lost (tooltip line: {RowText(list, first)})");
                CloseAll(owner);

                // A cancelled attempt; a Quick Connect session is never recorded.
                tab = Open(owner, second);
                Apply(owner, tab, RdpSessionState.Connecting, ++sequence);
                Apply(owner, tab, RdpSessionState.Disconnected, ++sequence, RdpEndReason.ConnectionCancelled);
                typeof(MainWindow).GetMethod("OpenQuickConnect", NonPublicInstance)!
                    .Invoke(owner, [new QuickConnectEndpoint("127.0.0.1", port, "lab\\private")]);
                Idle(owner);
                var quick = owner.Tabs.Single(item => item.Identity.IsTransient);
                Apply(owner, quick, RdpSessionState.Failed, ++sequence, RdpEndReason.ConnectFailed, RdpFailureCategory.Unreachable);
                CloseAll(owner);
                saved = Saved(settingsPath, second);
                var all = new AppSettingsStore(settingsPath).Load().LastAttempts ?? [];
                var text = File.ReadAllText(settingsPath);
                Check(saved is { Outcome: "Cancelled" } && RowText(list, second) == $"Cancelled · {When(saved)}" && all.Count == 2 &&
                      !text.Contains("lab\\\\private") && !text.Contains("lab\\\\synthetic") && !text.Contains("127.0.0.1") && !text.Contains("Synthetic"),
                    $"a cancelled attempt is recorded, Quick Connect isn't, and no address or user name is saved ({all.Count} entries)");
            }
            finally
            {
                owner.Close();
            }

            // Read back by a new window: the row still says how the last attempt ended.
            var reopened = new MainWindow(store, new AppSettingsStore(settingsPath)) { ShowActivated = false, ShowInTaskbar = false };
            try
            {
                reopened.Show();
                Idle(reopened);
                var list = Find<ListBox>(reopened, "ConnectionsList");
                var second = reopened.Profiles.Single(profile => profile.Name == "Synthetic second");
                Check(RowText(list, second).StartsWith("Cancelled · ", StringComparison.Ordinal), "the last attempt is read back after a restart");
            }
            finally
            {
                reopened.Close();
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>The persistence rules, without a window.</summary>
    public static void Settings()
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-a5-settings-");
        try
        {
            // A default file is written as before, and loading and saving it changes nothing.
            var path = Path.Combine(directory.FullName, "settings.json");
            var store = new AppSettingsStore(path);
            store.Load();
            store.Save(new AppSettings());
            var written = File.ReadAllBytes(path);
            var again = new AppSettingsStore(path);
            again.Save(again.Load());
            Check(!File.ReadAllText(path).Contains("LastAttempts") && File.ReadAllBytes(path).SequenceEqual(written), "a default file keeps its shape");

            // Entries without an id, an outcome or a time are dropped; one per connection, the newest; none is no field.
            var id = Guid.NewGuid();
            var now = DateTimeOffset.Now;
            var settings = new AppSettings
            {
                LastAttempts =
                [
                    null!,
                    new() { ProfileId = Guid.Empty, At = now, Outcome = "Failed" },
                    new() { ProfileId = Guid.NewGuid(), At = now, Outcome = " " },
                    new() { ProfileId = Guid.NewGuid(), Outcome = "Failed" },
                    new() { ProfileId = id, At = now.AddMinutes(-5), Outcome = "Failed" },
                    new() { ProfileId = id, At = now, Outcome = "Connected" }
                ]
            };
            settings.Normalize();
            Check(settings.LastAttempts is [{ Outcome: "Connected" } kept] && kept.ProfileId == id,
                $"normalising keeps one valid entry per connection, the newest ({settings.LastAttempts?.Count} kept)");
            var empty = new AppSettings { LastAttempts = [] };
            empty.Normalize();
            Check(empty.LastAttempts is null, "no entries are written as no field");

            // Recording puts the newest first and keeps at most MaxConnectionDates.
            var full = new AppSettings
            {
                LastAttempts = Enumerable.Range(0, AppSettings.MaxConnectionDates)
                    .Select(index => new ConnectionAttempt { ProfileId = Guid.NewGuid(), At = now.AddMinutes(-index - 1), Outcome = "Connected" })
                    .ToList()
            };
            var oldest = full.LastAttempts[^1].ProfileId;
            full.RecordAttempt(id, now, "Cancelled", null);
            Check(full.LastAttempts.Count == AppSettings.MaxConnectionDates && full.LastAttempts[0] is { Outcome: "Cancelled" } &&
                  full.LastAttempts.All(attempt => attempt.ProfileId != oldest),
                "recording keeps the newest first and drops the oldest at the limit");

            // A member this version doesn't know (from a newer version) is reported, and the rest is read.
            File.WriteAllText(path, $$"""{"LastAttempts":[{"ProfileId":"{{id}}","At":"2026-12-18T10:00:00+11:00","Outcome":"Connected","Detail":"x"}]}""");
            var newer = new AppSettingsStore(path);
            var loaded = newer.Load();
            Check((newer.UnrecognisedField ?? "").StartsWith("$.LastAttempts[0]", StringComparison.Ordinal) && loaded.LastAttempts is [{ Outcome: "Connected" }],
                $"a newer entry is reported for the newer copy and read (field {newer.UnrecognisedField})");

            // Values this version doesn't know, and a time the user's calendar can't show.
            Check(LastAttemptConverter.Describe(new() { ProfileId = id, At = now, Outcome = "Paused" }).StartsWith("Ended · ", StringComparison.Ordinal) &&
                  LastAttemptConverter.Describe(new() { ProfileId = id, At = now, Outcome = "Failed", Failure = "999" }).StartsWith("Couldn't connect · ", StringComparison.Ordinal) &&
                  LastAttemptConverter.Describe(new() { ProfileId = id, At = now, Outcome = "Failed", Failure = "Bogus" }).StartsWith("Couldn't connect · ", StringComparison.Ordinal),
                "an unknown outcome reads Ended and an unknown failure Couldn't connect");
            var culture = CultureInfo.CurrentCulture;
            try
            {
                // Um Al-Qura covers 1900 to 2077 only.
                CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
                var far = LastAttemptConverter.Describe(new() { ProfileId = id, At = new DateTimeOffset(2200, 1, 1, 0, 0, 0, TimeSpan.Zero), Outcome = "Connected" });
                Check(far == "Connected", $"a time the calendar can't show leaves the outcome ({far})");
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string When(ConnectionAttempt attempt) => attempt.At.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    private static ConnectionAttempt? Saved(string settingsPath, ConnectionProfile profile) =>
        new AppSettingsStore(settingsPath).Load().LastAttempts?.SingleOrDefault(attempt => attempt.ProfileId == profile.Id);

    private static WorkspaceTab Open(MainWindow owner, ConnectionProfile profile)
    {
        typeof(MainWindow).GetMethod("OpenTab", NonPublicInstance, [typeof(ConnectionProfile)])!.Invoke(owner, [profile]);
        Idle(owner);
        return owner.Tabs.Single(tab => tab.Identity.ProfileId == profile.Id);
    }

    private static void CloseAll(MainWindow owner)
    {
        var close = typeof(MainWindow).GetMethod("CloseTab", NonPublicInstance)!;
        foreach (var tab in owner.Tabs.ToList()) close.Invoke(owner, [tab, false]);
        Idle(owner);
    }

    private static void Apply(MainWindow owner, WorkspaceTab tab, RdpSessionState state, long sequence,
        RdpEndReason reason = RdpEndReason.None, RdpFailureCategory? failure = null)
    {
        typeof(MainWindow).GetMethod("ApplySnapshot", NonPublicInstance)!.Invoke(owner,
        [
            tab, new RdpSessionSnapshot(sequence, state, reason, $"Synthetic {state}", null, tab.Identity,
                failure is { } category ? new RdpFailureInfo(category, 516) : null)
        ]);
        Idle(owner);
    }

    private static ListBoxItem Row(ListBox list, ConnectionProfile profile)
    {
        list.ScrollIntoView(profile);
        Idle(list);
        return list.ItemContainerGenerator.ContainerFromItem(profile) as ListBoxItem
            ?? throw new InvalidOperationException($"{profile.Name} has no row.");
    }

    /// <summary>The row's "Last attempt" tooltip line, without its label: empty when nothing is known.</summary>
    private static string RowText(ListBox list, ConnectionProfile profile)
    {
        var row = Row(list, profile);
        var presenter = Descendants(row).OfType<ContentPresenter>().First();
        var grid = (Grid)(presenter.ContentTemplate.FindName("RowGrid", presenter) ?? presenter.ContentTemplate.FindName("HomeRowGrid", presenter));
        return grid.Tag as string ?? "";
    }

    private static TextBlock TipLine(ListBox list, ConnectionProfile profile)
    {
        var presenter = Descendants(Row(list, profile)).OfType<ContentPresenter>().First();
        return (TextBlock)(presenter.ContentTemplate.FindName("TipLastAttempt", presenter) ?? presenter.ContentTemplate.FindName("HomeTipLastAttempt", presenter));
    }

    /// <summary>The tooltip's Last attempt line as shown: the row's tooltip opened as WPF opens it, around its content.</summary>
    private static string ShownTipLine(ListBox list, ConnectionProfile profile)
    {
        var presenter = Descendants(Row(list, profile)).OfType<ContentPresenter>().First();
        var grid = (Grid)(presenter.ContentTemplate.FindName("RowGrid", presenter) ?? presenter.ContentTemplate.FindName("HomeRowGrid", presenter));
        var tip = new ToolTip { Content = grid.ToolTip, PlacementTarget = grid, Placement = PlacementMode.Bottom };
        try
        {
            tip.IsOpen = true;
            Idle(list);
            var line = TipLine(list, profile);
            return line.Visibility == Visibility.Visible ? string.Concat(line.Inlines.OfType<Run>().Select(run => run.Text)) : "";
        }
        finally
        {
            tip.IsOpen = false;
            tip.Content = null;
            Idle(list);
        }
    }

    private static string ItemStatus(ListBox list, ConnectionProfile profile) => AutomationProperties.GetItemStatus(Row(list, profile));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
