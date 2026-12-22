using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;

/// <summary>
/// S22 (A18): the workspace check. Synthetic profiles, views and dates in temporary folders only; every host is
/// fictional and no computer is contacted.
/// </summary>
internal static class WorkspaceCheckChecks
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    public static void RunAll(Action<string, Action> run)
    {
        run("S22 findings: duplicates, invalid names and groups, unused tags, empty groups, views matching nothing (in their list) and connections last connected over 180 days ago are each reported once, and undated connections are counted, not flagged",
            Findings);
        run("S22 privacy: no computer name, address or username appears in any finding, fix, summary or Narrator name",
            Privacy);
        run("S22 review plan: removals default to Keep and tidy-ups to Fix, each row offers its fix or Keep, and the chosen fixes alone make the plan",
            PlanChoices);
        run("S22 apply: reviewing writes nothing, Apply saves a recovery point first and keeps 1.5.3's members, restore undoes it, and a stale check is refused",
            ApplyAndRecover);
        run("S22 performance: 5,000 profiles and 300 saved views are checked and reviewed in under 1 s",
            FiveThousandProfiles);
        run("S22 cancellation and no network: a cancelled check stops before reading anything, and the check's code calls no networking API",
            CancellationAndNoNetwork);
        run("S22 network isolation: the workspace scan and review emit zero managed network events",
            WorkspaceCheckNetworkIsolation);
        run("S22 views: every distinct unused tag and empty group of a saved view is reported, and its findings share one removal",
            ViewFindingsShareRemoval);
        run("S22 180 days: every connection is judged from its latest recorded date, undated ones only once dates have been kept for 180 days, and unknown dates are counted honestly",
            InventoryWideStaleness);
        run("S22 connection dates: every connection's date is kept in settings, which keep 1.5.3's shape until the first connection and load as recognised",
            ConnectionDatesInSettings);
        run("S22 privacy: names, views, tags and groups that contain a computer name, address or username are hidden in every finding, fix, summary and Narrator name",
            PrivacyWithIdentifiersInNames);
        run("S22 cancellation mid-scan: cancelling after the profiles or the saved views are partly read stops the check before it finishes",
            CancellationDuringScan);
        run("S22 privacy: an identifier joined to other letters or digits (Backupjdoe01) is still hidden in every finding, fix, summary and Narrator name",
            EmbeddedIdentifiers);
        run("S22 dates: when old connection dates are dropped at the limit, the start of complete history moves past them, so a dropped date is unknown, never stale",
            EvictedConnectionDates);
        run("S22 retained history: an evicted connection remains unknown until 180 days of complete history and the review explains that period",
            RetainedHistoryWording);
        run("S22 boundary: a connection last connected exactly 180 days ago is flagged and described as 180 or more days ago",
            ExactBoundaryWording);
    }

    private sealed record Data(ConnectionProfile[] Profiles, SavedView[] Views, Guid[] Favourites, RecentConnection[] Recents)
    {
        public WorkspaceCheckInput Input => new(Profiles, Views, Favourites, Recents, Now);
    }

    private static Data Fixture()
    {
        // Computer names differ from the display names, so the names are shown; PrivacyWithIdentifiersInNames covers overlap.
        var alpha = Profile("Synthetic alpha", "pc-alpha.example.invalid", "Prod/Web", "alpha.user");
        alpha.Tags = ["web"];
        var twin = Profile("Synthetic twin", "PC-Alpha.Example.Invalid", "Prod/Web", "ALPHA.USER");
        var sameName = Profile(" synthetic ALPHA ", "pc-other.example.invalid", " Prod / Db ", "other.user");
        var stale = Profile("Synthetic stale", "pc-stale.example.invalid", "Ops", "");
        var fresh = Profile("Synthetic fresh", "pc-fresh.example.invalid", "Ops", "");
        SavedView[] views =
        [
            new(Guid.NewGuid(), "Old tag view", "tag:retired", ConnectionListMode.All),
            new(Guid.NewGuid(), "Gone group", "group:Legacy", ConnectionListMode.All),
            new(Guid.NewGuid(), "Odd port", "port:3390", ConnectionListMode.All),
            new(Guid.NewGuid(), "Prod web", "group:Prod tag:web", ConnectionListMode.All),
            new(Guid.NewGuid(), "Favourite ops", "group:Ops", ConnectionListMode.Favorites),
            new(Guid.NewGuid(), "Recent alpha", "\"Synthetic alpha\"", ConnectionListMode.Recent)
        ];
        return new([alpha, twin, sameName, stale, fresh], views, [fresh.Id],
        [
            new() { ProfileId = fresh.Id, LastConnected = Now.AddDays(-10) },
            new() { ProfileId = stale.Id, LastConnected = Now.AddDays(-200) }
        ]);
    }

    private static void Findings()
    {
        var data = Fixture();
        var (alpha, twin, sameName, stale) = (data.Profiles[0], data.Profiles[1], data.Profiles[2], data.Profiles[3]);
        var result = WorkspaceCheck.Run(data.Input);
        var findings = result.Findings;
        Check(findings.Select(finding => finding.Kind).SequenceEqual(
            [
                WorkspaceFindingKind.Duplicate, WorkspaceFindingKind.InvalidValue, WorkspaceFindingKind.InvalidValue,
                WorkspaceFindingKind.UnusedTag, WorkspaceFindingKind.EmptyGroup, WorkspaceFindingKind.ViewMatchesNothing,
                WorkspaceFindingKind.ViewMatchesNothing, WorkspaceFindingKind.NotConnectedRecently
            ]), $"each finding is reported once, in order: {string.Join(", ", findings.Select(finding => finding.Kind))}");

        var duplicate = findings[0];
        Check(duplicate.ProfileId == twin.Id && duplicate.RemovesProfile && !duplicate.FixByDefault &&
              duplicate.Detail.Contains("“Synthetic alpha”, which is kept", StringComparison.Ordinal),
            "the later connection with the same computer, port and username is the duplicate; the first is kept");
        Check(findings[1].ProfileId == sameName.Id && findings[1].NewName == "synthetic ALPHA (copy)" && findings[1].FixByDefault,
            "a name another connection uses is renamed as a copy");
        Check(findings[2].ProfileId == sameName.Id && findings[2].NewGroup == "Prod/Db" && findings[2].FixByDefault,
            "a group with spaces around “/” or at its ends is tidied");
        Check(findings[3] is { Item: "retired", ViewId: not null } && findings[4] is { Item: "Legacy", ViewId: not null },
            "a tag or group named by a view that no connection has or is in is reported once, for its view");
        Check(findings[5].Item == "Odd port" && findings[6].Item == "Recent alpha" &&
              findings[6].Detail.Contains("Recent", StringComparison.Ordinal),
            "a view is judged in its own list: “Recent alpha” matches nothing because alpha isn't recent; “Favourite ops” matches");
        Check(findings[7].ProfileId == stale.Id && !findings[7].FixByDefault &&
              findings[7].Detail.Contains("180 or more days ago", StringComparison.Ordinal) &&
              !findings[7].Detail.Contains("more than", StringComparison.Ordinal),
            "a connection last connected over 180 days ago is reported; one connected 10 days ago isn't");
        Check(findings.All(finding => finding.ProfileId != alpha.Id),
            "the first of a duplicate pair, and a connection with a unique name and tidy group, aren't flagged");
        Check(result.Summary.Contains("3 connections have no recorded connection date, so they weren't judged against 180 days", StringComparison.Ordinal) &&
              result.Summary.Contains("RDPlex records the date of every connection from the next one on", StringComparison.Ordinal) &&
              !result.Summary.Contains("hidden", StringComparison.Ordinal),
            "connections without a recorded date are counted in the summary, not flagged");

        var clean = WorkspaceCheck.Run(new([alpha], [], [], [new() { ProfileId = alpha.Id, LastConnected = Now }], Now));
        Check(clean.Findings.Count == 0 && clean.Summary == "No issues found.", "a tidy workspace reports no issues");
        var unreadable = WorkspaceCheck.Run(new([alpha], [], [], [], Now) { ViewsUnavailable = true });
        Check(unreadable.Summary.Contains("Saved views couldn't be read", StringComparison.Ordinal),
            "unreadable saved views are named in the summary instead of being reported as clean");
    }

    private static void Privacy()
    {
        var data = Fixture();
        var plan = ProfileChangePlan.WorkspaceFix(data.Profiles, WorkspaceCheck.Run(data.Input));
        var text = string.Join("\n", plan.Rows.SelectMany(row => new[] { row.Profile, row.Action, row.Reason, row.AccessibleName })
            .Concat(plan.Rows.SelectMany(row => row.Options.Select(option => option.Label))).Append(plan.Summary));
        foreach (var secret in new[] { "example.invalid", "pc-", "alpha.user", "other.user", "3389" })
            Check(!text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"no finding text contains {secret}");
    }

    private static void PlanChoices()
    {
        var data = Fixture();
        var plan = ProfileChangePlan.WorkspaceFix(data.Profiles, WorkspaceCheck.Run(data.Input));
        Check(plan.Kind == ProfileChangeKind.WorkspaceCheck && plan.HasChoices && plan.Rows.Count == 8 &&
              plan.Rows.All(row => row.Options.Count == 2 && row.Options[1].Label == "Keep as it is"),
            "each finding is one row offering its fix or Keep");
        Check(plan.Rows[0] is { Profile: "Duplicate: Synthetic twin", Action: "Keep", Choice: ImportChoice.Skip } &&
              plan.Rows[1] is { Action: "Rename", Choice: ImportChoice.Add } && plan.Rows[2].Action == "Tidy group" &&
              plan.Rows.Skip(3).All(row => row.Action == "Keep"),
            "removals start as Keep; tidy-ups start as their fix");
        Check(plan.CanApply && plan.ChangesProfiles && plan.RemovedIds.Count == 0 && plan.RemovedViewIds.Count == 0 &&
              plan.ChangedIds.SequenceEqual([data.Profiles[2].Id]) && plan.After[2].Name == "synthetic ALPHA (copy)" &&
              plan.After[2].Group == "Prod/Db" && plan.After[2].Host == data.Profiles[2].Host &&
              plan.Summary.StartsWith("2 of 8 fixes chosen · 1 duplicate, 2 invalid values", StringComparison.Ordinal),
            "the default plan renames and tidies one connection and changes nothing else");

        var chosen = plan.WithChoice(0, ImportChoice.Add).WithChoice(3, ImportChoice.Add).WithChoice(7, ImportChoice.Add)
            .WithChoice(1, ImportChoice.Skip).WithChoice(2, ImportChoice.Skip);
        Check(chosen.RemovedIds.ToHashSet().SetEquals([data.Profiles[1].Id, data.Profiles[3].Id]) && chosen.ChangedIds.Count == 0 &&
              chosen.RemovedViewIds.SequenceEqual([data.Views[0].Id]) && chosen.After.Count == 3 &&
              chosen.Rows[0].Action == "Remove" && chosen.Rows[3].Action == "Remove view" && chosen.Rows[1].Action == "Keep",
            "chosen fixes remove the duplicate, the stale connection and the view; kept rows change nothing");

        var viewsOnly = plan.WithChoice(1, ImportChoice.Skip).WithChoice(2, ImportChoice.Skip).WithChoice(5, ImportChoice.Add);
        Check(viewsOnly is { CanApply: true, ChangesProfiles: false } && viewsOnly.RemovedViewIds.SequenceEqual([data.Views[2].Id]),
            "a plan that only removes views doesn't write the connections file");
        var nothing = plan.WithChoice(1, ImportChoice.Skip).WithChoice(2, ImportChoice.Skip);
        Check(!nothing.CanApply, "keeping everything can't be applied");
        Fails<ArgumentException>(() => plan.WithChoice(0, ImportChoice.AddAsCopy));
        var empty = ProfileChangePlan.WorkspaceFix([data.Profiles[0]], WorkspaceCheck.Run(new([data.Profiles[0]], [], [], [], Now)));
        Check(!empty.CanApply && !empty.HasChoices && empty.Rows.Count == 0, "a check without findings has nothing to apply");
    }

    private static void ApplyAndRecover() => WithStore((store, directory) =>
    {
        var data = Fixture();
        store.Save(data.Profiles);
        var original = File.ReadAllBytes(store.FilePath);
        var loaded = store.Load();
        var plan = store.PreviewWorkspaceCheck(loaded, WorkspaceCheck.Run(data.Input with { Profiles = [.. loaded] }));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(original) && store.GetRecoveryPoints().Count == 0,
            "checking and reviewing write nothing");

        var chosen = plan.WithChoice(0, ImportChoice.Add).WithChoice(7, ImportChoice.Add);
        var point = store.Apply(chosen);
        var saved = store.Load();
        Check(saved.Select(profile => profile.Name).SequenceEqual(["Synthetic alpha", "synthetic ALPHA (copy)", "Synthetic fresh"]) &&
              saved[1].Group == "Prod/Db" && saved[1].Host == "pc-other.example.invalid" && saved[1].Username == "other.user",
            "Apply removes the chosen connections and renames and tidies the other, keeping its connection details");
        Check(store.ReadRecoveryPoint(point).Select(profile => profile.Id).SequenceEqual(data.Profiles.Select(profile => profile.Id)),
            "the recovery point holds the profiles before the fixes");
        Check(Members(File.ReadAllBytes(store.FilePath)).IsSubsetOf(Members(original)),
            "the saved file adds no member, so 1.5.3 reads it unchanged");

        store.Apply(store.PreviewRestore(store.Load(), point));
        Check(store.Load().Select(profile => profile.Name).SequenceEqual(data.Profiles.Select(profile => profile.Name)),
            "restoring the recovery point undoes the fixes");

        var stale = store.PreviewWorkspaceCheck(store.Load(), WorkspaceCheck.Run(data.Input));
        store.Save([.. store.Load(), Profile("Synthetic newer", "newer.example.invalid", "Ops", "")]);
        var before = File.ReadAllBytes(store.FilePath);
        Fails<ProfileSourceChangedException>(() => store.Apply(stale));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before), "a check made before another save is refused and writes nothing");
        _ = directory;
    });

    private static HashSet<string> Members(byte[] json)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
                foreach (var property in element.EnumerateObject())
                {
                    names.Add(property.Name);
                    Walk(property.Value);
                }
            else if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray()) Walk(item);
        }
        using var document = JsonDocument.Parse(json);
        Walk(document.RootElement);
        return names;
    }

    private static void FiveThousandProfiles()
    {
        var profiles = new ConnectionProfile[5000];
        for (var index = 0; index < profiles.Length; index++)
        {
            var name = index % 250 == 249 ? $"Synthetic {index - 1:D4}" : $"Synthetic {index:D4}";
            var group = index % 100 == 0 ? $"Region {index % 7} / Site" : $"Region {index % 7}/Site {index % 40}";
            profiles[index] = Profile(name, $"host-{index % 4950}.example.invalid", group, $"user{index % 3}");
            profiles[index].Tags = [$"t{index % 30}"];
        }
        var views = Enumerable.Range(0, 300).Select(index => new SavedView(Guid.NewGuid(), $"View {index:D3}", (index % 3) switch
        {
            0 => $"tag:t{index % 30}",
            1 => $"group:\"Region {index % 7}\" nomatch{index}",
            _ => $"tag:missing{index}"
        }, ConnectionListMode.All)).ToArray();
        var recents = Enumerable.Range(0, AppSettings.MaxRecentConnections)
            .Select(index => new RecentConnection { ProfileId = profiles[index].Id, LastConnected = Now.AddDays(-40 * index) }).ToArray();
        // Every other connection has a recorded date, so all 5,000 are judged against 180 days.
        var dates = Enumerable.Range(AppSettings.MaxRecentConnections, profiles.Length - AppSettings.MaxRecentConnections)
            .Select(index => new RecentConnection { ProfileId = profiles[index].Id, LastConnected = Now.AddDays(-(index % 360)) }).ToArray();
        var expectedStale = 5 + Enumerable.Range(AppSettings.MaxRecentConnections, profiles.Length - AppSettings.MaxRecentConnections)
            .Count(index => index % 360 >= WorkspaceCheck.StaleDays);
        var input = new WorkspaceCheckInput(profiles, views, [profiles[1].Id], recents, Now)
            { ConnectionDates = dates, ConnectionDatesSince = Now.AddDays(-400) };

        // Warm up once so the timing measures the check, not first-call compilation.
        _ = ProfileChangePlan.WorkspaceFix(profiles[..50], WorkspaceCheck.Run(input with { Profiles = profiles[..50] }));
        var timer = Stopwatch.StartNew();
        var result = WorkspaceCheck.Run(input);
        var plan = ProfileChangePlan.WorkspaceFix(profiles, result).WithChoice(0, ImportChoice.Add);
        timer.Stop();
        int Count(WorkspaceFindingKind kind) => result.Findings.Count(finding => finding.Kind == kind);
        Check(Count(WorkspaceFindingKind.Duplicate) == 50 && Count(WorkspaceFindingKind.InvalidValue) == 70 &&
              Count(WorkspaceFindingKind.UnusedTag) == 100 && Count(WorkspaceFindingKind.EmptyGroup) == 0 &&
              Count(WorkspaceFindingKind.ViewMatchesNothing) == 100 && Count(WorkspaceFindingKind.NotConnectedRecently) == expectedStale &&
              expectedStale > 2000 && plan.RemovedIds.Count == 1 && !result.Summary.Contains("no recorded connection date", StringComparison.Ordinal),
            $"the 5,000-profile check finds what the fixture holds: {string.Join(", ", result.Findings.GroupBy(finding => finding.Kind).Select(group => $"{group.Key} {group.Count()}"))}");
        Console.WriteLine($"S22 timing: 5,000 profiles, 300 saved views, scan and review {timer.Elapsed.TotalMilliseconds:F3} ms, limit 1,000 ms.");
        Check(timer.Elapsed < TimeSpan.FromSeconds(1),
            $"5,000 profiles are checked and reviewed in under 1 s (took {timer.Elapsed.TotalMilliseconds:F0} ms)");
    }

    private static void CancellationAndNoNetwork()
    {
        var data = Fixture();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Fails<OperationCanceledException>(() => WorkspaceCheck.Run(data.Input, cancelled.Token));

        // Follow every call the check makes into RDCM, and record any networking API it reaches. IPAddress is only
        // parsed (ProfileIdentity's IPv6 canonical form), which never contacts anything.
        var assembly = typeof(WorkspaceCheck).Assembly;
        var pending = new Queue<MethodBase>();
        var seen = new HashSet<MethodBase>();
        var network = new List<string>();
        void EnqueueType(Type type)
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(all)) pending.Enqueue(method);
            foreach (var constructor in type.GetConstructors(all)) pending.Enqueue(constructor);
            foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) EnqueueType(nested);
        }
        EnqueueType(typeof(WorkspaceCheck));
        foreach (var method in typeof(ProfileChangePlan).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
                     .Where(method => method.Name.Contains("WorkspaceFix", StringComparison.Ordinal)))
            pending.Enqueue(method);
        while (pending.TryDequeue(out var method) && seen.Count < 5000)
        {
            if (!seen.Add(method)) continue;
            byte[]? il;
            try { il = method.GetMethodBody()?.GetILAsByteArray(); }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException) { continue; }
            if (il is null) continue;
            for (var index = 0; index + 4 < il.Length; index++)
            {
                // call, callvirt, newobj, and ldftn/ldvirtftn (lambdas and local functions).
                var call = il[index] is 0x28 or 0x6F or 0x73 || index > 0 && il[index - 1] == 0xFE && il[index] is 0x06 or 0x07;
                if (!call) continue;
                var token = BitConverter.ToInt32(il, index + 1);
                if ((token >>> 24) is not (0x06 or 0x0A or 0x2B)) continue;
                MethodBase? callee;
                try
                {
                    callee = method.Module.ResolveMethod(token,
                        method.DeclaringType is { IsGenericType: true } owner ? owner.GetGenericArguments() : null,
                        method is MethodInfo { IsGenericMethod: true } ? method.GetGenericArguments() : null);
                }
                catch (Exception exception) when (exception is ArgumentException or BadImageFormatException) { continue; }
                if (callee?.DeclaringType is not { } type) continue;
                if ((type.Namespace ?? "").StartsWith("System.Net", StringComparison.Ordinal) && type != typeof(IPAddress))
                    network.Add($"{type.FullName}.{callee.Name}");
                if (type.Assembly == assembly && !typeof(Window).IsAssignableFrom(type)) pending.Enqueue(callee);
            }
        }
        Check(seen.Any(method => method.DeclaringType == typeof(ProfileIdentity)) &&
              seen.Any(method => method.DeclaringType == typeof(SearchQuery)), "the scan follows the check into the identity and search code");
        Check(pending.Count == 0, "the workspace check network inspection completed without reaching its traversal limit");
        Check(network.Count == 0, $"the workspace check calls no networking API: {string.Join(", ", network.Distinct())}");
    }

    private static void WorkspaceCheckNetworkIsolation()
    {
        var data = Fixture();
        using var network = new WorkspaceCheckNetworkEvents();
        var result = WorkspaceCheck.Run(data.Input);
        var plan = ProfileChangePlan.WorkspaceFix(data.Profiles, result).WithChoice(0, ImportChoice.Add);
        Check(plan.Rows.Count == 8 && plan.RemovedIds.SequenceEqual([data.Profiles[1].Id]),
            "the network check exercised the scan and a review choice");
        var events = network.Events;
        Console.WriteLine($"S22 workspace check network isolation: {events} managed System.Net events during scan and review.");
        Check(events == 0, "the workspace scan and review emitted managed network events");
    }

    private sealed class WorkspaceCheckNetworkEvents : EventListener
    {
        private int _events;
        public int Events => Volatile.Read(ref _events);

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name.StartsWith("System.Net.", StringComparison.Ordinal))
                EnableEvents(eventSource, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData) =>
            Interlocked.Increment(ref _events);
    }

    private static void ViewFindingsShareRemoval()
    {
        var alpha = Profile("Synthetic alpha", "pc-alpha.example.invalid", "Prod/Web", "alpha.user");
        alpha.Tags = ["web"];
        SavedView[] views =
        [
            new(Guid.NewGuid(), "Many", "tag:retired group:Legacy tag:gone tag:RETIRED group:legacy group:Old tag:web", ConnectionListMode.All),
            new(Guid.NewGuid(), "Also retired", "tag:retired", ConnectionListMode.All)
        ];
        var result = WorkspaceCheck.Run(new([alpha], views, [], [new() { ProfileId = alpha.Id, LastConnected = Now }], Now));
        var findings = result.Findings;
        Check(findings.Select(finding => (finding.Kind, finding.Item)).SequenceEqual(
            [
                (WorkspaceFindingKind.UnusedTag, "retired"), (WorkspaceFindingKind.UnusedTag, "gone"),
                (WorkspaceFindingKind.EmptyGroup, "Legacy"), (WorkspaceFindingKind.EmptyGroup, "Old"),
                (WorkspaceFindingKind.UnusedTag, "retired")
            ]), $"each distinct unused tag and empty group is reported once per view: {string.Join(", ", findings.Select(finding => finding.Item))}");
        Check(findings.Take(4).All(finding => finding.ViewId == views[0].Id &&
                  finding.Detail.Contains("Removing the view covers all 4 of its findings", StringComparison.Ordinal)) &&
              findings[4].ViewId == views[1].Id && !findings[4].Detail.Contains("covers all", StringComparison.Ordinal) &&
              result.Summary.StartsWith("0 duplicates, 0 invalid values, 3 unused tags, 2 empty groups, 0 views matching nothing", StringComparison.Ordinal),
            "a view's findings name the one removal they share; another view's same tag is its own finding");

        var plan = ProfileChangePlan.WorkspaceFix([alpha], result);
        Check(plan.Rows.Count == 5 && plan.Summary.StartsWith("0 of 2 fixes chosen", StringComparison.Ordinal) && !plan.CanApply,
            "the review counts one fix per view");
        var chosen = plan.WithChoice(2, ImportChoice.Add);
        Check(chosen.Rows.Take(4).All(row => row is { Action: "Remove view", Choice: ImportChoice.Add }) &&
              chosen.Rows[4] is { Action: "Keep", Choice: ImportChoice.Skip } &&
              chosen.RemovedViewIds.SequenceEqual([views[0].Id]) && chosen is { CanApply: true, ChangesProfiles: false } &&
              chosen.Summary.StartsWith("1 of 2 fixes chosen", StringComparison.Ordinal),
            "choosing the removal on any of a view's rows chooses it on all of them, once");
        var kept = chosen.WithChoice(0, ImportChoice.Skip);
        Check(kept.Rows.All(row => row.Choice == ImportChoice.Skip) && kept.RemovedViewIds.Count == 0 && !kept.CanApply,
            "keeping the view on one of its rows keeps it on all of them");
        var both = kept.WithChoice(4, ImportChoice.Add).WithChoice(3, ImportChoice.Add);
        Check(both.RemovedViewIds.ToHashSet().SetEquals([views[0].Id, views[1].Id]) && both.RemovedViewIds.Count == 2 &&
              both.Summary.StartsWith("2 of 2 fixes chosen", StringComparison.Ordinal), "each view is removed once");
    }

    private static void InventoryWideStaleness()
    {
        var profiles = Enumerable.Range(0, 15).Select(index => Profile($"Synthetic {index:D2}", $"pc-{index:D2}.example.invalid", "Ops", "")).ToArray();
        // The recent list keeps 10 connections; the connection dates cover the rest.
        var recents = profiles.Take(AppSettings.MaxRecentConnections)
            .Select(profile => new RecentConnection { ProfileId = profile.Id, LastConnected = Now.AddDays(-1) }).ToArray();
        RecentConnection[] dates =
        [
            new() { ProfileId = profiles[0].Id, LastConnected = Now.AddDays(-300) },
            new() { ProfileId = profiles[10].Id, LastConnected = Now.AddDays(-200) },
            new() { ProfileId = profiles[11].Id, LastConnected = Now.AddDays(-WorkspaceCheck.StaleDays) },
            new() { ProfileId = profiles[12].Id, LastConnected = Now.AddDays(-WorkspaceCheck.StaleDays + 1) }
        ];
        var input = new WorkspaceCheckInput(profiles, [], [], recents, Now) { ConnectionDates = dates };

        var longKept = WorkspaceCheck.Run(input with { ConnectionDatesSince = Now.AddDays(-400) });
        var stale = longKept.Findings.Where(finding => finding.Kind == WorkspaceFindingKind.NotConnectedRecently).ToArray();
        Check(stale.Select(finding => finding.ProfileId).SequenceEqual([profiles[10].Id, profiles[11].Id, profiles[13].Id, profiles[14].Id]),
            $"connections outside the recent list are judged: {string.Join(", ", stale.Select(finding => finding.Item))}");
        Check(stale[0].Detail.StartsWith("Last connected on", StringComparison.Ordinal) &&
              stale[2].Detail.StartsWith("It has no recorded use in the complete history retained since", StringComparison.Ordinal) &&
              stale.All(finding => !finding.FixByDefault) &&
              !longKept.Summary.Contains("no recorded connection date", StringComparison.Ordinal),
            "a dated connection gives its date, an undated one explains the period of complete retained history, and neither is removed by default");

        var recent = WorkspaceCheck.Run(input with { ConnectionDatesSince = Now.AddDays(-30) });
        Check(recent.Findings.Select(finding => finding.ProfileId).SequenceEqual([profiles[10].Id, profiles[11].Id]) &&
              recent.Summary.Contains("2 connections have no recorded connection date, so they weren't judged against 180 days", StringComparison.Ordinal) &&
              recent.Summary.Contains("RDPlex has recorded the date of every connection since", StringComparison.Ordinal),
            "while dates have been kept for under 180 days, undated connections are unknown, counted and not flagged");

        var none = WorkspaceCheck.Run(new(profiles, [], [], recents, Now));
        Check(none.Findings.Count == 0 &&
              none.Summary.Contains("5 connections have no recorded connection date", StringComparison.Ordinal) &&
              none.Summary.Contains("from the next one on", StringComparison.Ordinal),
            "without connection dates (a 1.5.3 settings file), only the recent list is judged and the rest are counted as unknown");
    }

    private static void ConnectionDatesInSettings() => WithStore((_, directory) =>
    {
        var path = Path.Combine(directory, "settings.json");
        var store = new AppSettingsStore(path);
        store.Load();
        var settings = new AppSettings();
        store.Save(settings);
        var fresh = File.ReadAllText(path);
        Check(!fresh.Contains("ConnectionDates", StringComparison.Ordinal),
            "settings without a recorded connection keep the 1.5.3 shape");

        var ids = Enumerable.Range(0, AppSettings.MaxRecentConnections + 5).Select(_ => Guid.NewGuid()).ToArray();
        var start = Now.AddDays(-250);
        for (var index = 0; index < ids.Length; index++) settings.RecordConnection(ids[index], start.AddDays(index));
        settings.RecordConnection(ids[0], Now);
        Check(settings.RecentConnections.Count == AppSettings.MaxRecentConnections && settings.ConnectionDates!.Count == ids.Length &&
              settings.ConnectionDates![0].ProfileId == ids[0] && settings.ConnectionDates[0].LastConnected == Now &&
              settings.ConnectionDatesSince == start,
            "every connection's latest date is kept, beyond the recent list, with when recording began");
        store.Save(settings);
        var json = File.ReadAllText(path);
        Check(json.Contains("\"ConnectionDates\"", StringComparison.Ordinal) && json.Contains("\"ConnectionDatesSince\"", StringComparison.Ordinal) &&
              !json.Contains("example.invalid", StringComparison.Ordinal) && !json.Contains("Synthetic", StringComparison.Ordinal),
            "the dates hold ids and timestamps only");
        var reloadedStore = new AppSettingsStore(path);
        var reloaded = reloadedStore.Load();
        Check(reloadedStore.UnrecognisedField is null && reloaded.ConnectionDates!.Count == ids.Length && reloaded.ConnectionDatesSince == start,
            "the dates load as recognised");

        var broken = new AppSettings { ConnectionDatesSince = Now, ConnectionDates = [new() { ProfileId = ids[1], LastConnected = start }] };
        broken.Normalize();
        var orphan = new AppSettings { ConnectionDatesSince = start, ConnectionDates = [] };
        orphan.Normalize();
        Check(broken.ConnectionDatesSince == start && orphan is { ConnectionDates: null, ConnectionDatesSince: null },
            "a start later than a recorded date moves back to it, and a start without dates is dropped");
    });

    private static void PrivacyWithIdentifiersInNames()
    {
        // Every displayed value below contains a computer name, address or username of a saved connection.
        var secret = Profile("pc-secret01.corp.example.invalid", "pc-secret01.corp.example.invalid", "Prod", "CORP\\jdoe");
        var twin = Profile("jdoe on pc-secret01", "PC-SECRET01.corp.example.invalid", "Prod", "corp\\JDOE");
        var sameName = Profile("PC-SECRET01.corp.example.invalid", "pc-other2.example.invalid", " jdoe / Web ", "");
        var byAddress = Profile("Synthetic plain", "10.20.30.40", "Ops", "admin@corp.example.invalid");
        SavedView[] views =
        [
            new(Guid.NewGuid(), "jdoe's view", "tag:pc-secret01-old", ConnectionListMode.All),
            new(Guid.NewGuid(), "Plain view", "group:10.20.30.40", ConnectionListMode.All),
            new(Guid.NewGuid(), "admin@corp.example.invalid list", "port:3390", ConnectionListMode.All)
        ];
        var result = WorkspaceCheck.Run(new([secret, twin, sameName, byAddress], views, [], [], Now)
            { ConnectionDates = [new() { ProfileId = secret.Id, LastConnected = Now.AddDays(-300) }], ConnectionDatesSince = Now.AddDays(-30) });
        Check(Enum.GetValues<WorkspaceFindingKind>().All(kind => result.Findings.Any(finding => finding.Kind == kind)),
            $"the fixture produces every kind of finding: {string.Join(", ", result.Findings.Select(finding => finding.Kind))}");
        Check(result.Findings[0].Item == "Connection 2 (name hidden)" && result.Findings[0].Detail.Contains("connection 1 (name hidden)", StringComparison.Ordinal) &&
              result.Findings.Any(finding => finding.FixLabel == "Rename as a copy (name hidden)") &&
              result.Findings.Any(finding => finding.FixLabel == "Tidy the group (name hidden)") &&
              result.Findings.Any(finding => finding.Item == "Tag (name hidden)" && finding.FixLabel == "Remove the view number 1 (name hidden)") &&
              result.Findings.Any(finding => finding.Item == "Group (name hidden)" && finding.FixLabel == "Remove the view “Plain view”") &&
              result.Findings.Any(finding => finding.Item == "Saved view 3 (name hidden)") &&
              result.Summary.Contains("are hidden; connections and views are numbered in their saved order", StringComparison.Ordinal),
            "hidden values are replaced by numbered, neutral labels, and the summary says why");

        var plan = ProfileChangePlan.WorkspaceFix([secret, twin, sameName, byAddress], result);
        var chosen = Enumerable.Range(0, plan.Rows.Count).Aggregate(plan, (current, row) => current.WithChoice(row, ImportChoice.Add));
        var text = string.Join("\n", new[] { plan, chosen }.SelectMany(review => review.Rows
                .SelectMany(row => new[] { row.Profile, row.Action, row.Reason, row.AccessibleName, $"Fix for {row.Profile}" })
                .Concat(review.Rows.SelectMany(row => row.Options.Select(option => option.Label))).Append(review.Summary)));
        foreach (var identifier in new[] { "secret01", "jdoe", "corp", "10.20.30.40", "admin", "example.invalid", "other2" })
            Check(!text.Contains(identifier, StringComparison.OrdinalIgnoreCase), $"no review text or Narrator name contains {identifier}");
        Check(chosen.After.Single(profile => profile.Id == sameName.Id) is { Name: "PC-SECRET01.corp.example.invalid (copy)", Group: "jdoe/Web" },
            "hiding a name in the review doesn't change the fix it applies");
    }

    private static void CancellationDuringScan()
    {
        var profiles = Enumerable.Range(0, 2000).Select(index => Profile($"Synthetic {index:D4}", $"pc-{index}.example.invalid", "Ops", "")).ToArray();
        using (var cancellation = new CancellationTokenSource())
        {
            var gate = new Tripwire<ConnectionProfile>(profiles, 300, cancellation.Cancel);
            Fails<OperationCanceledException>(() => WorkspaceCheck.Run(new(gate, [], [], [], Now), cancellation.Token));
            Check(gate.Tripped && gate.Highest < profiles.Length / 2,
                $"cancelling while profiles are read stops the scan part-way (read up to {gate.Highest} of {profiles.Length})");
            Console.WriteLine($"S22 mid-scan profile cancellation passed. Highest index read {gate.Highest} of {profiles.Length} profiles.");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            var views = Enumerable.Range(0, 50).Select(index => new SavedView(Guid.NewGuid(), $"View {index:D2}", $"port:{4000 + index}", ConnectionListMode.All)).ToArray();
            var gate = new Tripwire<SavedView>(views, 10, cancellation.Cancel);
            Fails<OperationCanceledException>(() => WorkspaceCheck.Run(new(profiles, gate, [], [], Now), cancellation.Token));
            Check(gate.Tripped && gate.Highest <= 11, $"cancelling while saved views are checked stops at the next view (read up to {gate.Highest} of 50)");
            Console.WriteLine($"S22 mid-scan saved-view cancellation passed. Highest index read {gate.Highest} of {views.Length} views.");
        }
    }

    private static void EmbeddedIdentifiers()
    {
        // Each displayed value joins a saved computer name, address or username to other letters or digits.
        var secret = Profile("Backupjdoe01", "srv42.corp.example.invalid", "Prod", "CORP\\jdoe");
        var twin = Profile("xsrv42y", "SRV42.corp.example.invalid", "Prod", "corp\\JDOE");
        var sameName = Profile("BACKUPJDOE01", "pc-other3.example.invalid", " Teamjdoe / Web ", "");
        var byAddress = Profile("Plain", "10.20.30.40", "Ops", "");
        SavedView[] views =
        [
            new(Guid.NewGuid(), "Viewsrv42", "tag:oldsrv42tag", ConnectionListMode.All),
            new(Guid.NewGuid(), "Plain view", "group:Site10.20.30.40x", ConnectionListMode.All),
            new(Guid.NewGuid(), "Listjdoe", "port:3390", ConnectionListMode.All)
        ];
        ConnectionProfile[] all = [secret, twin, sameName, byAddress];
        var result = WorkspaceCheck.Run(new(all, views, [], [], Now)
            { ConnectionDates = [new() { ProfileId = secret.Id, LastConnected = Now.AddDays(-300) }], ConnectionDatesSince = Now.AddDays(-30) });
        Check(Enum.GetValues<WorkspaceFindingKind>().All(kind => result.Findings.Any(finding => finding.Kind == kind)),
            $"the fixture produces every kind of finding: {string.Join(", ", result.Findings.Select(finding => finding.Kind))}");
        var plan = ProfileChangePlan.WorkspaceFix(all, result);
        var chosen = Enumerable.Range(0, plan.Rows.Count).Aggregate(plan, (current, row) => current.WithChoice(row, ImportChoice.Add));
        var text = string.Join("\n", new[] { plan, chosen }.SelectMany(review => review.Rows
                .SelectMany(row => new[] { row.Profile, row.Action, row.Reason, row.AccessibleName, $"Fix for {row.Profile}" })
                .Concat(review.Rows.SelectMany(row => row.Options.Select(option => option.Label))).Append(review.Summary)));
        foreach (var identifier in new[] { "jdoe", "srv42", "10.20.30.40", "corp", "example.invalid", "other3" })
            Check(!text.Contains(identifier, StringComparison.OrdinalIgnoreCase), $"no review text or Narrator name contains {identifier}");
        Check(result.Findings.Any(finding => finding.Item == "Connection 2 (name hidden)" && finding.Kind == WorkspaceFindingKind.Duplicate) &&
              result.Findings.Any(finding => finding.Item == "Saved view 3 (name hidden)"),
            "embedded identifiers are replaced by the numbered labels");
    }

    private static void EvictedConnectionDates()
    {
        // One connection made 10 days ago is dropped when the newest MaxConnectionDates dates are kept.
        var target = Guid.NewGuid();
        var dates = Enumerable.Range(0, AppSettings.MaxConnectionDates)
            .Select(index => new RecentConnection { ProfileId = Guid.NewGuid(), LastConnected = Now.AddDays(-5).AddSeconds(index) })
            .Append(new RecentConnection { ProfileId = target, LastConnected = Now.AddDays(-10) }).ToList();
        var settings = new AppSettings { ConnectionDates = dates, ConnectionDatesSince = Now.AddDays(-400) };
        settings.Normalize();
        Check(settings.ConnectionDates!.Count == AppSettings.MaxConnectionDates && settings.ConnectionDates.All(date => date.ProfileId != target) &&
              settings.ConnectionDatesSince == Now.AddDays(-10),
            $"dropping dates moves the start of complete history to the newest dropped date ({settings.ConnectionDatesSince:O})");

        var profile = Profile("Synthetic evicted", "pc-evicted.example.invalid", "Ops", "");
        profile.Id = target;
        var check = WorkspaceCheck.Run(new([profile], [], [], [], Now)
            { ConnectionDates = settings.ConnectionDates, ConnectionDatesSince = settings.ConnectionDatesSince });
        Check(check.Findings.Count == 0 && check.Summary.Contains("1 connection has no recorded connection date", StringComparison.Ordinal),
            "a connection whose date was dropped is unknown, not stale");

        // Recording one more connection on a full list drops the oldest and moves the start the same way.
        var full = new AppSettings
        {
            ConnectionDates = Enumerable.Range(0, AppSettings.MaxConnectionDates)
                .Select(index => new RecentConnection { ProfileId = Guid.NewGuid(), LastConnected = Now.AddDays(-20).AddSeconds(index) })
                .Reverse().ToList(),
            ConnectionDatesSince = Now.AddDays(-400)
        };
        var oldest = full.ConnectionDates![^1];
        full.RecordConnection(Guid.NewGuid(), Now);
        Check(full.ConnectionDates!.Count == AppSettings.MaxConnectionDates && full.ConnectionDates.All(date => date.ProfileId != oldest.ProfileId) &&
              full.ConnectionDatesSince == oldest.LastConnected,
            "recording past the limit drops the oldest date and starts complete history there");
    }

    private static void RetainedHistoryWording()
    {
        var profile = Profile("Synthetic retained history", "retained.example.invalid", "Ops", "");
        var dropped = Now.AddDays(-10);
        var settings = new AppSettings
        {
            ConnectionDatesSince = Now.AddDays(-400),
            ConnectionDates = Enumerable.Range(0, AppSettings.MaxConnectionDates)
                .Select(index => new RecentConnection { ProfileId = Guid.NewGuid(), LastConnected = dropped.AddSeconds(index + 1) })
                .Append(new RecentConnection { ProfileId = profile.Id, LastConnected = dropped }).ToList()
        };
        settings.Normalize();
        Check(settings.ConnectionDatesSince == dropped && settings.ConnectionDates!.All(date => date.ProfileId != profile.Id),
            "eviction advances complete history to the dropped date");

        WorkspaceCheckInput At(DateTimeOffset time) => new([profile], [], [], [], time)
            { ConnectionDates = settings.ConnectionDates, ConnectionDatesSince = settings.ConnectionDatesSince };
        var boundary = dropped.AddDays(180);
        Check(WorkspaceCheck.Run(At(boundary.AddMinutes(-1))).Findings.Count == 0,
            "an evicted connection remains unknown a minute before 180 days of complete history");
        var result = WorkspaceCheck.Run(At(boundary));
        var finding = result.Findings.Single();
        Check(finding.Kind == WorkspaceFindingKind.NotConnectedRecently && finding.ProfileId == profile.Id && !finding.FixByDefault &&
              finding.Detail.StartsWith("It has no recorded use in the complete history retained since ", StringComparison.Ordinal) &&
              finding.Detail.Contains("180 or more days ago", StringComparison.Ordinal) &&
              !finding.Detail.Contains("began recording", StringComparison.OrdinalIgnoreCase),
            "at exactly 180 days after eviction the finding describes complete retained history without claiming recording began then");
        var row = ProfileChangePlan.WorkspaceFix([profile], result).Rows.Single();
        Check(row.Reason.Contains(finding.Detail, StringComparison.Ordinal) && row.Choice == ImportChoice.Skip,
            "the existing review explains the retained history and defaults to Keep");
    }

    private static void ExactBoundaryWording()
    {
        var profile = Profile("Synthetic boundary", "pc-boundary.example.invalid", "Ops", "");
        var exact = WorkspaceCheck.Run(new([profile], [], [], [new() { ProfileId = profile.Id, LastConnected = Now.AddDays(-WorkspaceCheck.StaleDays) }], Now));
        var undated = WorkspaceCheck.Run(new([profile], [], [], [], Now) { ConnectionDatesSince = Now.AddDays(-WorkspaceCheck.StaleDays) });
        Check(exact.Findings.Single().Detail.Contains("180 or more days ago", StringComparison.Ordinal) &&
              undated.Findings.Single().Detail.Contains("180 or more days ago", StringComparison.Ordinal) &&
              !exact.Findings[0].Detail.Contains("more than", StringComparison.Ordinal) &&
              !undated.Findings[0].Detail.Contains("more than", StringComparison.Ordinal),
            "the inclusive 180-day boundary is described as 180 or more days ago");
        var inside = WorkspaceCheck.Run(new([profile], [], [], [new() { ProfileId = profile.Id, LastConnected = Now.AddDays(-WorkspaceCheck.StaleDays).AddMinutes(1) }], Now));
        Check(inside.Findings.Count == 0, "a minute inside 180 days isn't flagged");
    }

    /// <summary>A list that runs an action the first time one index is read, and records the highest index read.</summary>
    private sealed class Tripwire<T>(IReadOnlyList<T> items, int at, Action trip) : IReadOnlyList<T>
    {
        public int Highest { get; private set; } = -1;
        public int Reads { get; private set; }
        public bool Tripped { get; private set; }

        public T this[int index]
        {
            get
            {
                Reads++;
                Highest = Math.Max(Highest, index);
                if (index == at && !Tripped)
                {
                    Tripped = true;
                    trip();
                }
                return items[index];
            }
        }

        public int Count => items.Count;

        public IEnumerator<T> GetEnumerator()
        {
            for (var index = 0; index < items.Count; index++) yield return this[index];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Desktop check: Check workspace… opens the review; Cancel writes nothing; chosen fixes apply with a recovery point.</summary>
    public static void Desktop() => WithStore((store, directory) =>
    {
        var alpha = Profile("Synthetic alpha", "pc-alpha.example.invalid", "Prod", "alpha.user");
        var twin = Profile("Synthetic twin", "pc-alpha.example.invalid", "Prod", "alpha.user");
        var other = Profile("Synthetic other", "pc-other.example.invalid", "Ops", "");
        store.Save([alpha, twin, other]);
        var views = new SavedViewStore(Path.Combine(directory, "savedviews.json"));
        views.Load();
        views.Save([new SavedView(Guid.NewGuid(), "Old tag view", "tag:retired", ConnectionListMode.All)]);
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new AppSettings
        {
            RecentConnections = [new RecentConnection { ProfileId = other.Id, LastConnected = DateTimeOffset.Now.AddDays(-1) }]
        });
        var owner = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            owner.Show();
            Idle(owner);
            var command = Registry(owner).Get("view.workspaceCheck");
            Check(command.Title == "Check workspace…", "Check workspace… is a named command");
            var profiles = File.ReadAllBytes(store.FilePath);
            var savedViews = File.ReadAllBytes(views.WorkspaceFilePath);
            var settingsFile = File.ReadAllBytes(settings.FilePath);
            // The scan runs off the UI thread; the review opens when it ends.
            void Open()
            {
                owner.Dispatcher.Invoke(command.Execute);
                Until(owner, () => !owner.IsCheckingWorkspace);
            }

            // Cancel during the scan: it is paused after it has begun reading profiles, then Esc is pressed.
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                Exception? outcome = null;
                var reads = 0;
                owner.WorkspaceCheckRunner = (input, token) =>
                {
                    var gate = new Tripwire<ConnectionProfile>(input.Profiles, 1, () =>
                    {
                        started.Set();
                        release.Wait(TimeSpan.FromSeconds(10));
                    });
                    try { return WorkspaceCheck.Run(input with { Profiles = gate }, token); }
                    catch (Exception exception)
                    {
                        outcome = exception;
                        throw;
                    }
                    finally { reads = gate.Reads; }
                };
                try
                {
                    owner.Dispatcher.Invoke(command.Execute);
                    Check(started.Wait(TimeSpan.FromSeconds(10)) && owner.IsCheckingWorkspace &&
                          owner.StatusText.Text == "Checking the workspace… Press Esc to cancel.",
                        "the scan runs in the background and says how to cancel");
                    var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(owner)!, 0, System.Windows.Input.Key.Escape)
                        { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
                    owner.RaiseEvent(escape);
                    Check(escape.Handled, "Esc is taken by the running check");
                }
                finally { release.Set(); }
                Until(owner, () => !owner.IsCheckingWorkspace);
                var full = new Tripwire<ConnectionProfile>(owner.Profiles.ToArray(), -1, () => { });
                WorkspaceCheck.Run(new(full, [], [], [], DateTimeOffset.Now));
                Check(outcome is OperationCanceledException && reads >= 2 && reads < full.Reads,
                    $"the scan had begun and stopped part-way ({reads} of at least {full.Reads} profile reads): {outcome?.GetType().Name ?? "completed"}");
                Check(owner.StatusText.Text == "Workspace check cancelled. Nothing was changed." &&
                      !Application.Current.Windows.OfType<Window>().Any(window => window.Owner == owner && window.IsVisible),
                    "a cancelled check opens no review and says nothing changed");
                Check(File.ReadAllBytes(store.FilePath).SequenceEqual(profiles) && File.ReadAllBytes(views.WorkspaceFilePath).SequenceEqual(savedViews) &&
                      File.ReadAllBytes(settings.FilePath).SequenceEqual(settingsFile) && store.GetRecoveryPoints().Count == 0 &&
                      owner.Profiles.Count == 3, "cancelling during the scan writes nothing");
                Console.WriteLine($"S22 desktop Esc cancellation passed after {reads} profile reads. Profiles, views and settings unchanged, no recovery point or review.");
                owner.WorkspaceCheckRunner = WorkspaceCheck.Run;
            }

            // A connection succeeds while the scan is paused part-way: the result is stale, so no review opens.
            using (var started = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                owner.WorkspaceCheckRunner = (input, token) => WorkspaceCheck.Run(input with
                {
                    Profiles = new Tripwire<ConnectionProfile>(input.Profiles, 1, () =>
                    {
                        started.Set();
                        release.Wait(TimeSpan.FromSeconds(10));
                    })
                }, token);
                Drive(owner, () =>
                {
                    try
                    {
                        owner.Dispatcher.Invoke(command.Execute);
                        Check(started.Wait(TimeSpan.FromSeconds(10)), "the scan is paused part-way");
                        typeof(MainWindow).GetMethod("RecordRecentConnection", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(owner, [other.Id]);
                    }
                    finally { release.Set(); }
                    Until(owner, () => !owner.IsCheckingWorkspace);
                }, window =>
                {
                    var message = Expect<ChoiceDialog>(window);
                    Check(message.Title == "Workspace changed", $"a connection during the scan refuses the stale result, not '{message.Title}'");
                    message.Close();
                });
                Check(File.ReadAllBytes(store.FilePath).SequenceEqual(profiles) && File.ReadAllBytes(views.WorkspaceFilePath).SequenceEqual(savedViews) &&
                      store.GetRecoveryPoints().Count == 0 && owner.Profiles.Count == 3 &&
                      !Application.Current.Windows.OfType<ProfileReviewDialog>().Any(),
                    "a result made stale by a connection opens no review and changes no connection or view");
                Console.WriteLine("S22 paused-scan connection rejection passed. No review, profile changes, saved-view changes or recovery point.");
                owner.WorkspaceCheckRunner = WorkspaceCheck.Run;
                settingsFile = File.ReadAllBytes(settings.FilePath);
            }

            Drive(owner, Open, window =>
            {
                var review = Expect<ProfileReviewDialog>(window);
                var list = Find<ListBox>(review, "ChangeRows");
                var box = Find<ComboBox>(review, "ChoiceBox");
                Check(review.Title == "Workspace check" && (string)Find<Button>(review, "ApplyButton").Content == "_Apply fixes" &&
                      AutomationProperties.GetName(list) == "Workspace findings" && !Find<Button>(review, "ApplyButton").IsEnabled &&
                      review.Plan!.Rows.Select(row => row.Profile).SequenceEqual(["Duplicate: Synthetic twin", "Unused tag: retired"]),
                    "the review lists each finding with its heading, and removals start as Keep so Apply is off");
                list.SelectedIndex = 0;
                list.UpdateLayout();
                Check(box.IsEnabled && AutomationProperties.GetName(box) == "Fix for Duplicate: Synthetic twin" &&
                      UIElementAutomationPeer.CreatePeerForElement(box).GetName() == "Fix for Duplicate: Synthetic twin" &&
                      box.Items.Cast<ImportChoiceOption>().Select(option => option.ToString())
                          .SequenceEqual(["Remove this duplicate", "Keep as it is"]),
                    "the picker is named after the finding and offers its fix or Keep");
                box.SelectedIndex = 0;
                Check(Find<Button>(review, "ApplyButton").IsEnabled && list.SelectedIndex == 0, "choosing a fix enables Apply and keeps the row");
                Click(review, "CancelButton");
            });
            Check(File.ReadAllBytes(store.FilePath).SequenceEqual(profiles) && File.ReadAllBytes(views.WorkspaceFilePath).SequenceEqual(savedViews) &&
                  File.ReadAllBytes(settings.FilePath).SequenceEqual(settingsFile) &&
                  store.GetRecoveryPoints().Count == 0 && owner.Profiles.Count == 3, "Cancel in the review writes nothing");
            Console.WriteLine("S22 desktop review cancellation passed. Profiles, views and settings unchanged, no recovery point.");

            Drive(owner, Open, window =>
            {
                var review = Expect<ProfileReviewDialog>(window);
                var list = Find<ListBox>(review, "ChangeRows");
                var box = Find<ComboBox>(review, "ChoiceBox");
                for (var row = 0; row < 2; row++)
                {
                    list.SelectedIndex = row;
                    list.UpdateLayout();
                    box.SelectedIndex = 0;
                }
                Check(review.Plan is { CanApply: true } plan && plan.RemovedIds.SequenceEqual([twin.Id]) && plan.RemovedViewIds.Count == 1,
                    "both fixes are chosen");
                Click(review, "ApplyButton");
            });
            Check(owner.Profiles.Select(profile => profile.Id).SequenceEqual(store.Load().Select(profile => profile.Id)) &&
                  owner.Profiles.All(profile => profile.Id != twin.Id) && store.GetRecoveryPoints().Count == 1,
                "Apply removes the duplicate after a recovery point and the list follows");
            var reloaded = new SavedViewStore(views.WorkspaceFilePath);
            Check(reloaded.Load().Count == 0, "Apply removes the chosen saved view");
        }
        finally
        {
            owner.Close();
        }
    });

    private static ConnectionProfile Profile(string name, string host, string group, string username) =>
        new() { Name = name, Host = host, Group = group, Username = username };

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

    private static T Find<T>(FrameworkElement scope, string name) where T : class =>
        scope.FindName(name) as T ?? throw new InvalidOperationException($"{name} is missing or isn't a {typeof(T).Name}.");

    private static CommandRegistry Registry(MainWindow owner) =>
        (CommandRegistry)typeof(MainWindow).GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    /// <summary>Lets the dispatcher run until the condition holds; a modal review opened meanwhile runs inside.</summary>
    private static void Until(FrameworkElement element, Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        while (!done())
        {
            if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new InvalidOperationException("S22 check failed: the workspace check didn't finish within 10 s.");
            Idle(element);
            Thread.Sleep(5);
        }
        Idle(element);
    }

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-s22-");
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
        if (!condition) throw new InvalidOperationException($"S22 check failed: {scenario}");
    }

    private static void Fails<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
