using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RDCM;

/// <summary>
/// A named set of values copied into profiles: into a new profile when it's created, or into selected profiles through the
/// review (A8). Profiles keep their copies; changing a template never changes them. A8's members are optional and omitted
/// when they hold the default, so a template without them is written exactly as 1.5.3 wrote it (TD-01 rule 1). None is
/// a credential: Username is the sign-in name only.
/// </summary>
public sealed record ConnectionTemplate(Guid Id, string Name, int Port, string Group)
{
    public const int MaxUsernameLength = 256;

    private string? _username;
    private IReadOnlyList<string>? _tags;
    private bool _validTags = true;
    private RdpLocalResources? _localResources;
    private ProfileDisplay? _display;

    /// <summary>The username a profile receives, trimmed; null (not saved) when blank.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Username
    {
        get => _username;
        init => _username = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Tags a profile receives, normalised as on profiles; null (not saved) when there are none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Tags
    {
        get => _tags;
        init
        {
            _validTags = ProfileTags.TryNormalize(value, out var tags);
            _tags = _validTags ? tags : value?.ToArray();
        }
    }

    /// <summary>Local resource preferences; null (not saved) when every one is Default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RdpLocalResources? LocalResources
    {
        get => _localResources;
        init => _localResources = value is null || value == RdpLocalResources.Defaults ? null : value;
    }

    /// <summary>B2 display preferences for new tabs; null (not saved) when every value is the default.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileDisplay? Display
    {
        get => _display;
        init => _display = ProfileDisplay.Normalize(value);
    }

    /// <summary>
    /// The environment a profile receives (see <see cref="ProfileEnvironment"/>): a listed name in its listed case;
    /// null (not saved) when blank. An unlisted value is kept trimmed so validation refuses it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Environment
    {
        get => _environment;
        init => _environment = ProfileEnvironment.Normalize(value);
    }

    private string? _environment;

    /// <summary>True when the template holds a member that 1.5.3 doesn't read.</summary>
    [JsonIgnore]
    internal bool HoldsNewMembers => Username is not null || Tags is not null || LocalResources is not null || Display is not null ||
                                     Environment is not null;

    /// <summary>What the template copies besides port and group, such as "username, 2 tags"; empty when nothing.</summary>
    [JsonIgnore]
    public string Extras => DescribeExtras(Tags?.Count ?? 0);

    /// <summary>Describes newly copied tags separately from existing tags and those beyond the connection's limit.</summary>
    internal string DescribeExtras(int copiedTags, int alreadyAssignedTags = 0) => string.Join(", ", new[]
    {
        Username is null ? null : "username",
        Tags is not { Count: var count } ? null : DescribeTags(count, copiedTags, alreadyAssignedTags),
        LocalResources is null ? null : "local resources",
        Display is null ? null : "display preferences",
        Environment is null ? null : $"{Environment} environment"
    }.OfType<string>());

    private static string DescribeTags(int count, int copied, int alreadyAssigned)
    {
        var total = count == 1 ? "1 tag" : $"{count} tags";
        if (copied == count) return total;

        var excluded = count - copied - alreadyAssigned;
        var reasons = new List<string>(2);
        if (alreadyAssigned > 0) reasons.Add($"{alreadyAssigned} already assigned");
        if (excluded > 0) reasons.Add($"{excluded} not added: a connection can have up to {ProfileTags.MaxCount} tags");
        return $"{copied} of {total} ({string.Join(", ", reasons)})";
    }

    /// <summary>The list caption: port and group, then what else it copies.</summary>
    [JsonIgnore]
    public string Details => Extras.Length == 0 ? $"Port {Port} · {Group}" : $"Port {Port} · {Group} · {Extras}";

    [JsonIgnore]
    public string AccessibleName => Extras.Length == 0 ? $"{Name}, port {Port}, group {Group}" : $"{Name}, port {Port}, group {Group}, {Extras}";

    /// <summary>
    /// A8: the change applying this template makes to selected profiles. The group is always set. A username, tags,
    /// local resources and display preferences are set only when the template holds them; tags are added to each
    /// profile's own, and a resource left at Default keeps each profile's preference. Address, port, name and notes
    /// are never changed.
    /// </summary>
    internal BulkProfileEdit ToBulkEdit() => new()
    {
        Group = Group,
        Username = Username,
        AddTags = Tags ?? [],
        Resources = LocalResources is not { } resources ? new Dictionary<RdpResource, RedirectionPreference>()
            : ProfileSelection.BulkResources.Where(resource => resources.GetPreference(resource) != RedirectionPreference.Default)
                .ToDictionary(resource => resource, resources.GetPreference),
        Display = Display,
        Environment = Environment
    };

    public bool Equals(ConnectionTemplate? other) =>
        other is not null && Id == other.Id && Name == other.Name && Port == other.Port && Group == other.Group &&
        Username == other.Username && LocalResources == other.LocalResources && Display == other.Display &&
        Environment == other.Environment && (Tags ?? []).SequenceEqual(other.Tags ?? [], StringComparer.Ordinal);

    public override int GetHashCode() =>
        HashCode.Combine(Id, Name, Port, Group, Username, LocalResources, Display, HashCode.Combine(Environment, Tags?.Count ?? 0));

    public static ProfileValidationIssue? Validate(ConnectionTemplate template)
    {
        if (template.Id == Guid.Empty || string.IsNullOrWhiteSpace(template.Name) ||
            template.Name.Length > 80 || HasControls(template.Name))
        {
            return new("name", "Enter a template name of up to 80 characters without control characters.");
        }
        if (template.Port is < 1 or > 65535)
        {
            return new("port", "Enter a port between 1 and 65535.");
        }
        if (string.IsNullOrWhiteSpace(template.Group) || template.Group.Length > 80 || HasControls(template.Group))
        {
            return new("group", "Enter a group of up to 80 characters without control characters.");
        }
        if (template.Username is { } username && (username.Length > MaxUsernameLength || HasControls(username)))
        {
            return new("username", $"Enter a username of up to {MaxUsernameLength} characters without control characters.");
        }
        if (!template._validTags)
        {
            return new("tags", ProfileTags.Limits);
        }
        if (template.LocalResources is { IsValid: false })
        {
            return new("resources", "Choose Default, Allow or Block for each local resource.");
        }
        if (template.Display is { } display && (display.Width < 0 || display.Height < 0 || (display.Width == 0) != (display.Height == 0)))
        {
            return new("display", "Choose a resolution from the list.");
        }
        if (!ProfileEnvironment.IsValid(template.Environment))
        {
            return new("environment", ProfileEnvironment.Limits);
        }
        return null;
    }

    private static bool HasControls(string input) => input.Any(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == UnicodeCategory.Format);
}

/// <summary>Local, versioned templates. Profiles contain only copied settings and remain portable.</summary>
public sealed class TemplateStore(string filePath)
{
    public const int MaxTemplates = 500;
    private const int CurrentVersion = 1;
    private const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private string BackupPath => filePath + ".bak";
    internal string WorkspaceFilePath => filePath;

