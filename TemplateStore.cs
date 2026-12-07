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

    public IReadOnlyList<ConnectionTemplate> Load()
    {
        RecoveredFromBackup = false;
        try { return Read(filePath) ?? []; }
        catch (InvalidDataException)
        {
            var backup = Read(BackupPath);
            if (backup is null)
            {
                throw;
            }
            RecoveredFromBackup = true;
            return backup;
        }
    }

    public void Save(IReadOnlyList<ConnectionTemplate> templates)
    {
        var normalized = Normalize(templates);
        Load(); // Refuse to replace an incompatible file and check whether the backup is in use.
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        Directory.CreateDirectory(directory);
        var temporaryPath = filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new TemplateDocument(CurrentVersion, normalized), Options);
                stream.Flush(flushToDisk: true);
            }
            if (RecoveredFromBackup)
            {
                TransientFileRetry.Run(() => File.Copy(filePath, filePath + $".corrupt-{Guid.NewGuid():N}", overwrite: false));
                TransientFileRetry.Run(() => File.Move(temporaryPath, filePath, overwrite: true));
            }
            else if (File.Exists(filePath))
            {
                TransientFileRetry.Run(() => File.Replace(temporaryPath, filePath, BackupPath));
            }
            else
            {
                TransientFileRetry.Run(() => File.Move(temporaryPath, filePath));
            }
            RecoveredFromBackup = false;
        }
        finally
        {
            TransientFileRetry.TryDelete(temporaryPath);
        }
    }

    private static ConnectionTemplate[]? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadForWorkspace(file);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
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
