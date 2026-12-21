using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RDCM;

public enum DataMigrationOutcome
{
    /// <summary>The Store folder exists already; it is never merged with or replaced by the installer folder.</summary>
    AlreadyPresent,
    /// <summary>The installer folder is missing or holds no files, so the Store folder is created by the first save.</summary>
    NothingToCopy,
    Copied,
    /// <summary>Nothing was created; the installer folder is unchanged and the next start tries again.</summary>
    Failed
}

public sealed record DataMigrationResult(DataMigrationOutcome Outcome, int FileCount, string? Error);

/// <summary>
/// TD-12: where RDCM keeps its workspace (profiles, preferences, templates, saved views, recovery points, kept-aside
/// files and the diagnostic log). The installer and ZIP builds use %LOCALAPPDATA%\RDCM, as every version has. The
/// Microsoft Store package uses %USERPROFILE%\.rdcm: Windows redirects the new files a packaged app creates under AppData
/// into a private per-package folder, which the installer build can't see and which is deleted with the package.
/// Outside AppData a packaged app writes to the real folder, so its data survives an uninstall and a reinstall.
/// </summary>
public static class DataLocation
{
    public const string MigrationNoteName = "copied-from-installer-version.txt";
    internal const string StagingSuffix = ".copying";
    private const string InstallerFolderName = "RDCM";
    private const string PackagedFolderName = ".rdcm";
    private const int ErrorInsufficientBuffer = 122;
    internal const string PackageManifestName = "AppxManifest.xml";

    private static readonly Lazy<bool> Packaged = new(() => HasPackageIdentity() || IsPackageLayout(AppContext.BaseDirectory));

    /// <summary>
    /// True for the Microsoft Store build: this process has package identity, or runs from a package layout (an
    /// AppxManifest.xml beside the executable, which the installer and ZIP never ship), so a start that somehow lacks
    /// identity still finds the Store folder.
    /// </summary>
    public static bool IsPackaged => Packaged.Value;

    internal static bool IsPackageLayout(string baseDirectory) => File.Exists(Path.Combine(baseDirectory, PackageManifestName));

    /// <summary>This process's workspace folder.</summary>
    public static string Folder => FolderFor(IsPackaged);

    /// <summary>This process's workspace folder as the user guide writes it.</summary>
    public static string DisplayFolder => IsPackaged ? @"%USERPROFILE%\.rdcm" : @"%LOCALAPPDATA%\RDCM";

