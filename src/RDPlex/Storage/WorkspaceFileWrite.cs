using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RDCM;

/// <summary>Where a backup rotation has got to. Checks use it to change files between steps.</summary>
internal enum BackupRotationStep { Replaced, MovedAside, Installing }

/// <summary>How an ordinary save rotates the previous primary into the backup name. The file found at the backup name is
/// moved to a private name first and read there, so its actual bytes decide what happens to it: data this version doesn't
/// recognise is kept under <see cref="KeptName"/>; anything else is removed, as a rotation always replaced it.</summary>
internal sealed record BackupRotation(string Backup, Func<byte[], bool> HoldsNewerData, Func<string> KeptName,
    Action<BackupRotationStep>? Step = null)
{
    /// <summary>Where a displaced backup with unrecognised data was kept, or null.</summary>
    public string? Kept { get; set; }
    public bool Installed { get; set; }
    /// <summary>True once <see cref="WorkspaceFileWrite.ProtectBackup"/> has run: this save removes what the backup is judged
    /// against, so a backup holding newer data must be kept, never put back, even if the rotation fails.</summary>
    public bool ProtectedBeforeCommit { get; set; }
}

/// <summary>Coordinates writes to one workspace file and pins the validated file against in-place writes.</summary>
internal static class WorkspaceFileWrite
{
    private const FileShare ReplaceShare = FileShare.Read | FileShare.Delete;
    private const int FileIdInfo = 18;
    private const uint FileReadAttributes = 0x80;
    private const uint BackupSemantics = 0x02000000;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    public static T Locked<T>(string path, Func<T> action)
    {
        var key = Revision(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
        using var mutex = new Mutex(false, $@"Global\RDCM.WorkspaceWrite.{key[..32]}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMilliseconds(500)))
                throw new IOException("Another RDPlex window is saving this file.");
        }
        catch (AbandonedMutexException)
        {
            // Windows transferred ownership. The next write still verifies the source.
        }
        try { return action(); }
        finally { mutex.ReleaseMutex(); }
    }

    public static FileStream? OpenIfPresent(string path, FileShare share = FileShare.Read)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, share); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static string? ReadRevision(string path)
    {
        using var file = OpenIfPresent(path);
        return Revision(file);
    }

