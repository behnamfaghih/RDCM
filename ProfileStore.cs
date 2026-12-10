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
    private bool _loadAttempted;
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
        _loadAttempted = true;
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

    public void Save(IEnumerable<ConnectionProfile> profiles) => WorkspaceFileWrite.Locked(FilePath, () =>
    {
        if (!_sourceKnown && _loadAttempted)
            throw new ProfileSourceChangedException();
        return SaveCore(profiles, reviewed: false);
    });

    private bool SaveCore(IEnumerable<ConnectionProfile> profiles, bool reviewed)
    {
        var inventory = CheckTagsBeforeWriting(profiles);
        if (_primaryUnusable && !RecoveredFromBackup && !reviewed)
            throw new InvalidDataException("Restore a verified recovery point before saving over the damaged profiles.");

        var preserveCorrupt = _primaryUnusable
            ? $"{FilePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json" : null;
        _primaryRevision = WorkspaceFileWrite.Commit(FilePath, _primaryRevision, () => new ProfileSourceChangedException(),
            () => JsonSerializer.SerializeToUtf8Bytes(inventory, JsonOptions),
            replaceBackup: preserveCorrupt ?? BackupPath,
            checkedFile: RecoveredFromBackup ? BackupPath : null, checkedRevision: _backupRevision,
            beforeStaging: PreserveOrdinaryUpgradeCheckpoint);
        PreservedCorruptPath = preserveCorrupt;
        _sourceKnown = true;
        _backupRevision = null;
        RecoveredFromBackup = false;
        _primaryUnusable = false;
        return true;

        void PreserveOrdinaryUpgradeCheckpoint()
        {
            if (!reviewed) PreserveUpgradeCheckpoint();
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
            WorkspaceFileWrite.WriteDurably(temporary, data);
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
        if (!_sourceKnown || _primaryRevision != WorkspaceFileWrite.ReadRevision(FilePath) ||
            RecoveredFromBackup && _backupRevision != WorkspaceFileWrite.ReadRevision(BackupPath))
        {
            throw new ProfileSourceChangedException();
        }
    }
}
