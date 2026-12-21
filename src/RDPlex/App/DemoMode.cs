using System.IO;

namespace RDCM;

public enum DemoRequestKind
{
    /// <summary>No --demo: RDCM starts with the user's own data, as in 1.5.3.</summary>
    None,
    Demo,
    /// <summary>--demo with anything else. Nothing is opened, so a typo can't fall back to the user's own data.</summary>
    Invalid
}

/// <summary>
/// F11 (TD-11): <c>RDPlex.exe --demo</c> opens fictional connections in a new temporary folder and never reads or writes the
/// user's own data folder. The demo has its own single-instance name, takes no --connect hand-offs, publishes no taskbar
/// jump list, and its title says "Demo". The reserved <c>.example</c> names are fictional labels.
/// Demo recovery checks use an in-memory result without resolving names or opening sockets.
/// </summary>
public static class DemoMode
{
    public const string DemoSwitch = "--demo";
    public const string FolderPrefix = "RDCM-Demo-";
    public const string WindowTitle = "RDPlex - Demo (fictional connections)";
    // TD-14: a demo window started by an RDCM.exe from before the rename.
    private const string FormerWindowTitle = "RDCM - Demo (fictional connections)";
    public const string InvalidMessage =
        "RDPlex didn't start the demo: use RDPlex.exe --demo on its own, without other options. Nothing was opened.";
    public const string CreateFailedMessage =
        "RDPlex couldn't create the temporary demo folder, so the demo didn't start. Your own connections weren't opened or changed.";

    /// <summary>Exactly one argument, <c>--demo</c> (any case), starts the demo; --demo with anything else is refused.</summary>
    public static DemoRequestKind Parse(IReadOnlyList<string>? args)
    {
        if (args is null || !args.Any(arg => string.Equals(arg, DemoSwitch, StringComparison.OrdinalIgnoreCase)))
            return DemoRequestKind.None;
        return args.Count == 1 ? DemoRequestKind.Demo : DemoRequestKind.Invalid;
    }

    /// <summary>True for the demo window's title, so a normal RDCM never brings a demo window forward instead of its own.</summary>
    public static bool IsDemoWindowTitle(string? title) =>
        string.Equals(title, WindowTitle, StringComparison.Ordinal) || string.Equals(title, FormerWindowTitle, StringComparison.Ordinal);

    /// <summary>Starred in the seeded preferences.</summary>
    public static IReadOnlyList<Guid> FavoriteIds { get; } =
    [
        Guid.Parse("5ee52fa7-7797-4c02-8709-053bdf7cf77e"),
        Guid.Parse("be66c2bc-5d24-48da-8fae-1a021d2a46a8"),
        Guid.Parse("87de4387-0070-47ac-9705-9fd8c972517e")
    ];

    /// <summary>
    /// Eight fictional connections with hosts under <c>rdplex.example</c>: the screenshot data set of 1.x, kept as it was
    /// apart from the domain. The README screenshots now use the larger set in docs/screenshots/demo-profiles.json.
    /// </summary>
    public static List<ConnectionProfile> Profiles() =>
    [
        Profile("5ee52fa7-7797-4c02-8709-053bdf7cf77e", "Developer Workstation", "dev-01", "Development", "Local development and debugging."),
        Profile("3f2c5a83-360f-4129-be0a-30bb77c492f0", "Build Agent", "build-01", "Development", "Continuous integration build agent."),
        Profile("87de4387-0070-47ac-9705-9fd8c972517e", "Web Server 01", "web-01", "Production", "Production web front end."),
        Profile("87777d35-b7cf-4ffc-a521-79768d29afea", "Web Server 02", "web-02", "Production", "Production web front end, secondary node."),
        Profile("be66c2bc-5d24-48da-8fae-1a021d2a46a8", "Database Server", "db-01", "Production", "Production database administration."),
        Profile("1a947035-005d-4d9b-ba5b-b93dfe7e6a10", "Application Server", "app-01", "Production", "Business application services."),
        Profile("e7299434-cd66-4c5b-80cc-72eb6185db80", "Staging Web", "stg-web", "Staging", "Pre-release acceptance testing."),
        Profile("8575f908-9a3b-4363-9f8b-9f8ceb3c208a", "Staging Database", "stg-db", "Staging", "Test data and schema validation.")
    ];

    private static ConnectionProfile Profile(string id, string name, string host, string group, string notes) => new()
    {
        Id = Guid.Parse(id),
        Name = name,
        Host = $"{host}.rdplex.example",
        Port = 3389,
        Username = @"EXAMPLE\demo.admin",
        Group = group,
        Environment = group,
        Notes = $"{notes} Fictional demo connection."
    };

