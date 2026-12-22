using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RDCM;

public sealed partial class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions StrictJsonOptions = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private const string NewerFormatMessage =
        "The connections file was saved in a newer format by a later version of RDPlex. Open it with that version. RDPlex won't change the file.";
    private string? _primaryRevision;
    private string? _backupRevision;
    private bool _sourceKnown;
    private bool _loadAttempted;
    private bool _primaryUnusable;
    private bool _newerFormat;
    private string? _recognisedBackupRevision;
    private readonly bool _preserveUpgradeCheckpoint;
    private bool _upgradeCheckpointChecked;
    // The profiles in the file at _primaryRevision when it was read or written by this store: their identifiers, and
    // whether any holds a detail 1.5.3 and older drop when they save. Null when that file isn't a recognised inventory.
    private HashSet<Guid>? _primaryIds;
    private bool _primaryHasLaterDetails;
    private bool _keptDroppedDetails;

    /// <summary>Bounded import and export size, with room for large tagged inventories.</summary>
    public const long MaxImportBytes = 32 * 1024 * 1024;

    public string FilePath { get; }
    public string BackupPath => $"{FilePath}.bak";
    public bool RecoveredFromBackup { get; private set; }
    public string? PreservedCorruptPath { get; private set; }

    /// <summary>JSON path of the first saved detail this version doesn't recognise, or null.
    /// The next save keeps that file unchanged under a new name instead of overwriting it.</summary>
    public string? UnrecognisedField { get; private set; }

    /// <summary>The file the last save or reviewed change kept aside, unchanged, because it held details
    /// this version doesn't recognise. RDCM moves it rather than copying it, so no value is duplicated.</summary>
    public string? PreservedNewerDataPath { get; private set; }

    /// <summary>True when the file kept by the last save was the backup, kept because it held details (multi-line notes,
    /// display preferences, an environment label, the administrative session, an RD Gateway or Wake-on-LAN) for profiles that the replaced file still has without any such
    /// detail. That's what a save by 1.5.3 or older leaves behind; the details aren't merged back.</summary>
    public bool PreservedBackupHadDroppedDetails { get; private set; }

    public ProfileStore(string? filePath = null) : this(filePath, preserveUpgradeCheckpoint: filePath is null)
    {
    }

    public ProfileStore(string? filePath, bool preserveUpgradeCheckpoint)
    {
        _preserveUpgradeCheckpoint = preserveUpgradeCheckpoint;
        FilePath = filePath ?? Path.Combine(DataLocation.Folder, "connections.json");
    }

    public List<ConnectionProfile> Load()
    {
        RecoveredFromBackup = false;
        PreservedCorruptPath = null;
        UnrecognisedField = null;
        PreservedNewerDataPath = null;
        PreservedBackupHadDroppedDetails = false;
        _primaryIds = null;
        _sourceKnown = false;
        _loadAttempted = true;
        _primaryUnusable = false;
        _newerFormat = false;
        _recognisedBackupRevision = null;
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
            var profiles = ReadStoredInventory(source);
            RememberPrimary(profiles);
            return profiles;
        }
        catch (JsonException primaryException)
        {
            _primaryUnusable = true;
            var backup = ReadIfPresent(BackupPath);
            if (backup is null)
            {
                throw SafeJsonException(primaryException);
            }

            try
            {
                var recovered = ReadStoredInventory(backup, isBackup: true);
                _backupRevision = Revision(backup);
                RecoveredFromBackup = true;
                PreservedCorruptPath = FilePath;
                return recovered;
            }
            catch (JsonException backupException)
            {
                // No inner exception: the reader's own messages can quote member names from the files.
                throw new JsonException(
                    $"The connection file and its recovery backup are invalid. The original file was preserved. " +
                    $"Connection file error: {SafeJsonMessage(primaryException)} Backup error: {SafeJsonMessage(backupException)}");
            }
        }
    }

    public void Save(IEnumerable<ConnectionProfile> profiles) => WorkspaceFileWrite.Locked(FilePath, () =>
    {
        if (!_sourceKnown && _loadAttempted)
            throw new ProfileSourceChangedException();
        PreservedNewerDataPath = null;
        PreservedBackupHadDroppedDetails = false;
        return SaveCore(profiles, reviewed: false);
    });

    private bool SaveCore(IEnumerable<ConnectionProfile> profiles, bool reviewed)
    {
        var inventory = CheckTagsBeforeWriting(profiles);
        if (_newerFormat)
            throw new NotSupportedException(NewerFormatMessage);
        if (_primaryUnusable && !RecoveredFromBackup && !reviewed)
            throw new InvalidDataException("Restore a verified recovery point before saving over the damaged connections.");

        var preserveCorrupt = _primaryUnusable
            ? $"{FilePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json" : null;
        // A primary with details this version doesn't recognise is replaced atomically and kept unchanged under
        // a new name, like a damaged primary, instead of rotating into the backup.
        var preserveNewer = UnrecognisedField is not null && !_primaryUnusable ? NewerDataPath() : null;
        // Otherwise the previous primary rotates into the backup. Whatever is at the backup name is first moved to a private
        // name and read there, so a backup holding data this version doesn't recognise (for example after an older release
        // saved past it, or written by another program during this save) is kept by its actual bytes, never overwritten.
        var rotation = preserveCorrupt is null && preserveNewer is null
            ? new BackupRotation(BackupPath, HoldsUnrecognisedBackup, NewerDataPath, RotationProbe) : null;
        var previousPrimary = _primaryRevision;
        _keptDroppedDetails = false;
        // After this save the backup could no longer be recognised as holding dropped details, so, should its rotation
        // fail, a later save (even after reopening) would replace it. It is protected first; if it can't be, nothing is saved.
        if (rotation is not null && RemovesDroppedDetailsEvidence(inventory))
        {
            if (_primaryRevision != WorkspaceFileWrite.ReadRevision(FilePath))
                throw new ProfileSourceChangedException();
            WorkspaceFileWrite.ProtectBackup(rotation);
        }
        try
        {
            if (rotation is { ProtectedBeforeCommit: true }) AfterBackupProtected?.Invoke();
            _primaryRevision = WorkspaceFileWrite.Commit(FilePath, _primaryRevision, () => new ProfileSourceChangedException(),
                () => JsonSerializer.SerializeToUtf8Bytes(inventory, JsonOptions),
                replaceBackup: preserveCorrupt ?? preserveNewer,
                checkedFile: RecoveredFromBackup ? BackupPath : null, checkedRevision: _backupRevision,
                beforeStaging: PreserveOrdinaryUpgradeCheckpoint, rotation: rotation);
        }
        catch (Exception exception) when (rotation is not null)
        {
            // The primary wasn't replaced. A kept backup goes back only while the primary is provably unchanged, so the next
            // save recognises it again. If another writer changed the primary (for example adding a later detail), the next
            // save might not, so the backup stays kept, unchanged, and the failure names it.
            if (WorkspaceFileWrite.ReturnProtectedBackup(rotation, FilePath, previousPrimary) || rotation.Kept is not { } keptBackup)
                throw;
            PreservedNewerDataPath = keptBackup;
            PreservedBackupHadDroppedDetails = _keptDroppedDetails;
            throw new ProfileSourceChangedException(Path.GetFileName(keptBackup), exception);
        }
        PreservedCorruptPath = preserveCorrupt;
        if ((preserveNewer ?? rotation?.Kept) is { } kept) PreservedNewerDataPath = kept;
        PreservedBackupHadDroppedDetails = preserveNewer is null && rotation?.Kept is not null && _keptDroppedDetails;
        if (rotation is not null) _recognisedBackupRevision = rotation.Installed ? previousPrimary : null;
        RememberPrimary(inventory);
        UnrecognisedField = null;
        _sourceKnown = true;
        _backupRevision = null;
        RecoveredFromBackup = false;
        _primaryUnusable = false;
        return true;

        void PreserveOrdinaryUpgradeCheckpoint()
        {
            if (!reviewed) PreserveUpgradeCheckpoint();
            PreserveDisplayCheckpoint(inventory);
        }
    }

    /// <summary>Check seam: runs at each step of an ordinary save's backup rotation.</summary>
    internal Action<BackupRotationStep>? RotationProbe { get; set; }

    /// <summary>Check seam: runs after a backup was protected before commit, before the primary is checked and replaced.</summary>
    internal Action? AfterBackupProtected { get; set; }

    // Judged on the displaced backup's own bytes. Bytes this store wrote as its last primary are known to be recognised.
    // A backup is kept when it holds data this version doesn't recognise, or details an older version dropped: a
    // recognised profile with a later detail (see HasLaterDetails) whose identifier is still in the previous primary,
    // while that primary has no later detail at all. A 1.5.3 save past this version's data leaves exactly that, and
    // its backup is then the only copy. The kept file is moved, not copied or merged.
    private bool HoldsUnrecognisedBackup(byte[] data)
    {
        if (Revision(data) == _recognisedBackupRevision) return false;
        var json = Decode(data);
        if (IsNewerFormat(json)) return true;
        List<ConnectionProfile> backup;
        try
        {
            backup = DeserializeInventory(json, out var unrecognised);
            if (unrecognised is not null) return true;
        }
        catch (JsonException)
        {
            // A damaged backup is replaced as before. Well-formed data nested deeper than this version reads, or data
            // damaged only beyond that depth, may be a later version's, so it is kept (see StoredJson).
            return Classify(json) != StoredJson.Shape.Damaged;
        }
        // Null entries are skipped here, as on load; they hold no detail.
        if (_primaryIds is not { Count: > 0 } ids || _primaryHasLaterDetails ||
            !backup.Any(profile => profile is not null && HasLaterDetails(profile) && ids.Contains(profile.Id)))
            return false;
        _keptDroppedDetails = true;
        return true;
    }

    // Members this version writes that 1.5.3 and older drop when they save. Extend this with each new profile member
    // (TD-01 rule 5).
    // True when the file this save writes would stop HoldsUnrecognisedBackup recognising the current backup as the only
    // copy of dropped details: the replaced file has none of them, and this save adds one or removes a profile.
    private bool RemovesDroppedDetailsEvidence(IReadOnlyCollection<ConnectionProfile> inventory)
    {
        if (_primaryIds is not { Count: > 0 } ids || _primaryHasLaterDetails) return false;
        if (inventory.Any(HasLaterDetails)) return true;
        var remaining = inventory.Select(profile => profile.Id).ToHashSet();
        return !ids.IsSubsetOf(remaining);
    }

    private static bool HasLaterDetails(ConnectionProfile profile) =>
        profile.Display is not null || profile.HasMultilineNotes || profile.Environment is not null || profile.AdminSession ||
        profile.Gateway is not null || profile.ReconnectAttempts is not null || profile.WakeOnLan is not null;

    private void RememberPrimary(IEnumerable<ConnectionProfile> profiles)
    {
        _primaryIds = [];
        _primaryHasLaterDetails = false;
        // A null entry in the file is an invalid row the window skips on load; it has no identifier or detail.
        foreach (var profile in profiles.OfType<ConnectionProfile>())
        {
            _primaryIds.Add(profile.Id);
            _primaryHasLaterDetails |= HasLaterDetails(profile);
        }
    }

    private string NewerDataPath() => $"{FilePath}.newer-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json";

    public static List<ConnectionProfile> Deserialize(string json) => Deserialize(json, out _);

    /// <summary>Reads profiles, reporting the JSON path of the first member this version doesn't recognise.
    /// Those members are not loaded. Malformed data still throws <see cref="JsonException"/>.</summary>
    public static List<ConnectionProfile> Deserialize(string json, out string? unrecognisedField)
    {
        unrecognisedField = null;
        try
        {
            return Read(json, StrictJsonOptions);
        }
        catch (JsonException strict)
        {
            var profiles = Read(json, null);
            unrecognisedField = strict.Path ?? "$";
            return profiles;
        }

        static List<ConnectionProfile> Read(string json, JsonSerializerOptions? options) =>
            JsonSerializer.Deserialize<List<ConnectionProfile>>(json, options)
            ?? throw new JsonException("The connection file must contain a JSON array.");
    }

    private static readonly Regex PathSegment = new(@"\G(?:\[(?<index>\d{1,9})\]|\.(?<name>[^.\[]+)|\['(?<name>.*?)'\])",
        RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
    // Show a short field label, never a token, identifier containing digits or free-form text.
    private static readonly Regex PlainName = new(@"^[A-Za-z][A-Za-z_]{0,23}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>A short, value-free description of an unrecognised member path for messages, previews and logs.
    /// Member names come from the file, so only short plain names (letters and underscores) are shown. A name
    /// with anything else, such as control or formatting characters, punctuation, or text that could be sensitive,
    /// is described without being quoted.</summary>
    public static string DescribeField(string path)
    {
        const int maxNames = 6;
        int? entry = null;
        var parts = new List<string>();
        var plain = path.Length <= 512 && path.StartsWith('$');
        var position = 1;
        if (plain)
        {
            foreach (Match segment in PathSegment.Matches(path, 1))
            {
                position = segment.Index + segment.Length;
                if (segment.Groups["index"].Success)
                {
                    var index = int.Parse(segment.Groups["index"].Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (entry is null && parts.Count == 0 && segment.Index == 1) entry = index;
                    else parts.Add($"[{index}]");
                }
                // Compatibility: import and startup notices identify the ignored Password field by this fixed label.
                // Never quote a longer credential-like name or any value supplied by the file.
                else if (segment.Groups["name"].Value == "Password") parts.Add("Password");
                else if (segment.Groups["name"].Value is var name && PlainName.IsMatch(name) &&
                         !name.Contains("secret", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("bearer", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("token", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("apikey", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("passphrase", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("credential", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("privatekey", StringComparison.OrdinalIgnoreCase) &&
                         !name.Contains("password", StringComparison.OrdinalIgnoreCase)) parts.Add(name);
                else plain = false;
            }
            plain &= position == path.Length;
        }
        var where = entry is { } item ? $" in entry {item + 1}" : "";
        if (!plain) return $"a detail with an unusual name{where}";
        if (parts.Count == 0) return entry is null ? "the top level" : $"entry {entry + 1}";
        var text = new StringBuilder();
        foreach (var part in parts.Take(maxNames))
            text.Append(part.StartsWith('[') || text.Length == 0 ? part : "." + part);
        if (parts.Count > maxNames) text.Append(".…");
        var description = $"“{text}”{where}";
        return description.Length <= 120 ? description : description[..119] + "…";
    }

    /// <summary>A JSON error without the reader's own text, which can quote member names from the file.
    /// Errors raised by RDCM itself carry no position and keep their wording.</summary>
    internal static string SafeJsonMessage(JsonException exception)
    {
        if (exception.Path is null && exception.LineNumber is null) return exception.Message;
        var line = exception.LineNumber is { } number ? $" at line {number + 1}" : "";
        var near = exception.Path is { Length: > 1 } path ? $", near {DescribeField(path)}" : "";
        return $"The data isn't in a form this version can read{line}{near}.";
    }

    internal static JsonException SafeJsonException(JsonException exception) => new(SafeJsonMessage(exception));

    public static void Export(string path, IEnumerable<ConnectionProfile> profiles)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(CheckTagsBeforeWriting(profiles), JsonOptions);
        if (data.Length > MaxImportBytes)
            throw new InvalidDataException($"An importable connection export can be up to {MaxImportBytes / (1024 * 1024)} MiB. Export fewer connections, or back up the connections file separately for this larger inventory.");
        WriteExport(path, data);
    }

    /// <summary>D3: a spreadsheet inventory without notes, UTF-8 with a BOM so Excel reads it as UTF-8. RDCM doesn't import it.</summary>
    public static void ExportCsv(string path, IEnumerable<ConnectionProfile> profiles) =>
        WriteExport(path, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(ProfileCsv.Serialize(profiles))]);

    private static void WriteExport(string path, byte[] data)
    {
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
            throw new InvalidDataException("A connection contains invalid tags. No connections were written.");
        return inventory;
    }

    private static List<ConnectionProfile> DeserializeInventory(byte[] data) => DeserializeInventory(Decode(data), out _);

    private static List<ConnectionProfile> DeserializeInventory(string json, out string? unrecognisedField)
    {
        var profiles = Deserialize(json, out unrecognisedField);
        if (profiles.Any(profile => profile is { HasValidTags: false }))
            throw new JsonException("A connection contains invalid tags.");
        return profiles;
    }

    // The saved inventory has always been a bare array. Any well-formed root object, with or without a Version, is a
    // newer format that this version must not read partially, recover over or replace; a damaged object is still a
    // damaged file. A newer-format backup can't repair a damaged primary, but it mustn't block restoring a recovery
    // point either; restoring leaves the backup in place.
    // Well-formed data nested deeper than this version reads is treated the same way: it isn't damage, so it is neither
    // recovered over nor replaced. An array root damaged only beyond that depth, or nested beyond the scan, stays a
    // damaged file, kept by its bytes on save; an object root like that is refused (see IsNewerFormat).
    private List<ConnectionProfile> ReadStoredInventory(byte[] data, bool isBackup = false)
    {
        var json = Decode(data);
        if (!IsNewerFormat(json))
        {
            try
            {
                var profiles = DeserializeInventory(json, out var unrecognised);
                UnrecognisedField = unrecognised;
                return profiles;
            }
            catch (JsonException) when (Classify(json) == StoredJson.Shape.Newer) { }
        }
        if (isBackup)
            throw new JsonException("The recovery backup was saved in a newer format by a later version of RDPlex.");
        _newerFormat = true;
        throw new NotSupportedException(NewerFormatMessage);
    }

    // An object root is never this version's format. Unless it is damaged within the depth this version reads (ordinary
    // damage, such as a truncated "{"), it is refused like a newer format: well-formed, or uncertain because it is nested
    // beyond the bounded scan or damaged only beyond the supported depth. Being conservative, such a file is never
    // recovered over or replaced; the owner opens it with the later version or moves it aside.
    private static bool IsNewerFormat(string json) =>
        json.AsSpan().TrimStart().StartsWith("{") && Classify(json) != StoredJson.Shape.Damaged;

    private static StoredJson.Shape Classify(string json) => StoredJson.Classify(Encoding.UTF8.GetBytes(json));

    private static string Decode(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static byte[]? ReadIfPresent(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string? Revision(byte[]? data) => data is null ? null : Convert.ToHexString(SHA256.HashData(data));

    internal bool MatchesWorkspaceRevision(string? revision) =>
        _sourceKnown && !_primaryUnusable && !_newerFormat && _primaryRevision == revision;

    private void EnsureCurrentSource()
    {
        if (!_sourceKnown || _primaryRevision != WorkspaceFileWrite.ReadRevision(FilePath) ||
            RecoveredFromBackup && _backupRevision != WorkspaceFileWrite.ReadRevision(BackupPath))
        {
            throw new ProfileSourceChangedException();
        }
    }
}

/// <summary>Bounded classification of stored JSON a store couldn't read as its own format. It reads tokens one at a
/// time without recursion or building a document, follows nesting only to <see cref="ScanDepth"/>, and never
/// reports member names or values.</summary>
internal static class StoredJson
{
    /// <summary>The nesting System.Text.Json reads by default, which every RDCM reader uses.</summary>
    internal const int SupportedDepth = 64;

    /// <summary>How deep the classification follows nesting. Deeper input is uncertain.</summary>
    internal const int ScanDepth = 1024;

    internal enum Shape
    {
        /// <summary>Ordinary damage, or well-formed data this version reads but rejects. Replaced or recovered as before.</summary>
        Damaged,
        /// <summary>Well-formed, with an object root or nesting deeper than this version reads: a later version's data.</summary>
        Newer,
        /// <summary>Damaged only after nesting deeper than this version reads, or nested beyond the scan. It may be a
        /// later version's data, so a backup like this is kept by its bytes instead of being replaced.</summary>
        Uncertain
    }

    internal static Shape Classify(ReadOnlySpan<byte> utf8)
    {
        if (utf8.StartsWith("﻿"u8)) utf8 = utf8[3..];
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = ScanDepth });
        var root = JsonTokenType.None;
        var deepest = 0;
        try
        {
            while (reader.Read())
            {
                if (root == JsonTokenType.None) root = reader.TokenType;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    deepest = Math.Max(deepest, reader.CurrentDepth + 1);
            }
        }
        catch (JsonException)
        {
            return deepest > SupportedDepth ? Shape.Uncertain : Shape.Damaged;
        }
        if (root == JsonTokenType.None) return Shape.Damaged;
        return root == JsonTokenType.StartObject || deepest > SupportedDepth ? Shape.Newer : Shape.Damaged;
    }

    /// <summary>Looks a member up as <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> does, which unescapes
    /// the member names it passes. A name the reader accepted but can't unescape, such as an unpaired surrogate escape, makes
    /// that throw InvalidOperationException; here it is damaged data like any other, a JsonException without the reader's
    /// text. Path "$" and no line give ProfileStore.SafeJsonMessage's plain "The data isn't in a form this version can read."</summary>
    internal static bool TryGetMember(JsonElement element, string name, out JsonElement value)
    {
        try { return element.TryGetProperty(name, out value); }
        catch (InvalidOperationException exception) { throw new JsonException(null, "$", null, null, exception); }
    }
}
