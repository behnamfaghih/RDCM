using System.Diagnostics;
using System.Globalization;
using System.IO;
using RDCM;

internal static partial class WorkspaceBackupChecks
{
    public static void Performance()
    {
        foreach (var (count, repetitions, notes) in new[]
                 { (100, 15, false), (1_000, 15, false), (5_000, 15, false), (25_000, 5, false), (1_000, 15, true) })
        {
            WithFolder(folder =>
            {
                var profiles = new ProfileStore(Path.Combine(folder, "connections.json"));
                var templates = new TemplateStore(Path.Combine(folder, "templates.json"));
                var views = new SavedViewStore(Path.Combine(folder, "savedviews.json"));
                var settings = new AppSettingsStore(Path.Combine(folder, "settings.json"));
                var tenTags = Enumerable.Range(1, 10).Select(tag => $"Tag {tag:d2}").ToArray();
                var inventory = Enumerable.Range(1, count).Select(i => new ConnectionProfile
                {
                    Name = $"Fictional workstation {i}", Host = $"workstation-{i}.example.test",
                    Group = $"Lab {i % 20}", Username = "LAB\\sample", Tags = tenTags,
                    LocalResources = new() { Clipboard = RedirectionPreference.Block },
                    Notes = notes ? $"{i} " + new string('n', 1_016) : ""
                }).ToArray();
                profiles.Save(inventory);
                templates.Save(Enumerable.Range(1, 100)
                    .Select(i => new ConnectionTemplate(Guid.NewGuid(), $"Template {i}", 3389, "Lab")).ToArray());
                views.Save(Enumerable.Range(1, 500)
                    .Select(i => new SavedView(Guid.NewGuid(), $"View {i}", "tag:\"Tag 01\"", ConnectionListMode.All)).ToArray());
                var definitions = views.Load();
                var preferences = new AppSettings
                {
                    Appearance = "Light", FavoriteProfileIds = [.. inventory.Take(20).Select(profile => profile.Id)]
                };
                settings.Save(preferences);

                var stopwatch = Stopwatch.StartNew();
                var samples = new List<double[]>();
                long bytes = 0;
                long peakWorkingSet = 0;
                for (var run = -2; run < repetitions; run++)
                {
                    var times = new Dictionary<BackupStep, double>();
                    var path = Path.Combine(folder, $"bench-{run}.rdcmbackup");
                    var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                    var captureStart = stopwatch.Elapsed.TotalMilliseconds;
                    var snapshot = WorkspaceBackupCapture.Take(profiles, settings, templates, views, inventory,
                        definitions, "Light", false, false, [], preferences.FavoriteProfileIds, [], true, false, false, CancellationToken.None);
                    var capture = stopwatch.Elapsed.TotalMilliseconds - captureStart;
                    WorkspaceBackupArchive.Export(path, snapshot, notes, CancellationToken.None,
                        checkpoint: (step, _) => times[step] = stopwatch.Elapsed.TotalMilliseconds);
                    var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                    using var process = Process.GetCurrentProcess();
                    peakWorkingSet = Math.Max(peakWorkingSet, process.PeakWorkingSet64);
                    bytes = new FileInfo(path).Length;
                    if (run >= 0)
                        samples.Add([capture, Times(BackupStep.Validate, BackupStep.SerializeProfiles),
                            Times(BackupStep.SerializeProfiles, BackupStep.CreateArchive),
                            Times(BackupStep.CreateArchive, BackupStep.Reopen),
                            Times(BackupStep.Reopen, BackupStep.Publish), Times(BackupStep.Publish, BackupStep.Completed),
                            allocated / (1024d * 1024d)]);
                    File.Delete(path);

                    double Times(BackupStep start, BackupStep end) => times[end] - times[start];
                }

                Console.WriteLine(FormattableString.Invariant(
                    $"Profiles={count} Notes={notes} WarmRuns={repetitions} ZIPBytes={bytes} ProcessPeakMiB={peakWorkingSet / 1048576d:F1}"));
                string[] labels = ["CaptureMs", "ValidateMs", "SerializeMs", "WriteMs", "VerifyMs", "PublishMs", "AllocatedMiB"];
                for (var column = 0; column < labels.Length; column++)
                {
                    var ordered = samples.Select(sample => sample[column]).Order().ToArray();
                    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"  {labels[column]} p50={Percentile(ordered, .50):F2} p95={Percentile(ordered, .95):F2}"));
                }
            });
        }
    }

    private static double Percentile(double[] ordered, double percentile) =>
        ordered[(int)Math.Ceiling(ordered.Length * percentile) - 1];
}
