using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RDCM;

/// <summary>Pins existing path components against replacement and takes no action through a reparse point.</summary>
internal sealed class WorkspaceBackupDirectory : IDisposable
{
    private const uint ListDirectory = 0x01;
    private const uint ReadAccess = 0x80000000;
    private const uint WriteAccess = 0x40000000;
    private const uint DeleteAccess = 0x10000;
    private const uint OpenExisting = 3;
    private const uint CreateNew = 1;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private readonly List<SafeFileHandle> _directories = [];
    private readonly string? _missingDirectory;

    public string FilePath { get; }
    public string PinnedDirectory { get; }

    public WorkspaceBackupDirectory(string path, bool allowMissingDirectory = false)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/') || path.AsSpan(2).Contains(':'))
            throw LocalPath();
        FilePath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(FilePath)!;
        PinnedDirectory = root;
        // Check the kernel device mapping before probing the drive. SUBST and mapped drives can
        // redirect a path even when there are no reparse points below the drive root.
        var device = new StringBuilder(512);
        if (QueryDosDevice(root[..2], device, (uint)device.Capacity) == 0 ||
            !device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw LocalPath();
        // Windows can interpret these names independently of the filesystem directory.
        var components = FilePath[root.Length..].Split('\\');
        if (components.Any(component => component.Length == 0 || component.EndsWith('.') || component.EndsWith(' ') ||
                                       Path.GetInvalidFileNameChars().Any(component.Contains) || IsDeviceName(component)))
            throw LocalPath();
        try
        {
            var directory = root;
            foreach (var component in components.SkipLast(1))
            {
                directory = Path.Combine(directory, component);
                var handle = OpenFile(directory, ListDirectory, FileShare.Read, IntPtr.Zero, OpenExisting,
                    OpenReparsePoint | BackupSemantics, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var error = Marshal.GetLastPInvokeError();
                    handle.Dispose();
                    if (allowMissingDirectory && error is 2 or 3)
                    {
                        _missingDirectory = directory;
                        break;
                    }
                    throw IoError(error);
                }
                _directories.Add(handle);
                var attributes = GetAttributes(handle);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                    throw LocalPath();
                PinnedDirectory = directory;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var handle in _directories) handle.Dispose();
    }

    public FileStream? OpenWorkspaceSource(string suffix = "") =>
        _missingDirectory is null ? OpenSource(FilePath + suffix) : null;

    public void ConfirmMissingDirectory()
    {
        if (_missingDirectory is null) return;
        using var handle = OpenFile(_missingDirectory, ListDirectory, FileShare.Read, IntPtr.Zero, OpenExisting,
            OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        if (!handle.IsInvalid || Marshal.GetLastPInvokeError() is not (2 or 3))
            throw WorkspaceBackupCapture.SourceChanged();
    }

    public static FileStream? OpenSource(string path)
    {
        var handle = OpenFile(path, ReadAccess, FileShare.Read, IntPtr.Zero, OpenExisting, OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error is 2 or 3) return null;
            throw IoError(error);
        }
        try
        {
            if ((GetAttributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                GetFileType(handle) != 1)
                throw LocalPath();
            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static SafeFileHandle CreateTemporary(string path)
    {
        var handle = OpenFile(path, WriteAccess | DeleteAccess, FileShare.Read, IntPtr.Zero, CreateNew,
            OpenReparsePoint | (uint)FileAttributes.Normal, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw IoError(error);
    }

    public void Publish(SafeFileHandle file, Action beforeRename)
    {
        // The rename needs access to add a directory entry. The directory already contains our
        // locked staging file, so it cannot become a junction. Keep denying directory deletion.
        if (_directories.Count > 0)
        {
            var relaxed = OpenFile(PinnedDirectory, ListDirectory, FileShare.ReadWrite, IntPtr.Zero, OpenExisting,
                OpenReparsePoint | BackupSemantics, IntPtr.Zero);
            if (relaxed.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                relaxed.Dispose();
                throw IoError(error);
            }
            _directories[^1].Dispose();
            _directories[^1] = relaxed;
        }
        // Windows FILE_RENAME_INFO uses an inline UTF-16 name. A zero Flags/ReplaceIfExists field makes it no-overwrite.
        var offset = IntPtr.Size == 8 ? 20 : 12;
        var name = Encoding.Unicode.GetBytes(FilePath);
        var size = offset + name.Length + sizeof(char);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, buffer, size);
            Marshal.WriteInt32(buffer, offset - sizeof(int), name.Length);
            Marshal.Copy(name, 0, IntPtr.Add(buffer, offset), name.Length);
            beforeRename();
            if (!SetFileInformationByHandle(file, 3, buffer, (uint)size))
            {
                var error = Marshal.GetLastPInvokeError();
                if (error is 80 or 183 || Path.Exists(FilePath)) throw DestinationExists();
                throw IoError(error);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static bool DeleteOnClose(SafeFileHandle file)
    {
        var buffer = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(buffer, 1);
            return SetFileInformationByHandle(file, 4, buffer, 1);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public static string? Revision(FileStream? file, long limit, CancellationToken cancellation)
    {
        if (file is null) return null;
        if (file.Length > limit)
            throw new WorkspaceBackupException(BackupProblem.Limit, "A local workspace store exceeds the backup preparation limit.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> block = stackalloc byte[16 * 1024];
        int read;
        while ((read = file.Read(block)) != 0)
        {
            cancellation.ThrowIfCancellationRequested();
            hash.AppendData(block[..read]);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static WorkspaceBackupException DestinationExists() => new(BackupProblem.DestinationExists,
        "The selected backup filename already exists. Choose a new name.");

    private static WorkspaceBackupException LocalPath() => new(BackupProblem.LocalPath,
        "Choose a regular file and folder on a local drive, away from linked folders and network locations.");

    private static bool IsDeviceName(string component)
    {
        var stem = component.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                                 stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            stem[3] is >= '0' and <= '9' or '¹' or '²' or '³';
    }

    private static IOException IoError(int error) => new(new Win32Exception(error).Message);

    private static FileAttributes GetAttributes(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 9, out var data, 8))
            throw IoError(Marshal.GetLastPInvokeError());
        return data.Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public FileAttributes Attributes;
        public uint Tag;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenFile(string path, uint access, FileShare share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode)]
    private static extern uint QueryDosDevice(string device, StringBuilder target, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out AttributeTag value, uint size);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, IntPtr value, uint size);
}

/// <summary>Detects directory-entry changes across the common interval when absent sources are confirmed.</summary>
internal sealed class WorkspaceSourceNameChanges : IDisposable
{
    private const uint FileAndDirectoryNames = 0x03;
    private const uint WaitTimeout = 0x102;
    private readonly List<ChangeHandle> _notifications = [];

    public WorkspaceSourceNameChanges(IEnumerable<string> pinnedDirectories)
    {
        try
        {
            foreach (var directory in pinnedDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var notification = WatchNames(directory, subtree: false, FileAndDirectoryNames);
                _notifications.Add(notification);
                if (notification.IsInvalid) throw WorkspaceBackupCapture.SourceChanged();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void RequireQuiet()
    {
        if (_notifications.Any(notification => WaitForSingleObject(notification, 0) != WaitTimeout))
            throw WorkspaceBackupCapture.SourceChanged();
    }

    public void Dispose()
    {
        foreach (var notification in _notifications) notification.Dispose();
    }

    private sealed class ChangeHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => FindCloseChangeNotification(handle);
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstChangeNotificationW", CharSet = CharSet.Unicode)]
    private static extern ChangeHandle WatchNames(string path, bool subtree, uint filter);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(ChangeHandle handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool FindCloseChangeNotification(IntPtr handle);
}