    /// <summary>The release that first writes A8's template members (TD-01 rule 3).</summary>
    internal const string CheckpointVersion = "1.9.0";

    /// <summary>The template file as it was before the first save that wrote an A8 member, kept once beside it.</summary>
    internal string CheckpointPath => $"{filePath}.before-{CheckpointVersion}.json";
    public bool RecoveredFromBackup { get; private set; }

    /// <summary>The last backup a save kept under its own name because it had details this version doesn't recognise.</summary>
    internal string? PreservedNewerDataPath { get; private set; }
    private string? _primaryRevision;
    private string? _backupRevision;
    private bool _loadAttempted;
    private bool _sourceKnown;
    private bool _unsupported;

    public IReadOnlyList<ConnectionTemplate> Load()
    {
        _loadAttempted = true;
        _sourceKnown = false;
        _unsupported = false;
        RecoveredFromBackup = false;
        _primaryRevision = null;
        _backupRevision = null;

        using var primary = WorkspaceFileWrite.OpenIfPresent(filePath);
        if (primary is null)
        {
            _sourceKnown = true;
            return [];
        }

        try
        {
            _primaryRevision = ReadRevision(primary);
            var templates = ReadForWorkspace(primary);
            _sourceKnown = true;
            return templates;
        }
        catch (InvalidDataException)
        {
            using var backup = WorkspaceFileWrite.OpenIfPresent(BackupPath);
            if (backup is null) throw;
            _backupRevision = ReadRevision(backup);
            var recovered = ReadForWorkspace(backup);
            _sourceKnown = true;
            RecoveredFromBackup = true;
            return recovered;
        }
        catch (NotSupportedException)
        {
            _unsupported = true;
            throw;
        }
    }

