using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RDCM;

public sealed record ConnectionTemplate(Guid Id, string Name, int Port, string Group)
{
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
    public bool RecoveredFromBackup { get; private set; }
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
        var normalized = Normalize(templates);
        if (_unsupported)
            throw new NotSupportedException("This template file needs a newer version of RDCM.");
        if (_loadAttempted && !_sourceKnown)
            throw new TemplateSourceChangedException();

        _primaryRevision = WorkspaceFileWrite.Commit(filePath, _primaryRevision, () => new TemplateSourceChangedException(),
            () => JsonSerializer.SerializeToUtf8Bytes(new TemplateDocument(CurrentVersion, normalized), Options),
            replaceBackup: RecoveredFromBackup ? filePath + $".corrupt-{Guid.NewGuid():N}" : BackupPath,
            checkedFile: RecoveredFromBackup ? BackupPath : null, checkedRevision: _backupRevision);
        _sourceKnown = true;
        _backupRevision = null;
        RecoveredFromBackup = false;
        return true;
    });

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
            throw new InvalidDataException("The template file is invalid.", exception);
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