    public static string Revision(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static void WriteDurably(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Flush(file, bytes);
    }

    // Stage only after checking the expected revision. On a sharing retry recheck the source
    // before reusing the staging file. Name replacement by noncooperating editors still has
    // a small window after the last identity check because Windows replaces a path, not an ID.
    // beforeReplace runs on every attempt, after the checks and just before an existing file is replaced.
    // With a rotation, nothing at the backup name is ever overwritten: see BackupRotation.
    public static string Commit(string path, string? expected, Func<Exception> conflict, Func<byte[]> serialize,
        string? replaceBackup = null, string? checkedFile = null, string? checkedRevision = null,
        Action? beforeStaging = null, Action<FileStream>? beforeFlush = null, Action? beforeReplace = null,
        BackupRotation? rotation = null)
    {
        if (rotation is not null && replaceBackup is not null)
            throw new ArgumentException("A save either keeps the previous file under its own name or rotates it into the backup.");
        var staging = path + $".{Guid.NewGuid():N}.tmp";
        var temporaryPrevious = staging + ".previous";
        var ownsStaging = false;
        var replaced = false;
        string? writtenRevision = null;
        try
        {
            TransientFileRetry.Run(() =>
            {
                using var current = OpenIfPresent(path, ReplaceShare);
                if (Revision(current) != expected)
                    throw conflict();
                using var requiredCopy = checkedFile is null ? null : OpenIfPresent(checkedFile);
                if (checkedFile is not null && (requiredCopy is null || Revision(requiredCopy) != checkedRevision))
                    throw conflict();

                if (writtenRevision is null)
                {
                    beforeStaging?.Invoke();
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                    var bytes = serialize();
                    try
                    {
                        using var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        ownsStaging = true;
                        Flush(file, bytes, beforeFlush);
                    }
                    catch
                    {
                        if (ownsStaging) TransientFileRetry.TryDelete(staging);
                        throw;
                    }
                    writtenRevision = Revision(bytes);
                }

                using var named = OpenIfPresent(path, ReplaceShare);
                if (!SameFile(current, named))
                    throw conflict();
                if (current is null)
                    File.Move(staging, path);
                else
                {
                    beforeReplace?.Invoke();
                    // Refuse a locked backup before committing, but keep its name available until the primary is safe.
                    using var access = rotation is null ? null : CheckRotationAccess(rotation.Backup);
                    try
                    {
                        // Keep the previous primary in the caller's copy, or under a private name until it takes the backup name.
                        File.Replace(staging, path, replaceBackup ?? temporaryPrevious);
                    }
                    catch when (rotation is not null)
                    {
                        RestorePrimary(path, temporaryPrevious);
                        throw;
                    }
                    replaced = true;
                }
                ownsStaging = false;
            });
            if (rotation is not null && replaced)
                Settle(temporaryPrevious, rotation);
            else
                TransientFileRetry.TryDelete(temporaryPrevious);
            return writtenRevision!;
        }
        finally { if (ownsStaging) TransientFileRetry.TryDelete(staging); }
    }

    private static SafeFileHandle? CheckRotationAccess(string backup)
    {
        const uint deleteAccess = 0x10000;
        var handle = CreateFile(backup, deleteAccess, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if (error is ErrorFileNotFound or ErrorPathNotFound) return null;
        throw new IOException("The backup cannot be rotated.", new Win32Exception(error));
    }

    /// <summary>Runs before a save whose result would stop <see cref="BackupRotation.HoldsNewerData"/> recognising the backup,
    /// for example a reopened store after a failed rotation. The backup is moved to a private name and read there; newer data
    /// is kept under <see cref="BackupRotation.KeptName"/> before anything is committed, anything else goes back. Throws, with
    /// the backup back under its name where possible, when that can't be done, so the save fails closed.</summary>
    public static void ProtectBackup(BackupRotation rotation)
    {
        rotation.ProtectedBeforeCommit = true;
        var aside = MoveAside(rotation.Backup);
        if (aside is null) return;
        try
        {
            bool newer;
            using (var file = new FileStream(aside, FileMode.Open, FileAccess.Read, ReplaceShare))
                newer = rotation.HoldsNewerData(ReadBackup(file));
            var destination = newer ? rotation.KeptName() : rotation.Backup;
            File.Move(aside, destination);
            if (!newer) return;
            rotation.Kept = destination;
            AppLog.Information($"A backup with details the save would no longer match was kept as {Path.GetFileName(destination)} before saving.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (File.Exists(aside))
            {
                try { File.Move(aside, rotation.Backup); }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                {
                    rotation.Kept = null;
                    Keep(aside, rotation, removeRecognised: false, reportable: true);
                }
            }
            throw;
        }
    }

    /// <summary>After a save failed before replacing the primary, puts a backup kept by <see cref="ProtectBackup"/> back under
    /// its name, never over another file, but only while the primary is provably the revision the backup was judged against:
    /// its actual bytes match <paramref name="expectedPrimary"/>, and it stays open without write or delete sharing until the
    /// move is done, so no other writer can change it meanwhile. If the primary changed, or that can't be established, the
    /// backup stays where it was kept, because the changed primary may no longer let a later save recognise it. Returns false
    /// when the backup stays kept (see <see cref="BackupRotation.Kept"/>).</summary>
    public static bool ReturnProtectedBackup(BackupRotation rotation, string primary, string? expectedPrimary)
    {
        if (!rotation.ProtectedBeforeCommit || rotation.Kept is not { } kept) return true;
        try
        {
            using var pinned = new FileStream(primary, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (expectedPrimary is null || Revision(pinned) != expectedPrimary)
            {
                AppLog.Information($"The connections changed during a failed save, so the previous backup stays as {Path.GetFileName(kept)}.");
                return false;
            }
            File.Move(kept, rotation.Backup);
            rotation.Kept = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning($"After a failed save the previous backup stays as {Path.GetFileName(kept)}.", exception);
            return false;
        }
    }

    private static string? MoveAside(string backup)
    {
        var aside = $"{backup}.{Guid.NewGuid():N}.displaced";
        try
        {
            File.Move(backup, aside);
            return aside;
        }
        catch (FileNotFoundException) { return null; }
    }

    // A failed replacement puts things back without overwriting anything another writer created meanwhile.
    private static void RestorePrimary(string path, string previous)
    {
        try
        {
            // Windows can move the primary aside and then fail to move the new file in; the primary goes back first.
            if (File.Exists(previous) && !File.Exists(path)) File.Move(previous, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning($"After a failed save the previous file was left as {Path.GetFileName(previous)}.", exception);
        }
    }

    // After the replacement the previous primary takes the backup name with a move that never overwrites. A backup
    // created after the move aside is moved aside and inspected in turn. The primary has already been saved, so a
    // rotation that can't finish leaves both files under their names and is only logged.
    // The reported file is the backup this save displaced, or the one ProtectBackup kept before it; a newer file written
    // by someone else during the rotation is kept too but reported only when nothing else is.
    private static void Settle(string previous, BackupRotation rotation)
    {
        string? displaced = null;
        try
        {
            rotation.Step?.Invoke(BackupRotationStep.Replaced);
            displaced = MoveAside(rotation.Backup);
            rotation.Step?.Invoke(BackupRotationStep.MovedAside);
            for (var attempt = 1; ; attempt++)
            {
                if (MoveAside(rotation.Backup) is { } intervening) Keep(intervening, rotation, removeRecognised: false, reportable: false);
                try
                {
                    rotation.Step?.Invoke(BackupRotationStep.Installing);
                    TransientFileRetry.Run(() => File.Move(previous, rotation.Backup));
                    rotation.Installed = true;
                    break;
                }
                catch (IOException) when (attempt < 3 && File.Exists(rotation.Backup)) { }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppLog.Warning($"The backup couldn't be rotated. The previous file was left as {Path.GetFileName(previous)}.", exception);
        }
        if (displaced is null) return;
        // Putting a backup with newer data back is safe only while the primary still lets the next save recognise it.
        if (!rotation.Installed && !(rotation.ProtectedBeforeCommit && HoldsNewerData(displaced, rotation)))
        {
            try { File.Move(displaced, rotation.Backup); return; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warning("The previous backup could not be restored to its original name.", exception);
            }
        }
        Keep(displaced, rotation, removeRecognised: rotation.Installed, reportable: !rotation.ProtectedBeforeCommit);
    }

    private static bool HoldsNewerData(string displaced, BackupRotation rotation)
    {
        try
        {
            using var file = new FileStream(displaced, FileMode.Open, FileAccess.Read, ReplaceShare);
            return rotation.HoldsNewerData(ReadBackup(file));
        }
        // Unreadable now: keep it rather than risk putting it where the next save could replace it.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return true; }
    }

    // Reads the displaced file's own bytes. Unrecognised data is kept under its own name; anything else is removed
    // when asked, as the rotation would have replaced it. A reportable file replaces the one already reported.
    private static void Keep(string displaced, BackupRotation rotation, bool removeRecognised, bool reportable)
    {
        try
        {
            using var file = new FileStream(displaced, FileMode.Open, FileAccess.Read, ReplaceShare);
            var newer = rotation.HoldsNewerData(ReadBackup(file));
            var report = newer && (reportable || rotation.Kept is null);
            if (!removeRecognised || newer)
            {
                if (report) rotation.Kept = displaced;
                var kept = rotation.KeptName();
                File.Move(displaced, kept);
                if (report) rotation.Kept = kept;
                AppLog.Information($"A displaced backup was kept as {Path.GetFileName(kept)}.");
            }
            else if (removeRecognised)
                File.Delete(displaced);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning($"A displaced backup was left as {Path.GetFileName(displaced)}.", exception);
        }
    }

    private static byte[] ReadBackup(FileStream file)
    {
        if (file.Length > int.MaxValue) throw new IOException("The displaced backup is too large to inspect.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static void Flush(FileStream file, byte[] bytes, Action<FileStream>? beforeFlush = null)
    {
        file.Write(bytes);
        beforeFlush?.Invoke(file);
        file.Flush(flushToDisk: true);
    }

    private static string? Revision(FileStream? file) =>
        file is null ? null : Convert.ToHexString(SHA256.HashData(file));

    private static bool SameFile(FileStream? left, FileStream? right) =>
        left is null || right is null ? left is null && right is null :
            Identity(left.SafeFileHandle).Equals(Identity(right.SafeFileHandle));

    /// <summary>True when both paths reach the same existing file, for example through a junction, a link or a short name.
    /// A file that can't be opened or identified (such as one on a file system without file IDs) is treated as different.</summary>
    public static bool SameExistingFile(string left, string right)
    {
        using var first = OpenForIdentity(left);
        if (first is null || TryIdentity(first) is not { } identity) return false;
        using var second = OpenForIdentity(right);
        return second is not null && TryIdentity(second) == identity;
    }

    /// <summary>True when writing to <paramref name="destination"/> could replace RDCM's own data, by any path that reaches it:
    /// a store file, or any file beside it whose name starts with that store's name (its backup and the retained, damaged and
    /// displaced copies), or a file in the recovery folder (recovery points and checkpoints). Fails closed: an existing
    /// destination whose identity can't be read, or any existing destination while a protected file can't be identified,
    /// is treated as protected. New files elsewhere, and unrelated existing files, are allowed.</summary>
    public static bool IsProtectedDestination(string destination, IReadOnlyCollection<string> storeFiles, string recoveryDirectory)
    {
        try
        {
            var target = Path.GetFullPath(destination);
            var name = Path.GetFileName(target);
            var folder = Path.GetDirectoryName(target);
            var recovery = Path.TrimEndingDirectorySeparator(Path.GetFullPath(recoveryDirectory));
            if (folder is null || name.Length == 0) return true;
            if (target.StartsWith(recovery + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;

            var stores = storeFiles.Select(file => Path.GetFullPath(file)).ToArray();
            var folderPresence = Identify(folder, out var folderIdentity);
            foreach (var store in stores)
            {
                if (!name.StartsWith(Path.GetFileName(store), StringComparison.OrdinalIgnoreCase)) continue;
                var storeFolder = Path.GetDirectoryName(store)!;
                // The same folder by name, or by identity through a short name, a \\?\ path, a junction or a mapped path.
                if (string.Equals(Path.TrimEndingDirectorySeparator(storeFolder), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase) ||
                    folderPresence == Presence.Unidentified ||
                    folderPresence == Presence.Identified && Identify(storeFolder, out var storeFolderIdentity) == Presence.Identified &&
                    storeFolderIdentity.Equals(folderIdentity))
                    return true;
            }

            // A nonexistent destination can still be inside recovery via a junction or an extended path.
            if (folderPresence == Presence.Unidentified) return true;
            if (folderPresence == Presence.Identified && Directory.Exists(recovery))
            {
                // Resolve the destination itself. A locked, unrelated recovery subfolder should not prevent a new export.
                var resolved = FinalDirectory(folder);
                var protectedRoot = FinalDirectory(recovery);
                if (resolved is null || protectedRoot is null ||
                    resolved.StartsWith(protectedRoot, StringComparison.OrdinalIgnoreCase)) return true;
            }
            var presence = Identify(target, out var identity);
            if (presence == Presence.Missing) return false;
            if (presence == Presence.Unidentified) return true;
            foreach (var file in ProtectedFiles(stores, recovery))
            {
                var state = Identify(file, out var protectedIdentity);
                if (state == Presence.Unidentified || state == Presence.Identified && protectedIdentity.Equals(identity)) return true;
            }
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    private static IEnumerable<string> ProtectedFiles(string[] stores, string recovery)
    {
        foreach (var store in stores)
        {
            var storeName = Path.GetFileName(store);
            foreach (var file in FilesIn(Path.GetDirectoryName(store)!, storeName + "*", SearchOption.TopDirectoryOnly))
            {
                if (Path.GetFileName(file).StartsWith(storeName, StringComparison.OrdinalIgnoreCase)) yield return file;
            }
        }
        foreach (var file in FilesIn(recovery, "*", SearchOption.AllDirectories)) yield return file;
    }

    private static string[] FilesIn(string folder, string pattern, SearchOption option)
    {
        try { return Directory.GetFiles(folder, pattern, option); }
        catch (DirectoryNotFoundException) { return []; }
    }

    private static string? FinalDirectory(string path)
    {
        using var handle = CreateFile(path, FileReadAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var buffer = new StringBuilder(32768);
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        return length == 0 || length >= buffer.Capacity ? null :
            Path.TrimEndingDirectorySeparator(buffer.ToString()) + Path.DirectorySeparatorChar;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder buffer, uint size, uint flags);

    private enum Presence { Missing, Identified, Unidentified }

    // Opens with attribute access only, so a file whose contents can't be read can still be identified.
    private static Presence Identify(string path, out FileIdentity identity)
    {
        identity = default;
        using var handle = CreateFile(path, FileReadAttributes, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            return Marshal.GetLastPInvokeError() is ErrorFileNotFound or ErrorPathNotFound ? Presence.Missing : Presence.Unidentified;
        if (TryIdentity(handle) is { } id)
        {
            identity = id;
            return Presence.Identified;
        }
        // File systems without 128-bit IDs (such as FAT) still report a volume serial and a file index.
        if (GetFileInformationByHandle(handle, out var information))
        {
            identity = new(information.VolumeSerialNumber, ((ulong)information.FileIndexHigh << 32) | information.FileIndexLow, ulong.MaxValue);
            return Presence.Identified;
        }
        return Presence.Unidentified;
    }

    private static SafeFileHandle? OpenForIdentity(string path)
    {
        try { return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }

    private static FileIdentity Identity(SafeFileHandle handle) =>
        TryIdentity(handle) ?? throw new IOException("The workspace file identity could not be verified.",
            new Win32Exception(Marshal.GetLastPInvokeError()));

    private static FileIdentity? TryIdentity(SafeFileHandle handle) =>
        GetFileInformationByHandleEx(handle, FileIdInfo, out var identity, (uint)Marshal.SizeOf<FileIdentity>()) ? identity : null;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdentity(ulong Volume, ulong IdLow, ulong IdHigh);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ByHandleFileInformation(uint FileAttributes,
        uint CreationTimeLow, uint CreationTimeHigh, uint LastAccessTimeLow, uint LastAccessTimeHigh, uint LastWriteTimeLow, uint LastWriteTimeHigh,
        uint VolumeSerialNumber, uint FileSizeHigh, uint FileSizeLow, uint NumberOfLinks, uint FileIndexHigh, uint FileIndexLow);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out FileIdentity information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);
}