    public void Save(IReadOnlyList<ConnectionTemplate> templates) => WorkspaceFileWrite.Locked(filePath, () =>
    {
        PreservedNewerDataPath = null;
        var normalized = Normalize(templates);
        if (_unsupported)
            throw new NotSupportedException("This template file needs a newer version of RDCM.");
        if (_loadAttempted && !_sourceKnown)
            throw new TemplateSourceChangedException();

        // An ordinary save rotates the previous file into the backup. A backup with details this version doesn't
        // recognise is kept under its own name by its actual bytes instead of being replaced.
        var rotation = RecoveredFromBackup ? null : new BackupRotation(BackupPath, HoldsNewerData,
            () => $"{filePath}.newer-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
        _primaryRevision = WorkspaceFileWrite.Commit(filePath, _primaryRevision, () => new TemplateSourceChangedException(),
            () => JsonSerializer.SerializeToUtf8Bytes(new TemplateDocument(CurrentVersion, normalized), Options),
            replaceBackup: RecoveredFromBackup ? filePath + $".corrupt-{Guid.NewGuid():N}" : null,
            checkedFile: RecoveredFromBackup ? BackupPath : null, checkedRevision: _backupRevision,
            beforeStaging: () => PreserveCheckpoint(normalized), rotation: rotation);
        if (rotation?.Kept is { } kept) PreservedNewerDataPath = kept;
        _sourceKnown = true;
        _backupRevision = null;
        RecoveredFromBackup = false;
        return true;
    });

    /// <summary>
    /// TD-01 rule 3 for A8: before the first save that writes a template member 1.5.3 doesn't read, keep the file this
    /// save replaces (or the backup it was recovered from), byte for byte and verified, at <see cref="CheckpointPath"/>.
    /// Only once, and only from a file without such members, so the checkpoint is always readable by 1.5.3. Runs inside
    /// the save, after its source checks; a checkpoint that can't be written stops the save.
    /// </summary>
    private void PreserveCheckpoint(IReadOnlyList<ConnectionTemplate> templates)
    {
        if (!templates.Any(template => template.HoldsNewMembers) || File.Exists(CheckpointPath)) return;
        byte[] bytes;
        try { bytes = File.ReadAllBytes(RecoveredFromBackup ? BackupPath : filePath); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return; }
        try
        {
            if (ReadForWorkspace(new MemoryStream(bytes)).Any(template => template.HoldsNewMembers)) return;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) { return; }

        var staging = $"{CheckpointPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            WorkspaceFileWrite.WriteDurably(staging, bytes);
            if (!File.ReadAllBytes(staging).AsSpan().SequenceEqual(bytes))
                throw new IOException("The template checkpoint could not be verified.");
            // Never replaces a checkpoint another window kept meanwhile.
            try { File.Move(staging, CheckpointPath); }
            catch (IOException) when (File.Exists(CheckpointPath)) { }
        }
        finally { TransientFileRetry.TryDelete(staging); }
    }

    private static string ReadRevision(FileStream file)
    {
        var revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file));
        file.Position = 0;
        return revision;
    }

    internal static ConnectionTemplate[] ReadForWorkspace(Stream file)
    {
        if (file.Length > MaxBytes)
            throw new InvalidDataException("The template file is too large.");
        try
        {
            using var json = JsonDocument.Parse(file);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Version", out var versionField) ||
                versionField.ValueKind != JsonValueKind.Number || !versionField.TryGetInt32(out var version) || version < 1)
                throw new InvalidDataException("The template file is missing required data.");
            if (version != CurrentVersion)
                throw new NotSupportedException("This template file needs a newer version of RDCM.");
            var document = root.Deserialize<TemplateDocument>(Options);
            return Normalize(document?.Templates ?? throw new InvalidDataException("The template file has no templates list."));
        }
        catch (JsonException exception)
        {
            // The reader's own message can quote member names from the file, so only a sanitised one is attached.
            throw new InvalidDataException("The template file is invalid.", ProfileStore.SafeJsonException(exception));
        }
    }

    // Well-formed data this version can't fully read, such as members or a version added by a newer RDCM, is kept.
    // A damaged backup is replaced as before.
    private static bool HoldsNewerData(byte[] data)
    {
        try
        {
            _ = ReadForWorkspace(new MemoryStream(data));
            return false;
        }
        catch (NotSupportedException) { return true; }
        catch (InvalidDataException)
        {
            try
            {
                using var json = JsonDocument.Parse(new MemoryStream(data));
                return json.RootElement.ValueKind == JsonValueKind.Object;
            }
            catch (JsonException) { return false; }
        }
    }

    private static ConnectionTemplate[] Normalize(IReadOnlyList<ConnectionTemplate> templates)
    {
        if (templates.Count > MaxTemplates)
        {
            throw new InvalidDataException($"RDCM can store up to {MaxTemplates} templates.");
        }
        var result = new List<ConnectionTemplate>(templates.Count);
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in templates)
        {
            if (template is null)
            {
                throw new InvalidDataException("The template file contains an empty entry.");
            }
            if (ConnectionTemplate.Validate(template) is { } issue)
            {
                throw new InvalidDataException(issue.Message);
            }
            var normalized = template with { Name = template.Name.Trim(), Group = template.Group.Trim() };
            if (!ids.Add(normalized.Id) || !names.Add(normalized.Name))
            {
                throw new InvalidDataException("Each template must have a distinct name and identifier.");
            }
            result.Add(normalized);
        }
        return result.OrderBy(template => template.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private sealed record TemplateDocument(int Version, ConnectionTemplate[] Templates);
}

internal sealed class TemplateSourceChangedException()
    : InvalidOperationException("Templates changed outside this window or could not be verified. Nothing was saved. Reopen Template Manager to load the current file.");