    /// <summary>The folder the installer and ZIP builds use.</summary>
    public static string InstallerFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstallerFolderName);

    internal static string FolderFor(bool packaged) => packaged
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), PackagedFolderName)
        : InstallerFolder;

    public static string CopyFailedMessage =>
        @"RDPlex couldn't copy your connections and settings from %LOCALAPPDATA%\RDCM, the folder the installer version of RDPlex uses, " +
        @"into %USERPROFILE%\.rdcm, the folder this version uses. Nothing was changed in either folder. " +
        "Close any other RDPlex or RDCM window, then start RDPlex again to retry. If it keeps failing, the details name the file " +
        "that couldn't be copied: close any program that has it open, or, unless it is connections.json or settings.json, " +
        @"move it out of %LOCALAPPDATA%\RDCM.";

    /// <summary>
    /// The Store package's first start: copies the installer build's folder, complete and unchanged, into the Store folder.
    /// The copy is staged beside the target, every file is written through to the disk and compared with its source, and
    /// the source is listed again. Only then is the staged folder renamed into place, so the Store folder either holds the
    /// whole copy or doesn't exist. The source is only read. Nothing is copied when the Store folder exists already or the
    /// source holds no files, and nothing while an installer or ZIP RDCM has the source open.
    /// </summary>
    public static DataMigrationResult CopyInstallerData(string source, string target, string version, DateTimeOffset now)
    {
        if (Directory.Exists(target) || File.Exists(target)) return new(DataMigrationOutcome.AlreadyPresent, 0, null);
        var staging = target + StagingSuffix;
        var current = "";
        try
        {
            // The SearchOption overloads include hidden and system files, which recovery files may carry.
            if (!Directory.Exists(source) || !Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Any())
                return new(DataMigrationOutcome.NothingToCopy, 0, null);
            if (InstallerBuildRunning(source)) return new(DataMigrationOutcome.Failed, 0, InstallerRunningError);
            if (Directory.Exists(staging)) DeleteFolder(staging);
            Directory.CreateDirectory(staging);
            foreach (var folder in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                current = Path.GetRelativePath(source, folder);
                // A link could lead outside the folder or back into it; RDCM never creates one.
                if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("The folder is a link.");
                Directory.CreateDirectory(Path.Combine(staging, current));
            }
            var copied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                current = Path.GetRelativePath(source, file);
                var copy = Path.Combine(staging, current);
                CopyThrough(file, copy);
                if (!SameContent(file, copy)) throw new IOException("The copy doesn't match the original.");
                copied.Add(current);
            }
            current = "";
            var listed = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(source, file));
            if (!copied.SetEquals(listed)) throw new IOException("Files were added to or removed from the folder during the copy.");
            if (InstallerBuildRunning(source))
            {
                TryDeleteFolder(staging);
                return new(DataMigrationOutcome.Failed, 0, InstallerRunningError);
            }
            var count = copied.Count;
            File.WriteAllText(Path.Combine(staging, MigrationNoteName),
                $"RDPlex {version} copied these files on {now.UtcDateTime:yyyy-MM-dd HH:mm} UTC from %LOCALAPPDATA%\\RDCM, the folder the " +
                "installer (MSI) and ZIP versions of RDPlex (formerly RDCM) use. That folder was only read and is unchanged. From now on the Microsoft " +
                "Store version keeps its data here, and the two folders are separate." + Environment.NewLine);
            Directory.Move(staging, target);
            AppLog.Information($"Copied {count} files from the installer version's data folder into the Store version's folder.");
            return new(DataMigrationOutcome.Copied, count, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("The installer version's data folder couldn't be copied; nothing was changed.", exception);
            TryDeleteFolder(staging);
            // Not the exception's message, which quotes full paths with the account name (as FatalErrorHandler avoids).
            var where = current.Length > 0 ? $" ({current})" : "";
            return new(DataMigrationOutcome.Failed, 0, $"{exception.GetType().Name} 0x{exception.HResult:X8}{where}");
        }
    }

    private const string InstallerRunningError = "The installer or ZIP version of RDPlex or RDCM is running.";

    // That RDCM could save while the copy runs; its single-instance name is derived from the folder it uses. An elevated
    // one refuses access to its mutex, which still means it runs.
    private static bool InstallerBuildRunning(string source)
    {
        try
        {
            if (!Mutex.TryOpenExisting(SingleInstanceGuard.NameFor(source), out var running)) return false;
            running.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    // File.Copy keeps the content, attributes, encryption and last-write time; the copy is then flushed to the disk
    // before the folder is renamed, so a crash can't leave a complete-looking Store folder with torn files. Opening it
    // to flush writes nothing, so the last-write time stays the original's.
    private static void CopyThrough(string file, string copy)
    {
        File.Copy(file, copy);
        var attributes = File.GetAttributes(copy);
        var readOnly = attributes.HasFlag(FileAttributes.ReadOnly);
        if (readOnly) File.SetAttributes(copy, attributes & ~FileAttributes.ReadOnly);
        using (var output = new FileStream(copy, FileMode.Open, FileAccess.Write, FileShare.None)) output.Flush(flushToDisk: true);
        if (readOnly) File.SetAttributes(copy, attributes);
    }

    private static bool SameContent(string first, string second)
    {
        using var a = File.OpenRead(first);
        using var b = File.OpenRead(second);
        return a.Length == b.Length && SHA256.HashData(a).AsSpan().SequenceEqual(SHA256.HashData(b));
    }

    // Copied files keep their attributes, and a read-only one would stop the delete.
    private static void DeleteFolder(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    private static void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder)) DeleteFolder(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("A partial copy couldn't be removed; the next start replaces it.", exception);
        }
    }

    // With no buffer, a packaged process gets ERROR_INSUFFICIENT_BUFFER and any other gets APPMODEL_ERROR_NO_PACKAGE.
    private static bool HasPackageIdentity()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, IntPtr.Zero) == ErrorInsufficientBuffer;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
