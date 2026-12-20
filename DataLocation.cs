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
    private const int AppModelErrorNoPackage = 15700;

    private static readonly Lazy<bool> Packaged = new(DetectPackage);

    /// <summary>True when this process runs with package identity, that is, from the Microsoft Store package.</summary>
    public static bool IsPackaged => Packaged.Value;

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
        @"RDCM couldn't copy your connections and settings from %LOCALAPPDATA%\RDCM, the folder the installer version of RDCM uses, " +
        @"into %USERPROFILE%\.rdcm, the folder this version uses. Nothing was changed in either folder. " +
        "Close any other RDCM window, then start RDCM again to retry.";

    /// <summary>
    /// The Store package's first start: copies the installer build's folder, complete and unchanged, into the Store folder.
    /// The copy is staged beside the target and every file is compared with its source. Only then is the staged folder
    /// renamed into place, so the Store folder either holds the whole copy or doesn't exist. The source is only read.
    /// Nothing is copied when the Store folder exists already or the source holds no files.
    /// </summary>
    public static DataMigrationResult CopyInstallerData(string source, string target, string version, DateTimeOffset now)
    {
        if (Directory.Exists(target) || File.Exists(target)) return new(DataMigrationOutcome.AlreadyPresent, 0, null);
        var staging = target + StagingSuffix;
        try
        {
            // The SearchOption overloads include hidden and system files, which recovery files may carry.
            if (!Directory.Exists(source) || !Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Any())
                return new(DataMigrationOutcome.NothingToCopy, 0, null);
            if (Directory.Exists(staging)) DeleteFolder(staging);
            Directory.CreateDirectory(staging);
            foreach (var folder in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(staging, Path.GetRelativePath(source, folder)));
            var count = 0;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var copy = Path.Combine(staging, relative);
                File.Copy(file, copy);
                if (!SameContent(file, copy)) throw new IOException($"The copy of {relative} doesn't match the original.");
                count++;
            }
            File.WriteAllText(Path.Combine(staging, MigrationNoteName),
                $"RDCM {version} copied these files on {now.UtcDateTime:yyyy-MM-dd HH:mm} UTC from %LOCALAPPDATA%\\RDCM, the folder the " +
                "installer (MSI) and ZIP versions of RDCM use. That folder was only read and is unchanged. From now on the Microsoft " +
                "Store version keeps its data here, and the two folders are separate." + Environment.NewLine);
            Directory.Move(staging, target);
            AppLog.Information($"Copied {count} files from the installer version's data folder into the Store version's folder.");
            return new(DataMigrationOutcome.Copied, count, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("The installer version's data folder couldn't be copied; nothing was changed.", exception);
            TryDeleteFolder(staging);
            return new(DataMigrationOutcome.Failed, 0, $"{exception.GetType().Name}: {exception.Message}");
        }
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

    private static bool DetectPackage()
    {
        uint length = 0;
        return GetCurrentPackageFullName(ref length, IntPtr.Zero) != AppModelErrorNoPackage;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, IntPtr packageFullName);
}
