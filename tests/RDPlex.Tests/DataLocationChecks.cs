using System.IO;
using System.Security.Cryptography;
using RDCM;

/// <summary>
/// TD-12: where RDCM keeps its workspace, and the Store package's first-start copy of the installer build's folder.
/// Everything here works in temporary folders; the real %LOCALAPPDATA%\RDCM and %USERPROFILE%\.rdcm are never touched.
/// </summary>
internal static class DataLocationChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("TD-12 data location: installer and ZIP builds keep %LOCALAPPDATA%\\RDCM, the Store package uses %USERPROFILE%\\.rdcm, and this unpackaged process uses the installer folder",
            Location);
        run("TD-12 Store first start: the installer folder is copied whole and byte-identical (recovery points, kept-aside files, logs, hidden files, empty folders), the source is unchanged and a note says where it came from",
            CopiesEverything);
        run("TD-12 Store first start: an existing Store folder is never merged or replaced, a missing or empty installer folder copies nothing, a stale staging folder is replaced, and a failed copy (an unreadable file, a running installer RDPlex, a folder link) leaves neither a Store nor a staging folder and names no full path",
            CopyEdges);
        run("TD-12 Store first start: recovery points made by the installer build are listed and read back in the copy, and copies keep their last-write times",
            RecoveryPointsInCopy);
    }

    private static void Location()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Require(DataLocation.FolderFor(packaged: false) == Path.Combine(localData, "RDCM"), "Installer folder.");
        Require(DataLocation.FolderFor(packaged: true) == Path.Combine(profile, ".rdcm"), "Store folder.");
        Require(!DataLocation.IsPackaged, "RDPlex.Tests runs without package identity, outside a package layout.");
        using (var layout = new TempFolder())
        {
            Require(!DataLocation.IsPackageLayout(layout.Path), "A folder without a package manifest isn't a package layout.");
            File.WriteAllText(Path.Combine(layout.Path, DataLocation.PackageManifestName), "<Package/>");
            Require(DataLocation.IsPackageLayout(layout.Path), "The package manifest beside the executable marks the Store build.");
        }
        Require(DataLocation.Folder == DataLocation.FolderFor(packaged: false) && DataLocation.InstallerFolder == DataLocation.Folder,
            "This process uses the installer folder.");
        Require(DataLocation.DisplayFolder == @"%LOCALAPPDATA%\RDCM", "Display form.");
        Require(Path.GetDirectoryName(new ProfileStore().FilePath) == DataLocation.Folder &&
                Path.GetDirectoryName(new AppSettingsStore().FilePath) == DataLocation.Folder, "The stores use DataLocation.Folder.");
        // Outside AppData, so Windows doesn't redirect a packaged app's new files into the package's private folder.
        var appData = Path.Combine(profile, "AppData") + Path.DirectorySeparatorChar;
        Require(!DataLocation.FolderFor(packaged: true).StartsWith(appData, StringComparison.OrdinalIgnoreCase), "Store folder outside AppData.");
    }

    private static void CopiesEverything()
    {
        using var temp = new TempFolder();
        var source = Path.Combine(temp.Path, "RDCM");
        var target = Path.Combine(temp.Path, ".rdcm");
        var files = new Dictionary<string, string>
        {
            ["connections.json"] = """[{"Id":"5d2a9c3e-61f0-4b7a-8c1d-0e6f4a7b0101","Name":"Alpha","Host":"alpha.example.test","Port":3389}]""",
            ["connections.json.bak"] = "[]",
            ["connections.json.newer-20261201T000000Z"] = """{"FutureField":1}""",
            ["settings.json"] = """{"Appearance":"Dark","DiagnosticLogEnabled":true}""",
            ["settings.json.invalid"] = "{not json",
            ["connections.json.corrupt-20261130T000000Z"] = "\u0000\u0001 broken",
            ["templates.json"] = "[]",
            ["savedviews.json"] = "[]",
            [Path.Combine("Logs", "rdcm-diagnostics.log")] = "2026-12-01 Information Something.",
            [Path.Combine("checkpoints", "before-2.0.0", "connections.json")] = "[]",
        };
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(source, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        var hidden = Path.Combine(source, "hidden-note.txt");
        File.WriteAllText(hidden, "hidden");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        files["hidden-note.txt"] = "hidden";
        Directory.CreateDirectory(Path.Combine(source, "empty", "nested"));
        var before = Snapshot(source);

        var result = DataLocation.CopyInstallerData(source, target, "9.9.9", new DateTimeOffset(2026, 12, 20, 1, 2, 0, TimeSpan.Zero));

        Require(result.Outcome == DataMigrationOutcome.Copied && result.FileCount == files.Count && result.Error is null,
            $"Outcome {result.Outcome}, {result.FileCount} files, error {result.Error}.");
        foreach (var relative in files.Keys)
        {
            var copy = Path.Combine(target, relative);
            Require(File.Exists(copy) && Hash(copy) == before[relative], $"{relative} copied byte-identical.");
        }
        Require(Directory.Exists(Path.Combine(target, "empty", "nested")), "Empty folders kept.");
        var note = File.ReadAllText(Path.Combine(target, DataLocation.MigrationNoteName));
        Require(note.Contains(@"%LOCALAPPDATA%\RDCM", StringComparison.Ordinal) && note.Contains("9.9.9", StringComparison.Ordinal) &&
                note.Contains("2026-12-20 01:02 UTC", StringComparison.Ordinal) && !note.Contains(temp.Path, StringComparison.OrdinalIgnoreCase),
            "The note names the source folder by its environment form, the version and the time, never a real path.");
        var copied = Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length;
        Require(copied == files.Count + 1, $"Nothing else in the Store folder ({copied} files).");
        Require(!Directory.Exists(target + DataLocation.StagingSuffix), "No staging folder left.");
        var after = Snapshot(source);
        Require(after.Count == before.Count && after.All(entry => before.TryGetValue(entry.Key, out var hash) && hash == entry.Value),
            "The installer folder is unchanged.");
    }

    private static void CopyEdges()
    {
        using var temp = new TempFolder();
        var source = Path.Combine(temp.Path, "RDCM");
        var target = Path.Combine(temp.Path, ".rdcm");
        var now = DateTimeOffset.UtcNow;

        var missing = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
        Require(missing.Outcome == DataMigrationOutcome.NothingToCopy && !Directory.Exists(target), "Missing source: nothing copied, no Store folder.");
        Directory.CreateDirectory(Path.Combine(source, "Logs"));
        var empty = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
        Require(empty.Outcome == DataMigrationOutcome.NothingToCopy && !Directory.Exists(target), "Source without files: nothing copied.");

        File.WriteAllText(Path.Combine(source, "connections.json"), "[]");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "connections.json"), "[\"store\"]");
        var present = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
        Require(present.Outcome == DataMigrationOutcome.AlreadyPresent && File.ReadAllText(Path.Combine(target, "connections.json")) == "[\"store\"]" &&
                Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length == 1, "An existing Store folder is left exactly as it was.");
        Directory.Delete(target, recursive: true);

        var staging = target + DataLocation.StagingSuffix;
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "partial.tmp"), "left by an interrupted copy");
        var restarted = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
        Require(restarted.Outcome == DataMigrationOutcome.Copied && !File.Exists(Path.Combine(target, "partial.tmp")) && !Directory.Exists(staging),
            "A stale staging folder is replaced by a fresh copy.");
        Directory.Delete(target, recursive: true);

        var before = Snapshot(source);
        DataMigrationResult failed;
        using (new FileStream(Path.Combine(source, "connections.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            failed = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
        }
        Require(failed.Outcome == DataMigrationOutcome.Failed && failed.Error is { } error && error.Contains("connections.json", StringComparison.Ordinal) &&
                !error.Contains(temp.Path, StringComparison.OrdinalIgnoreCase) && !error.Contains(Path.DirectorySeparatorChar + Environment.UserName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
            $"Unreadable source fails, naming the file but no full path or account ({failed.Outcome}: {failed.Error}).");
        Require(!Directory.Exists(target) && !Directory.Exists(staging), "A failed copy leaves no Store folder and no staging folder.");
        var after = Snapshot(source);
        Require(after.Count == before.Count && after.All(entry => before[entry.Key] == entry.Value), "The source is unchanged after a failure.");
        using (new SingleInstanceGuard(SingleInstanceGuard.NameFor(source)))
        {
            var running = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
            Require(running.Outcome == DataMigrationOutcome.Failed && !Directory.Exists(target) && !Directory.Exists(staging),
                $"Nothing is copied while an installer RDPlex uses the folder ({running.Outcome}).");
        }
        // A link back to the folder above. Creating one needs Developer Mode or administrator rights (the hosted runner).
        var link = Path.Combine(source, "link");
        var linkCreated = false;
        try
        {
            Directory.CreateSymbolicLink(link, temp.Path);
            linkCreated = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        if (linkCreated)
        {
            var linked = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
            Directory.Delete(link);
            Require(linked.Outcome == DataMigrationOutcome.Failed && !Directory.Exists(target) && !Directory.Exists(staging),
                $"A folder link stops the copy ({linked.Outcome}).");
        }
        var retried = DataLocation.CopyInstallerData(source, target, "9.9.9", now);
        Require(retried.Outcome == DataMigrationOutcome.Copied, "The next start copies it.");
    }

    private static void RecoveryPointsInCopy()
    {
        using var temp = new TempFolder();
        var source = Path.Combine(temp.Path, "RDCM");
        var target = Path.Combine(temp.Path, ".rdcm");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "connections.json"),
            """[{"Id":"5d2a9c3e-61f0-4b7a-8c1d-0e6f4a7b0201","Name":"Before","Host":"before.example.test","Port":3389}]""");
        var import = Path.Combine(temp.Path, "import.json");
        File.WriteAllText(import, """[{"Name":"Added","Host":"added.example.test"}]""");
        var installer = new ProfileStore(Path.Combine(source, "connections.json"));
        installer.Apply(installer.PreviewImport(installer.Load(), import));
        var points = installer.GetRecoveryPoints();
        Require(points.Count >= 1, "The installer build made a recovery point.");
        var written = File.GetLastWriteTimeUtc(Path.Combine(source, "connections.json"));

        var result = DataLocation.CopyInstallerData(source, target, "9.9.9", DateTimeOffset.UtcNow);

        Require(result.Outcome == DataMigrationOutcome.Copied, $"Copied ({result.Outcome}, {result.Error}).");
        var store = new ProfileStore(Path.Combine(target, "connections.json"));
        Require(store.Load().Select(profile => profile.Name).Order().SequenceEqual(["Added", "Before"]), "The copied profiles load.");
        var copiedPoints = store.GetRecoveryPoints();
        Require(copiedPoints.Count == points.Count && store.ReadRecoveryPoint(copiedPoints[0]).Single().Name == "Before",
            "The Store build lists the copied recovery points and reads them back, integrity check included.");
        Require(File.GetLastWriteTimeUtc(Path.Combine(target, "connections.json")) == written, "The copy keeps the last-write time.");
    }

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(folder, path), Hash, StringComparer.OrdinalIgnoreCase);

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"Not met: {what}");
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("rdcm-td12-").FullName;

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.GetFiles(Path, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
