using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;

internal static class ProfileRecoveryChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("profile recovery: upgrade checkpoint preserves exact prior bytes outside ordinary retention", UpgradeCheckpoint);
        run("profile import: preview explains invalid and duplicate rows without writing anything", PreviewOnly);
        run("profile recovery: legacy import and restore round-trip additions, replacements and removals", RoundTrip);
        run("profile recovery: malformed imports and altered recovery points cannot be applied", InvalidInputs);
        run("profile recovery: failed recovery write and interrupted replacement preserve saved data and allow retry", InterruptedWrite);
        run("profile recovery: stale reviews cannot overwrite newer saves or external changes", StaleReview);
        run("profile recovery: snapshots keep the latest five and an empty inventory can be restored", RetentionAndEmpty);
        run("profile recovery: reviewing changes preserves startup backup recovery and damaged bytes", StartupRecovery);
        run("profile review dialog: row reasons are accessible and only explicit approval applies the review", Dialog);
    }

    private static void UpgradeCheckpoint() => WithStore((store, directory) =>
    {
        var original = Profile("Existing before upgrade");
        store.Save([original]);
        var bytes = File.ReadAllBytes(store.FilePath);
        var upgraded = new ProfileStore(store.FilePath, preserveUpgradeCheckpoint: true);
        var current = upgraded.Load();
        current[0].Name = "Edited by the new release";
        File.WriteAllText(Path.Combine(directory, "profile-recovery"), "Simulated inaccessible checkpoint directory");
        var refused = false;
        try { upgraded.Save(current); }
        catch (IOException) { refused = true; }
        Check(refused && bytes.SequenceEqual(File.ReadAllBytes(store.FilePath)));
        File.Delete(Path.Combine(directory, "profile-recovery"));
        upgraded.Save(current);
        var checkpoint = upgraded.GetRecoveryPoints().Single();
        Check(checkpoint.IsUpgradeCheckpoint && File.ReadAllBytes(checkpoint.FilePath).SequenceEqual(bytes));
        for (var index = 0; index <= ProfileStore.MaxRecoveryPoints; index++)
        {
            upgraded.Apply(upgraded.PreviewImport(upgraded.Load(), WriteImport(directory, [Profile($"Imported {index}")])));
        }
        var reopened = new ProfileStore(store.FilePath, preserveUpgradeCheckpoint: true);
        var points = reopened.GetRecoveryPoints();
        Check(points.Count == ProfileStore.MaxRecoveryPoints + 1 &&
            points.Single(point => point.IsUpgradeCheckpoint) == checkpoint);
        reopened.Apply(reopened.PreviewRestore(reopened.Load(), checkpoint));
        Check(reopened.Load().Single().Name == "Existing before upgrade");
    });

    public static void VerifyRestoreEntryPoint() => WithStore((store, directory) =>
    {
        var kept = Profile("Original server");
        var added = Profile("Imported server");
        store.Save([kept]);
        store.Apply(store.PreviewImport([kept], WriteImport(directory, [added])));
        var settings = new AppSettingsStore(Path.Combine(directory, "settings.json"));
        settings.Save(new AppSettings
        {
            FavoriteProfileIds = [kept.Id, added.Id],
            RecentConnections = [new RecentConnection { ProfileId = added.Id, LastConnected = DateTimeOffset.UnixEpoch }]
        });
        var window = new MainWindow(store, settings) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            ReviewRestoreFromToolbar(window, approve: false);
            Check(window.Profiles.Count == 2 && store.Load().Count == 2 && store.GetRecoveryPoints().Count == 1);

            ReviewRestoreFromToolbar(window, approve: true);
            Check(window.Profiles.Single().Id == kept.Id && store.Load().Single().Id == kept.Id);
            Check(window.FavoriteIds.SetEquals([kept.Id]) && settings.Load().RecentConnections.Count == 0);
            Check(store.ReadRecoveryPoint(store.GetRecoveryPoints()[0]).Count == 2);
        }
        finally
        {
            window.Close();
        }
    });

    private static void ReviewRestoreFromToolbar(MainWindow owner, bool approve)
    {
        var opened = false;
        ExceptionDispatchInfo? failure = null;
        var interaction = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var modal = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(window => window.Owner == owner && window.IsVisible);
            try
            {
                Check(modal is ProfileReviewDialog { Plan.CanApply: true } preview &&
                    preview.Plan.Rows.Any(row => row.Action == "Remove"));
                opened = true;
                var button = (Button)modal!.FindName(approve ? "ApplyButton" : "CancelButton");
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal?.Close();
            }
        });
        // C2: Restore profiles lives in the command bar's Data menu.
        var restore = (MenuItem)owner.FindName("RestoreProfilesMenuItem");
        restore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, restore));
        interaction.Abort();
        failure?.Throw();
        Check(opened);
    }

    private static void PreviewOnly() => WithStore((store, directory) =>
    {
        var existing = Profile("Original");
        store.Save([existing]);
        var before = File.ReadAllBytes(store.FilePath);
        var added = Profile("New server");
        var duplicateId = Profile("Other label");
        duplicateId.Id = existing.Id;
        var bad = Profile("Invalid remote");
        bad.Host = "invalid host";
        var path = WriteImport(directory, [added, Profile(" original "), duplicateId, null, bad, Profile("NEW SERVER")]);

        var plan = store.PreviewImport(store.Load(), path);
        Check(plan.CanApply && plan.Rows.Select(row => row.Action).SequenceEqual(["Add", "Skip", "Skip", "Skip", "Skip", "Skip"]));
        Check(plan.Rows[1].Reason.Contains("name") && plan.Rows[2].Reason.Contains("identifier"));
        Check(plan.Rows[3].Reason.Contains("does not contain") && plan.Rows[4].Reason.Contains("computer name"));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before));
        Check(store.GetRecoveryPoints().Count == 0 && !File.Exists(store.BackupPath));
    });

    private static void RoundTrip() => WithStore((store, directory) =>
    {
        var original = Profile("Original");
        var missingLater = Profile("Restored later");
        var legacy = JsonSerializer.Serialize(new[] { original, missingLater }).Replace(",\"Notes\":\"\"", "");
        File.WriteAllText(store.FilePath, legacy, Encoding.Unicode);
        var originalBytes = File.ReadAllBytes(store.FilePath);
        var current = store.Load();
        Check(current.Count == 2 && current.All(profile => profile.Notes == ""));
        var extra = Profile("Imported");
        var import = store.PreviewImport(current, WriteImport(directory, [extra]));
        var snapshot = store.Apply(import);
        Check(File.ReadAllBytes(store.BackupPath).SequenceEqual(originalBytes));
        Check(store.ReadRecoveryPoint(snapshot).Select(profile => profile.Id).SequenceEqual([original.Id, missingLater.Id]));

        original.Host = "changed.example.com";
        store.Save([original, extra]);
        var restore = store.PreviewRestore(store.Load(), snapshot);
        Check(restore.CanApply && restore.Rows.Select(row => row.Action).SequenceEqual(["Replace", "Add", "Remove"]));
        Check(restore.Rows[0].Reason.Contains("changed.example.com"));
        var undoRestore = store.Apply(restore);
        var restored = store.Load();
        Check(restored.Select(profile => profile.Id).SequenceEqual([original.Id, missingLater.Id]));
        Check(restored[0].Host == "demo.example.com");
        Check(store.ReadRecoveryPoint(undoRestore).Select(profile => profile.Id).SequenceEqual([original.Id, extra.Id]));
    });

    private static void InvalidInputs() => WithStore((store, directory) =>
    {
        var original = Profile("Original");
        store.Save([original]);
        var path = Path.Combine(directory, "broken.json");
        File.WriteAllText(path, "{");
        var before = File.ReadAllBytes(store.FilePath);
        Fails<JsonException>(() => store.PreviewImport([original], path));
        using (var oversized = File.Create(path))
        {
            oversized.SetLength(ProfileStore.MaxImportBytes + 1);
        }
        Fails<InvalidDataException>(() => store.PreviewImport([original], path));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before) && store.GetRecoveryPoints().Count == 0);

        var point = store.Apply(store.PreviewImport([original], WriteImport(directory, [Profile("New server")])));
        var current = store.Load();
        var importedBytes = File.ReadAllBytes(store.FilePath);
        File.AppendAllText(point.FilePath, " ");
        Fails<InvalidDataException>(() => store.PreviewRestore(current, point));
        var invalid = ProfileChangePlan.Restore(current, [null, original, original]);
        Check(!invalid.CanApply && invalid.Rows.Count(row => row.Action == "Invalid") == 2);

        // What a restore changes is read first; what stays as it is comes after it.
        ConnectionProfile same = Profile("Same"), renamed = Profile("Renamed"), gone = Profile("Gone"), back = Profile("Back");
        var earlier = renamed.Copy();
        earlier.Name = "Earlier name";
        var mixed = ProfileChangePlan.Restore([same, renamed, gone], [same, earlier, back]);
        Check(mixed.Rows.Select(row => row.Action).SequenceEqual(["Replace", "Add", "Remove", "Keep"]) &&
              mixed.After.Select(profile => profile.Id).SequenceEqual([same.Id, renamed.Id, back.Id]));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(importedBytes));
    });

    private static void InterruptedWrite() => WithStore((store, directory) =>
    {
        store.Save([Profile("Earlier backup")]);
        var original = Profile("Original");
        store.Save([original]);
        var before = File.ReadAllBytes(store.FilePath);
        var backup = File.ReadAllBytes(store.BackupPath);
        var plan = store.PreviewImport([original], WriteImport(directory, [Profile("New server")]));

        var blockedDirectory = Path.Combine(directory, "profile-recovery");
        File.WriteAllText(blockedDirectory, "Synthetic storage obstruction");
        Fails<IOException>(() => store.Apply(plan));
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before) && File.ReadAllBytes(store.BackupPath).SequenceEqual(backup));
        File.Delete(blockedDirectory);

        using (File.Open(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Fails<IOException>(() => store.Apply(plan));
        }
        Check(File.ReadAllBytes(store.FilePath).SequenceEqual(before));
        Check(File.ReadAllBytes(store.BackupPath).SequenceEqual(backup));
        Check(store.ReadRecoveryPoint(store.GetRecoveryPoints().Single()).Single().Id == original.Id);
        Check(!Directory.EnumerateFiles(directory, "*.tmp", SearchOption.AllDirectories).Any());

        store.Apply(plan);
        Check(store.Load().Count == 2);
    });

    private static void StaleReview() => WithStore((store, directory) =>
    {
        var old = Profile("Original");
        store.Save([old]);
        var path = WriteImport(directory, [Profile("New server")]);
        var plan = store.PreviewImport([old], path);
        store.Save([Profile("Newer save")]);
        Fails<ProfileSourceChangedException>(() => store.Apply(plan));
        plan = store.PreviewImport(store.Load(), path);
        var outside = Profile("External change");
        ProfileStore.Export(store.FilePath, [outside]);
        Fails<ProfileSourceChangedException>(() => store.Apply(plan));
        Check(store.Load().Single().Id == outside.Id && store.GetRecoveryPoints().Count == 0);
    });

    private static void RetentionAndEmpty() => WithStore((store, directory) =>
    {
        var first = store.Apply(store.PreviewImport(store.Load(), WriteImport(directory, [Profile("First")])));
        Check(store.ReadRecoveryPoint(first).Count == 0);
        var restore = store.PreviewRestore(store.Load(), first);
        Check(restore.CanApply && restore.Rows.Single().Action == "Remove");
        store.Apply(restore);
        Check(store.Load().Count == 0);

        for (var index = 0; index < ProfileStore.MaxRecoveryPoints + 1; index++)
        {
            var path = WriteImport(directory, [Profile($"Connection {index}")]);
            store.Apply(store.PreviewImport(store.Load(), path));
        }
        var points = store.GetRecoveryPoints();
        Check(points.Count == ProfileStore.MaxRecoveryPoints && !File.Exists(first.FilePath));
        Check(Directory.GetFiles(Path.GetDirectoryName(points[0].FilePath)!, "*.json").Length == ProfileStore.MaxRecoveryPoints);
        Check(store.ReadRecoveryPoint(points[0]).Count == ProfileStore.MaxRecoveryPoints);
    });

    private static void StartupRecovery() => WithStore((store, directory) =>
    {
        var original = Profile("Original backup");
        var next = Profile("Next");
        store.Save([original]);
        store.Save([next]);
        const string damaged = "{ broken prior profiles";
        File.WriteAllText(store.FilePath, damaged);
        var current = store.Load();
        Check(store.RecoveredFromBackup && current.Single().Id == original.Id);
        var before = File.ReadAllBytes(store.BackupPath);
        var point = store.Apply(store.PreviewImport(current, WriteImport(directory, [Profile("Imported")])));
        Check(File.ReadAllBytes(store.BackupPath).SequenceEqual(before));
        Check(File.ReadAllText(store.PreservedCorruptPath!) == damaged);
        Check(store.ReadRecoveryPoint(point).Single().Id == original.Id && store.Load().Count == 2);
    });

    private static void Dialog()
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                WithStore((store, directory) =>
                {
                    var plan = store.PreviewImport(store.Load(), WriteImport(directory, [Profile("Preview server"), null]));
                    Check(!ReviewDialog(new ProfileReviewDialog(plan), approve: false));
                    Check(!File.Exists(store.FilePath) && store.GetRecoveryPoints().Count == 0);
                    Check(ReviewDialog(new ProfileReviewDialog(plan), approve: true));
                    var point = store.Apply(plan);
                    var restore = new ProfileReviewDialog([point], item => store.PreviewRestore(store.Load(), item));
                    Check(!ReviewDialog(restore, approve: false));
                    Check(store.Load().Single().Name == "Preview server");
                    File.AppendAllText(point.FilePath, " ");
                    Check(!ReviewDialog(new ProfileReviewDialog([point], item => store.PreviewRestore(store.Load(), item)),
                        approve: false, usable: false));
                });
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static bool ReviewDialog(ProfileReviewDialog dialog, bool approve, bool usable = true)
    {
        ExceptionDispatchInfo? failure = null;
        dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            try
            {
                var apply = (Button)dialog.FindName("ApplyButton");
                var cancel = (Button)dialog.FindName("CancelButton");
                var list = (ListBox)dialog.FindName("ChangeRows");
                Check(apply.IsEnabled == usable && !apply.IsDefault && cancel.IsCancel);
                // The label has a peer only after a UI Automation client visits it, so the picker carries its own name.
                var points = (System.Windows.Controls.ComboBox)dialog.FindName("RecoveryPoints");
                Check(((FrameworkElement)dialog.FindName("RecoveryPicker")).Visibility != Visibility.Visible ||
                    new ComboBoxAutomationPeer(points).GetName() == "Recovery point");
                if (usable)
                {
                    list.SelectedIndex = 0;
                    list.UpdateLayout();
                    var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                    Check(AutomationProperties.GetName(item) == dialog.Plan!.Rows[0].AccessibleName);
                }
                ((IInvokeProvider)new ButtonAutomationPeer(approve ? apply : cancel)).Invoke();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                dialog.Close();
            }
        });
        var result = dialog.ShowDialog();
        failure?.Throw();
        return result == true;
    }

    private static ConnectionProfile Profile(string name) => new() { Name = name, Host = "demo.example.com" };

    private static string WriteImport(string directory, IReadOnlyList<ConnectionProfile?> profiles)
    {
        var path = Path.Combine(directory, "import.json");
        File.WriteAllText(path, JsonSerializer.Serialize(profiles));
        return path;
    }

    private static void WithStore(Action<ProfileStore, string> check)
    {
        var directory = Directory.CreateTempSubdirectory("rdcm-profile-recovery-");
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

    private static void Check(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Profile recovery assertion failed.");
        }
    }

    private static void Fails<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}
