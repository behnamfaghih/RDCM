using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RDCM;

public sealed partial class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private string? _primaryRevision;
    private string? _backupRevision;
    private bool _sourceKnown;
    private readonly bool _preserveUpgradeCheckpoint;
    private bool _upgradeCheckpointChecked;

    /// <summary>Largest file accepted for import (about 40,000 profiles), so a wrong file can't stall the UI.</summary>
    public const long MaxImportBytes = 10 * 1024 * 1024;

    public string FilePath { get; }
    public string BackupPath => $"{FilePath}.bak";
    public bool RecoveredFromBackup { get; private set; }
    public string? PreservedCorruptPath { get; private set; }

    public ProfileStore(string? filePath = null) : this(filePath, preserveUpgradeCheckpoint: filePath is null)
    {
    }

    public ProfileStore(string? filePath, bool preserveUpgradeCheckpoint)
    {
        _preserveUpgradeCheckpoint = preserveUpgradeCheckpoint;
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RDCM",
            "connections.json");
    }

    public List<ConnectionProfile> Load()
    {
        RecoveredFromBackup = false;
        PreservedCorruptPath = null;
        _sourceKnown = false;
        _backupRevision = null;
        var source = ReadIfPresent(FilePath);
        _primaryRevision = Revision(source);
        _sourceKnown = true;
        if (source is null)
        {
            return [];
        }

        try
        {
            return DeserializeBytes(source);
        }
        catch (JsonException primaryException)
        {
            var backup = ReadIfPresent(BackupPath);
            if (backup is null)
            {
                throw;
            }

            try
            {
                var recovered = DeserializeBytes(backup);
                _backupRevision = Revision(backup);
                RecoveredFromBackup = true;
                PreservedCorruptPath = FilePath;
                return recovered;
            }
            catch (JsonException backupException)
            {
                throw new JsonException(
                    $"The profile file and its recovery backup are invalid. The original file was preserved. " +
                    $"Profile file error: {primaryException.Message} Backup error: {backupException.Message}",
                    primaryException);
            }
        }
    }

    public void Save(IEnumerable<ConnectionProfile> profiles) => Save(profiles, requireCurrentSource: false);

    private void Save(IEnumerable<ConnectionProfile> profiles, bool requireCurrentSource)
    {
        PreserveUpgradeCheckpoint();
        var directory = Path.GetDirectoryName(FilePath)
            ?? throw new InvalidOperationException("The profile storage directory could not be determined.");
        Directory.CreateDirectory(directory);

        var temporaryPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(profiles, JsonOptions);
            if (requireCurrentSource)
            {
                WriteDurably(temporaryPath, data);
                EnsureCurrentSource();
            }
            else
            {
                File.WriteAllBytes(temporaryPath, data);
            }
            var replaceWithBackup = requireCurrentSource && _primaryRevision is not null && !RecoveredFromBackup;
            if (!replaceWithBackup && File.Exists(FilePath) && !RecoveredFromBackup)
            {
                TransientFileRetry.Run(() => File.Copy(FilePath, BackupPath, overwrite: true));
            }
            else if (File.Exists(FilePath) && RecoveredFromBackup)
            {
                var preservedPath = $"{FilePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json";
                File.Copy(FilePath, preservedPath, overwrite: false);
                PreservedCorruptPath = preservedPath;
            }

            TransientFileRetry.Run(() =>
            {
                if (requireCurrentSource)
                {
                    EnsureCurrentSource();
                }
                if (replaceWithBackup)
                {
                    File.Replace(temporaryPath, FilePath, BackupPath);
                }
                else
                {
                    File.Move(temporaryPath, FilePath, overwrite: true);
                }
            });
            _primaryRevision = Revision(data);
            _sourceKnown = true;
            _backupRevision = null;
            RecoveredFromBackup = false;
        }
        finally
        {
            TransientFileRetry.TryDelete(temporaryPath);
        }
    }

    public static List<ConnectionProfile> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<ConnectionProfile>>(json)
        ?? throw new JsonException("The connection profile file must contain a JSON array.");

    public static void Export(string path, IEnumerable<ConnectionProfile> profiles) =>
        File.WriteAllText(path, JsonSerializer.Serialize(profiles, JsonOptions));

    private static List<ConnectionProfile> DeserializeBytes(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return Deserialize(reader.ReadToEnd());
    }

    private static byte[]? ReadIfPresent(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string? Revision(byte[]? data) => data is null ? null : Convert.ToHexString(SHA256.HashData(data));

    private void EnsureCurrentSource()
    {
        if (!_sourceKnown || _primaryRevision != Revision(ReadIfPresent(FilePath)) ||
            RecoveredFromBackup && _backupRevision != Revision(ReadIfPresent(BackupPath)))
        {
            throw new ProfileSourceChangedException();
        }
    }
}
