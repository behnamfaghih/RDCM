using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

internal static partial class WorkspaceBackupChecks
{
    private static void CheckWorkspaceInventory()
    {
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var cutoff = now.AddDays(-180);
        var profiles = Enumerable.Range(0, 5000).Select(index => new ConnectionProfile
        {
            Name = index < 2 ? "CopyZZHOST0000" : $"Inventory {index}",
            Host = $"zzhost{(index == 1 ? 0 : index):D4}.example.test",
            Username = "ZZRealm\\ZZAccount",
            Port = 3389,
            Group = "Lab",
            Tags = ["SQL"],
            Notes = "ZZPrivateNote"
        }).ToArray();
        var views = new[]
        {
            new SavedView(Guid.NewGuid(), "Unused filter", "tag:ZZAccountMissing", ConnectionListMode.All),
            new SavedView(Guid.NewGuid(), "Empty filter", "group:ZZRealmMissing", ConnectionListMode.All),
            new SavedView(Guid.NewGuid(), "ZZHOST0000 favourites", "tag:SQL", ConnectionListMode.Favorites)
        };
        var dates = profiles.Take(4999).Select(profile => new RecentConnection
        {
            ProfileId = profile.Id, LastConnected = cutoff
        }).ToArray();
        var input = new WorkspaceCheckInput(profiles, views, [],
            [new RecentConnection { ProfileId = profiles[0].Id, LastConnected = cutoff.AddTicks(1) }], now)
        {
            ConnectionDates = dates
        };

        using var network = new BackupNetworkEvents();
        var timer = Stopwatch.StartNew();
        var result = WorkspaceCheck.Run(input);
        timer.Stop();
        Console.WriteLine($"Workspace check A18, 5000 synthetic profiles: {timer.Elapsed.TotalMilliseconds:F1} ms.");
        Require(timer.Elapsed < TimeSpan.FromSeconds(1), "Workspace check exceeded the 5000-profile time limit.");
        Require(network.Events == 0, "Workspace check emitted managed network events.");

        foreach (var kind in Enum.GetValues<WorkspaceFindingKind>())
        {
            var expected = kind == WorkspaceFindingKind.NotConnectedRecently ? 4998 : 1;
            Require(result.Findings.Count(finding => finding.Kind == kind) == expected,
                $"Unexpected workspace finding count for {kind}.");
        }
        var stale = result.Findings.Where(finding => finding.Kind == WorkspaceFindingKind.NotConnectedRecently)
            .Select(finding => finding.ProfileId).ToHashSet();
        Require(stale.Contains(profiles[1].Id) && !stale.Contains(profiles[0].Id) && !stale.Contains(profiles[^1].Id),
            "The exact cutoff, newer Recent date or unknown history was judged incorrectly.");
        Require(result.Findings.All(finding => !string.IsNullOrWhiteSpace(finding.FixAction) &&
            !string.IsNullOrWhiteSpace(finding.FixLabel) &&
            (finding.ProfileId.HasValue ^ finding.ViewId.HasValue)), "A finding has no usable review action.");
        Require(result.Findings.Where(finding => finding.RemovesProfile || finding.ViewId.HasValue)
            .All(finding => !finding.FixByDefault), "A removal was selected by default.");
        var rename = result.Findings.Single(finding => finding.Kind == WorkspaceFindingKind.InvalidValue);
        Require(rename.ProfileId == profiles[1].Id && rename.NewName is not null && rename.FixByDefault,
            "The duplicate name has no proposed rename.");
        Require(result.Findings.Where(finding => finding.ViewId.HasValue).Select(finding => finding.ViewId!.Value)
            .ToHashSet().SetEquals(views.Select(view => view.Id)), "A finding targets the wrong saved view.");

        var visible = result.Summary + string.Concat(result.Findings.Select(finding =>
            $"\n{finding.Heading}\n{finding.Item}\n{finding.Detail}\n{finding.FixAction}\n{finding.FixLabel}"));
        foreach (var marker in new[] { "zzhost0000", "zzrealm", "zzaccount", "zzprivatenote" })
            Require(!visible.Contains(marker, StringComparison.OrdinalIgnoreCase),
                "A private synthetic identifier appeared in the workspace report.");
        Require(profiles[1].Name == "CopyZZHOST0000" && profiles[1].Notes == "ZZPrivateNote",
            "The read-only check changed a profile.");

        var complete = WorkspaceCheck.Run(new WorkspaceCheckInput([profiles[^1]], [], [], [], now)
        {
            ConnectionDatesSince = cutoff
        });
        Require(complete.Findings.Count == 1 && complete.Findings[0].Kind == WorkspaceFindingKind.NotConnectedRecently,
            "A profile without a date was missed after 180 days of complete history.");
        Require(network.Events == 0, "The history check emitted managed network events.");
    }

