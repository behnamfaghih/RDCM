using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RDCM;

public sealed record SavedView(Guid Id, string Name, string Search, ConnectionListMode Mode)
{
    public const int MaxNameLength = 80;
    public const int MaxSearchLength = 2048;

    [JsonIgnore]
    public string ListLabel => Mode switch
    {
        ConnectionListMode.Favorites => "Favourites",
        ConnectionListMode.Recent => "Recent",
        _ => "All connections"
    };
    [JsonIgnore]
    public string SortLabel => Mode == ConnectionListMode.Recent ? "Most recent first" : "By group";
    [JsonIgnore]
    public string Summary => $"{ListLabel} · {SortLabel}";
    /// <summary>A16: a pinned view's help text: what opening it shows.</summary>
    [JsonIgnore]
    public string OpenHelp => Search.Length == 0 ? $"Opens this saved view: {Summary}" : $"Opens this saved view: {Search} · {Summary}";

    /// <summary>The name, which is what a list of views announces for an item (never the record's text).</summary>
    public override string ToString() => Name;

    public static string? Validate(SavedView view)
    {
        if (view.Id == Guid.Empty || !ProfileTags.HasVisibleLabel(view.Name) || view.Name.Trim().Length > MaxNameLength)
            return $"Enter a view name of up to {MaxNameLength} characters without control characters.";
        if (view.Search is null || view.Search.Length > MaxSearchLength || view.Search.Any(char.IsControl))
            return $"Enter a single-line search of up to {MaxSearchLength} characters.";
        if (!Enum.IsDefined(view.Mode)) return "Choose a connection list.";
        return SearchQuery.Parse(view.Search).Error;
    }
}

