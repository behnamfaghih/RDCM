using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RDCM;

/// <summary>Coordinates writes to one workspace file and pins the validated file against in-place writes.</summary>
internal static class WorkspaceFileWrite
{
    private const FileShare ReplaceShare = FileShare.Read | FileShare.Delete;
    private const int FileIdInfo = 18;

    public static T Locked<T>(string path, Func<T> action)
    {
        var key = Revision(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));
        using var mutex = new Mutex(false, $@"Global\RDCM.WorkspaceWrite.{key[..32]}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMilliseconds(500)))
                throw new IOException("Another RDCM window is saving this file.");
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
    public static string Commit(string path, string? expected, Func<Exception> conflict, Func<byte[]> serialize,
        string? replaceBackup = null, string? checkedFile = null, string? checkedRevision = null,
        Action? beforeStaging = null, Action<FileStream>? beforeFlush = null)
    {
        var staging = path + $".{Guid.NewGuid():N}.tmp";
        var temporaryPrevious = staging + ".previous";
        var ownsStaging = false;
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
                    // Keep the previous primary in the normal backup or the caller's corrupt copy.
                    File.Replace(staging, path, replaceBackup ?? temporaryPrevious);
                ownsStaging = false;
            });
            TransientFileRetry.TryDelete(temporaryPrevious);
            return writtenRevision!;
        }
        finally { if (ownsStaging) TransientFileRetry.TryDelete(staging); }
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

    private static FileIdentity Identity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, FileIdInfo, out var identity, (uint)Marshal.SizeOf<FileIdentity>()))
            throw new IOException("The workspace file identity could not be verified.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        return identity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdentity(ulong Volume, ulong IdLow, ulong IdHigh);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out FileIdentity information, uint size);
}