    private static void CheckWorkspaceCancellation()
    {
        using var network = new BackupNetworkEvents();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var empty = new WorkspaceCheckInput([], [], [], [], DateTimeOffset.UnixEpoch);
        Expect<OperationCanceledException>(() => WorkspaceCheck.Run(empty, cancelled.Token));

        using var during = new CancellationTokenSource();
        var input = empty with { Views = new CancelOnViewRead(during) };
        Expect<OperationCanceledException>(() => WorkspaceCheck.Run(input, during.Token));
        Require(during.IsCancellationRequested, "The final view was not read.");
        Require(network.Events == 0, "Cancelled workspace checks emitted managed network events.");
    }

    internal static void CheckWorkspaceDispatcherCancellation() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var owner = new MainWindow(fixture.ProfileStore, fixture.SettingsStore)
        {
            ShowActivated = false, ShowInTaskbar = false
        };
        using var release = new ManualResetEventSlim();
        try
        {
            owner.Show();
            WaitUntil(() => owner.IsLoaded && owner.IsVisible);
            var paths = new[] { fixture.SettingsStore.FilePath, fixture.ProfileStore.FilePath, fixture.Views.WorkspaceFilePath };
            var before = paths.ToDictionary(path => path, File.ReadAllBytes);
            using var network = new BackupNetworkEvents();
            var pending = new WorkspaceCheckContinuation();
            var scanToken = CancellationToken.None;
            owner.WorkspaceCheckRunner = (input, token) =>
            {
                if (!release.Wait(TimeSpan.FromSeconds(8), token))
                    throw new InvalidOperationException("The workspace runner was not released.");
                var result = WorkspaceCheck.Run(input, token);
                scanToken = token;
                return result;
            };

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var previous = SynchronizationContext.Current;
            try
            {
                // Keep the worker blocked until the await has captured this context.
                SynchronizationContext.SetSynchronizationContext(pending);
                typeof(MainWindow).GetMethod("CheckWorkspace", flags)!.Invoke(owner, null);
                Require(owner.IsCheckingWorkspace && !pending.Posted.Task.IsCompleted,
                    "The scan did not suspend before worker completion.");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                release.Set();
            }

            // Task.Run posts its continuation only after the runner has returned.
            WaitUntil(() => pending.Posted.Task.IsCompleted);
            var resume = pending.Posted.Task.GetAwaiter().GetResult();
            Require(owner.IsCheckingWorkspace && scanToken.CanBeCanceled && !scanToken.IsCancellationRequested,
                "The worker did not finish normally before cancellation.");
            Require(typeof(MainWindow).GetMethod("CancelWorkspaceCheck", flags)!.Invoke(owner, null) is true &&
                scanToken.IsCancellationRequested, "The completed scan did not accept cancellation.");

            var resumed = owner.Dispatcher.InvokeAsync(resume, DispatcherPriority.Normal);
            // ShowDialog pumps the dispatcher. Close an unexpected dialog so a regression fails without hanging.
            var probe = owner.Dispatcher.InvokeAsync(() =>
            {
                var dialogs = owner.OwnedWindows.Cast<Window>().ToArray();
                foreach (var dialog in dialogs) dialog.Close();
                return dialogs.Length;
            }, DispatcherPriority.ApplicationIdle);
            WaitUntil(() => resumed.Task.IsCompleted && probe.Task.IsCompleted);
            resumed.Task.GetAwaiter().GetResult();
            Require(probe.Task.GetAwaiter().GetResult() == 0 && !owner.OwnedWindows.OfType<ProfileReviewDialog>().Any(),
                "Cancelling after worker completion opened a review or warning.");
            Require(!owner.IsCheckingWorkspace && Find<TextBlock>(owner, "StatusText").Text ==
                "Workspace check cancelled. Nothing was changed.", "The dispatcher did not finish as cancelled.");
            foreach (var (path, bytes) in before)
                Require(File.ReadAllBytes(path).SequenceEqual(bytes), "Dispatcher cancellation changed workspace bytes.");
            Require(network.Events == 0, "Dispatcher cancellation emitted managed network events.");
        }
        finally
        {
            release.Set();
            if (owner.IsVisible) owner.Close();
        }
    });

    private sealed class WorkspaceCheckContinuation : SynchronizationContext
    {
        public TaskCompletionSource<Action> Posted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Post(SendOrPostCallback callback, object? state) =>
            Posted.SetResult(() => callback(state));
    }

    private sealed class CancelOnViewRead(CancellationTokenSource cancellation) : IReadOnlyList<SavedView>
    {
        public int Count => 1;

        public SavedView this[int index]
        {
            get
            {
                if (index != 0) throw new ArgumentOutOfRangeException(nameof(index));
                cancellation.Cancel();
                return new SavedView(Guid.NewGuid(), "Synthetic view", "tag:Missing", ConnectionListMode.All);
            }
        }

        public IEnumerator<SavedView> GetEnumerator() { yield return this[0]; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
