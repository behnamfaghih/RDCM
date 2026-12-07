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
    private bool _primaryUnusable;
    private readonly bool _preserveUpgradeCheckpoint;
    private bool _upgradeCheckpointChecked;

    /// <summary>Bounded import and export size, with room for large tagged inventories.</summary>
    public const long MaxImportBytes = 32 * 1024 * 1024;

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
        _primaryUnusable = false;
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
            return DeserializeInventory(source);
        }
        catch (JsonException primaryException)
        {
            _primaryUnusable = true;
            var backup = ReadIfPresent(BackupPath);
            if (backup is null)
            {
                throw;
            }

            try
            {
                var recovered = DeserializeInventory(backup);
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
        var inventory = CheckTagsBeforeWriting(profiles);
        if (_primaryUnusable && !RecoveredFromBackup && !requireCurrentSource)
            throw new InvalidDataException("Restore a verified recovery point before saving over the damaged profiles.");
        PreserveUpgradeCheckpoint();
        var directory = Path.GetDirectoryName(FilePath)
            ?? throw new InvalidOperationException("The profile storage directory could not be determined.");
        Directory.CreateDirectory(directory);

        var temporaryPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(inventory, JsonOptions);
            if (requireCurrentSource)
            {
                WriteDurably(temporaryPath, data);
                EnsureCurrentSource();
            }
            else
            {
                File.WriteAllBytes(temporaryPath, data);
            }
            var replaceWithBackup = requireCurrentSource && _primaryRevision is not null && !_primaryUnusable;
            if (!replaceWithBackup && File.Exists(FilePath) && !_primaryUnusable)
            {
                TransientFileRetry.Run(() => File.Copy(FilePath, BackupPath, overwrite: true));
            }
            else if (File.Exists(FilePath) && _primaryUnusable)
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
            _primaryUnusable = false;
        }
        finally
        {
            TransientFileRetry.TryDelete(temporaryPath);
        }
    }

    public static List<ConnectionProfile> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<ConnectionProfile>>(json)
        ?? throw new JsonException("The connection profile file must contain a JSON array.");

    public static void Export(string path, IEnumerable<ConnectionProfile> profiles)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(CheckTagsBeforeWriting(profiles), JsonOptions);
        if (data.Length > MaxImportBytes)
            throw new InvalidDataException($"An importable profile export can be up to {MaxImportBytes / (1024 * 1024)} MiB. Back up the connections file separately for this larger inventory.");
        var destination = Path.GetFullPath(path);
        var temporary = $"{destination}.{Guid.NewGuid():N}.tmp";
        try
        {
            WriteDurably(temporary, data);
            TransientFileRetry.Run(() => File.Move(temporary, destination, overwrite: true));
        }
        finally { TransientFileRetry.TryDelete(temporary); }
    }

    private static IReadOnlyCollection<ConnectionProfile> CheckTagsBeforeWriting(IEnumerable<ConnectionProfile> profiles)
    {
        var inventory = profiles as IReadOnlyCollection<ConnectionProfile> ?? profiles.ToArray();
        if (inventory.Any(profile => profile is { HasValidTags: false }))
            throw new InvalidDataException("A profile contains invalid tags. No profiles were written.");
        return inventory;
    }

    private static List<ConnectionProfile> DeserializeInventory(byte[] data)
    {
        var profiles = DeserializeBytes(data);
        if (profiles.Any(profile => profile is { HasValidTags: false }))
            throw new JsonException("A profile contains invalid tags.");
        return profiles;
    }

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

    internal bool MatchesWorkspaceRevision(string? revision) =>
        _sourceKnown && !_primaryUnusable && _primaryRevision == revision;

    private void EnsureCurrentSource()
    {
        if (!_sourceKnown || _primaryRevision != Revision(ReadIfPresent(FilePath)) ||
            RecoveredFromBackup && _backupRevision != Revision(ReadIfPresent(BackupPath)))
        {
            throw new ProfileSourceChangedException();
        }
    }
}