    internal static void ValidateTemporaryRoot(string temporaryRoot, string dataFolder)
    {
        if (!Path.IsPathFullyQualified(temporaryRoot) || !Path.IsPathFullyQualified(dataFolder) ||
            Path.GetFullPath(temporaryRoot).StartsWith(@"\\", StringComparison.Ordinal) ||
            IsWithinFolder(temporaryRoot, dataFolder))
            throw new IOException("The temporary location cannot be used for an isolated demo.");
    }

    /// <summary>Path comparison only; nothing on disk is touched.</summary>
    internal static bool IsWithinFolder(string path, string folder)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(fullPath, fullFolder, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = fullFolder.EndsWith(Path.DirectorySeparatorChar) ? fullFolder : fullFolder + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Demo recovery never delegates to DNS, TCP or a live reconnect target.</summary>
internal sealed class DemoReachabilityProbe : IReachabilityProbe
{
    internal static readonly DemoReachabilityProbe Instance = new();

    private DemoReachabilityProbe() { }

    public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested)
            return Task.FromCanceled<ReachabilityResult>(cancellation);
        return Task.FromResult(new ReachabilityResult(NameCheck.NotFound, PortCheck.NotChecked));
    }
}

/// <summary>
/// One demo run's temporary folder (<c>%TEMP%\RDCM-Demo-&lt;random&gt;</c>), seeded with <see cref="DemoMode.Profiles"/>.
/// Every store, recovery point and log the demo window uses lives in it. Disposing removes it (best effort); a folder left
/// by a crash stays in %TEMP% and may retain edits made during the demo.
/// </summary>
public sealed class DemoWorkspace : IDisposable
{
    private bool _disposed;

    private DemoWorkspace(string directory)
    {
        DirectoryPath = directory;
    }

    public string DirectoryPath { get; }
    public string ProfilesPath => Path.Combine(DirectoryPath, "connections.json");
    public string SettingsPath => Path.Combine(DirectoryPath, "settings.json");

    /// <summary>The single-instance name, from the demo folder: a demo runs beside a normal RDCM and never hands off to it.</summary>
    public string InstanceName => SingleInstanceGuard.NameFor(DirectoryPath);

    /// <summary>False until the folder has been removed by <see cref="Dispose"/>.</summary>
    public bool Removed { get; private set; }

    /// <summary>Creates a new, empty folder under %TEMP% and seeds it. Throws IOException or UnauthorizedAccessException.</summary>
    public static DemoWorkspace Create()
    {
        var ownData = DataLocation.Folder;
        if (!Path.IsPathFullyQualified(ownData))
            throw new IOException("The application data location could not be determined.");
        return Create(ownData);
    }

    // Only compare this path. Do not open or initialise the ordinary workspace.
    internal static DemoWorkspace Create(string ownDataFolder)
    {
        DemoMode.ValidateTemporaryRoot(Path.GetTempPath(), ownDataFolder);
        var directory = Directory.CreateTempSubdirectory(DemoMode.FolderPrefix).FullName;
        var workspace = new DemoWorkspace(directory);
        try
        {
            if (DemoMode.IsWithinFolder(directory, ownDataFolder) || DemoMode.IsWithinFolder(ownDataFolder, directory))
                throw new IOException("The temporary folder overlaps RDPlex's data folder, so the demo can't be isolated.");
            var store = new ProfileStore(workspace.ProfilesPath, preserveUpgradeCheckpoint: false);
            store.Load();
            store.Save(DemoMode.Profiles());
            new AppSettingsStore(workspace.SettingsPath).Save(new AppSettings { FavoriteProfileIds = [.. DemoMode.FavoriteIds] });
            return workspace;
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    /// <summary>The demo's main window: demo stores only, the "Demo" title, and no taskbar jump list.</summary>
    public MainWindow OpenWindow() =>
        new(new ProfileStore(ProfilesPath, preserveUpgradeCheckpoint: false), new AppSettingsStore(SettingsPath))
        {
            Title = DemoMode.WindowTitle,
            IsDemo = true,
            ReachabilityProbe = DemoReachabilityProbe.Instance
        };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // Only a folder this class created: directly under %TEMP% and named with the demo prefix.
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(DirectoryPath));
        if (parent is null || !Path.GetFileName(DirectoryPath).StartsWith(DemoMode.FolderPrefix, StringComparison.Ordinal) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), StringComparison.OrdinalIgnoreCase))
        {
            System.Diagnostics.Trace.TraceWarning("The demo folder wasn't removed because it isn't a demo folder under the temporary folder.");
            return;
        }
        try
        {
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
            Removed = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("The temporary demo folder could not be removed ({0}).", exception.GetType().Name);
        }
    }
}