/// <summary>Local view definitions. Writes preserve a previous copy and refuse newer or externally changed data.</summary>
public sealed class SavedViewStore(string filePath)
{
    public const int MaxViews = 500;
    private const int Version = 1;
    private const int MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true
    };
    private static readonly JsonSerializerOptions StrictOptions = new(Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly object _gate = new();
    private readonly string _writeMutex = @"Global\RDCM.SavedViews." +
        Revision(Encoding.UTF8.GetBytes(Path.GetFullPath(filePath).ToUpperInvariant()))[..32];
    private (string? Primary, string? Backup)? _loadedRevision;
    internal string WorkspaceFilePath => filePath;
    public bool RecoveredFromBackup { get; private set; }
    private string BackupPath => filePath + ".bak";

    internal bool MatchesWorkspaceRevision(string? revision)
    {
        lock (_gate) return _loadedRevision is { Backup: null } loaded && loaded.Primary == revision;
    }

    public IReadOnlyList<SavedView> Load()
    {
        lock (_gate)
        {
            var state = ReadState();
            _loadedRevision = state.Revision;
            RecoveredFromBackup = state.Recovered;
            return state.Views;
        }
    }

    public void Save(IReadOnlyList<SavedView> views)
    {
        lock (_gate)
        {
            using var mutex = new Mutex(false, _writeMutex);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(1)))
                    throw new IOException("Another window is saving views.");
            }
            catch (AbandonedMutexException)
            {
                // Ownership transfers to this writer. The persisted revision is checked before writing.
            }
            try { SaveLocked(views); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private void SaveLocked(IReadOnlyList<SavedView> views)
    {
        var normalized = Normalize(views);
        var state = ReadState();
        if (_loadedRevision is { } known && known != state.Revision)
            throw new InvalidDataException("Saved views changed outside this window. Reopen Saved Views and try again.");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        var data = JsonSerializer.SerializeToUtf8Bytes(new Document(Version, normalized), Options);
        if (data.Length > MaxBytes) throw new InvalidDataException("Saved views exceed the local storage limit.");
        if (!state.Recovered && state.Revision.Primary is not null)
        {
            // An ordinary save refuses a backup this version can't safely replace, then rotates the previous primary into
            // the backup through the shared rotation: whatever is at the backup name when it commits is moved aside and
            // judged by its actual bytes, so a later version's backup written meanwhile is kept, never overwritten.
            RefuseNewerBackup();
            _loadedRevision = (WorkspaceFileWrite.Commit(filePath, state.Revision.Primary,
                () => new InvalidDataException("Saved views changed outside this window. Reopen Saved Views and try again."),
                () => data, rotation: new BackupRotation(BackupPath, HoldsNewerData,
                    () => $"{filePath}.newer-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json")), null);
            RecoveredFromBackup = false;
            return;
        }
        var temporary = filePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }

            TransientFileRetry.Run(() =>
            {
                if (ReadState().Revision != state.Revision)
                    throw new InvalidDataException("Saved views changed outside this window. Reopen Saved Views and try again.");
                if (state.Recovered && state.Revision.Primary is not null)
                    File.Replace(temporary, filePath, filePath + $".corrupt-{Guid.NewGuid():N}");
                else
                    File.Move(temporary, filePath);
            });
            _loadedRevision = (Revision(data), null);
            RecoveredFromBackup = false;
        }
        finally
        {
            TransientFileRetry.TryDelete(temporary);
        }
    }

    private State ReadState()
    {
        var primary = Read(filePath);
        try
        {
            if (primary is not null) return new(Parse(primary), (primary.Revision, null), false);
        }
        catch (InvalidDataException)
        {
            var backup = Read(BackupPath);
            if (backup is null) throw;
            return new(Parse(backup), (primary!.Revision, backup.Revision), true);
        }
        var previous = Read(BackupPath);
        return previous is null ? new([], (null, null), false)
            : new(Parse(previous), (null, previous.Revision), true);
    }

    // As before, a save is refused while the backup holds data this version can't safely replace. The message quotes
    // nothing from the file.
    private void RefuseNewerBackup()
    {
        var backup = Read(BackupPath);
        if (backup is null) return;
        if (backup.Data is null)
            throw new InvalidDataException("The saved views backup exceeds the storage limit. Move it to a safe location before replacing it.");
        if (HoldsNewerData(backup.Data))
            throw new NotSupportedException("The saved views backup holds data from a newer version of RDPlex, or data nested deeper " +
                "than this version reads. Open it with that version, or move it to a safe location, before saving here.");
    }

    // Judged on a backup's own bytes. Kept: a newer version or members, data over the size limit, and well-formed data
    // nested deeper than this version reads or damaged only beyond that depth (see StoredJson). A view file always has an
    // object root, so a well-formed file this version parses but rejects is ordinary damage and is replaced as before.
    private static bool HoldsNewerData(byte[] data)
    {
        if (data.Length > MaxBytes) return true;
        try
        {
            _ = Parse(new StoredFile(data, ""));
            return false;
        }
        catch (NotSupportedException) { return true; }
        catch (InvalidDataException)
        {
            var json = data.AsMemory();
            if (json.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            try
            {
                using (JsonDocument.Parse(json)) return false;
            }
            catch (JsonException) { return StoredJson.Classify(data) != StoredJson.Shape.Damaged; }
        }
    }

    private static StoredFile? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes)
                return new(null, $"oversized:{stream.Length}:{File.GetLastWriteTimeUtc(path).Ticks}");
            var data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            return new(data, Revision(data));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static SavedView[] Parse(StoredFile file)
    {
        if (file.Data is null) throw new InvalidDataException("The saved views file is too large.");
        try
        {
            var data = file.Data.AsMemory();
            if (data.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) data = data[3..];
            using var json = JsonDocument.Parse(data);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !StoredJson.TryGetMember(root, "Version", out var field) ||
                field.ValueKind != JsonValueKind.Number || !field.TryGetInt32(out var version) || version < 1)
                throw new InvalidDataException("The saved views file has an invalid version.");
            if (version != Version)
                throw new NotSupportedException("This saved views file needs a newer version of RDPlex.");
            Document? document;
            try
            {
                document = root.Deserialize<Document>(StrictOptions);
            }
            catch (JsonException)
            {
                // Otherwise valid data with members this version doesn't know came from a newer RDCM. Saving would
                // drop them. Damaged data still fails as invalid, so the backup can be used.
                var lenient = root.Deserialize<Document>(Options);
                _ = Normalize(lenient?.Views ?? throw new InvalidDataException("The saved views file does not contain a views list."));
                throw new NotSupportedException("This saved views file contains details from a newer version of RDPlex. Open it with that version.");
            }
            return Normalize(document?.Views ?? throw new InvalidDataException("The saved views file does not contain a views list."));
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The saved views file is invalid.");
        }
    }

    private static SavedView[] Normalize(IReadOnlyList<SavedView> views)
    {
        if (views.Count > MaxViews) throw new InvalidDataException($"RDPlex can save up to {MaxViews} views.");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<SavedView>(views.Count);
        foreach (var view in views)
        {
            if (view is null) throw new InvalidDataException("The saved views file contains an empty entry.");
            if (SavedView.Validate(view) is { } issue) throw new InvalidDataException(issue);
            if (!ids.Add(view.Id) || !names.Add(view.Name.Trim()))
                throw new InvalidDataException("Each saved view needs a distinct name and identifier.");
            result.Add(view with { Name = view.Name.Trim(), Search = view.Search.Trim() });
        }
        return result.OrderBy(view => view.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string Revision(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private sealed record StoredFile(byte[]? Data, string Revision);
    private sealed record State(SavedView[] Views, (string? Primary, string? Backup) Revision, bool Recovered);
    private sealed record Document(int Version, SavedView[] Views);
}
