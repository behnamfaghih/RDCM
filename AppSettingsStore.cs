using System.IO;
using System.Text.Json;

namespace RDCM;

public sealed class AppSettings
{
    public const int MaxRecentConnections = 10;
    public const int MaxCollapsedGroups = 200;
    public const double DefaultSidebarWidth = 318;

    public string Appearance { get; set; } = "System";
    public double SidebarWidth { get; set; } = DefaultSidebarWidth;
    public bool SidebarCollapsed { get; set; }
    public bool CompactConnectionList { get; set; }
    public WindowPlacementSettings? MainWindow { get; set; }

    /// <summary>Group names (case-insensitive) collapsed in the connection list. Groups are expanded by default.</summary>
    public List<string> CollapsedGroups { get; set; } = [];

    /// <summary>Profile ids only; no connection details are duplicated here.</summary>
    public List<Guid> FavoriteProfileIds { get; set; } = [];

    /// <summary>Most recent first. Profile ids and timestamps only; never credentials.</summary>
    public List<RecentConnection> RecentConnections { get; set; } = [];

    /// <summary>Repairs values from older, hand-edited, or partially corrupted settings files.</summary>
    public void Normalize()
    {
        Appearance = Appearance is "System" or "Light" or "Dark" ? Appearance : "System";
        SidebarWidth = double.IsFinite(SidebarWidth) ? Math.Clamp(SidebarWidth, 240, 440) : DefaultSidebarWidth;
        CollapsedGroups = (CollapsedGroups ?? [])
            .Where(group => !string.IsNullOrWhiteSpace(group))
            .Select(group => group.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(MaxCollapsedGroups)
            .ToList();
        FavoriteProfileIds = (FavoriteProfileIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        RecentConnections = RecentConnectionList.Normalize(RecentConnections);
        MainWindow = MainWindow is { } placement && placement.HasPlausibleSize ? placement : null;
    }

    /// <summary>Drops favourite/recent references to profiles that no longer exist.</summary>
    public void PruneProfileReferences(IReadOnlySet<Guid> existingProfileIds)
    {
        FavoriteProfileIds = FavoriteProfileIds.Where(existingProfileIds.Contains).ToList();
        RecentConnections = RecentConnections.Where(recent => existingProfileIds.Contains(recent.ProfileId)).ToList();
    }
}

public sealed class RecentConnection
{
    public Guid ProfileId { get; set; }
    public DateTimeOffset LastConnected { get; set; }
}

public static class RecentConnectionList
{
    /// <summary>Moves (or adds) the profile to the top, without duplicates, keeping at most <paramref name="limit"/> entries.</summary>
    public static List<RecentConnection> Record(
        IEnumerable<RecentConnection> recents,
        Guid profileId,
        DateTimeOffset connectedAt,
        int limit = AppSettings.MaxRecentConnections) =>
        recents
            .Where(recent => recent.ProfileId != profileId)
            .Prepend(new RecentConnection { ProfileId = profileId, LastConnected = connectedAt })
            .Take(limit)
            .ToList();

    public static List<RecentConnection> Normalize(
        IEnumerable<RecentConnection?>? recents,
        int limit = AppSettings.MaxRecentConnections) =>
        (recents ?? [])
            .OfType<RecentConnection>()
            .Where(recent => recent.ProfileId != Guid.Empty)
            .OrderByDescending(recent => recent.LastConnected)
            .DistinctBy(recent => recent.ProfileId)
            .Take(limit)
            .ToList();
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private enum SourceState { Unknown, Absent, Loaded, ReadFailed, Invalid, Unsupported, Changed }
    private SourceState _state;
    private string? _revision;

    public AppSettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RDCM",
            "settings.json");
    }

    public string FilePath { get; }
    public string InvalidCopyPath => $"{FilePath}.invalid";
    internal string? PreservedInvalidPath { get; private set; }

    public AppSettings Load()
    {
        _state = SourceState.ReadFailed;
        _revision = null;
        PreservedInvalidPath = null;
        using var source = WorkspaceFileWrite.OpenIfPresent(FilePath);
        if (source is null)
        {
            _state = SourceState.Absent;
            return new AppSettings();
        }

        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        var bytes = buffer.ToArray();
        _revision = WorkspaceFileWrite.Revision(bytes);
        try
        {
            using var reader = new StreamReader(buffer);
            buffer.Position = 0;
            using var document = JsonDocument.Parse(reader.ReadToEnd());
            // The supported settings object is unversioned. A versioned envelope needs its own reader.
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("Version", out _))
                throw new NotSupportedException("The preferences use an unsupported format.");
            var settings = document.RootElement.Deserialize<AppSettings>()
                ?? throw new JsonException("The settings file must contain a JSON object.");
            settings.Normalize();
            _state = SourceState.Loaded;
            return settings;
        }
        catch (JsonException)
        {
            _state = SourceState.Invalid;
            TryPreserveInvalidFile(bytes);
            throw;
        }
        catch (NotSupportedException)
        {
            _state = SourceState.Unsupported;
            throw;
        }
    }

    public void Save(AppSettings settings) => WorkspaceFileWrite.Locked(FilePath, () =>
    {
        // A new store can initialize an absent file. The commit uses a no-overwrite move.
        if (_state is SourceState.ReadFailed or SourceState.Unsupported or SourceState.Changed ||
            _state == SourceState.Invalid && PreservedInvalidPath is null)
            throw Blocked();

        var invalidCopy = _state == SourceState.Invalid ? PreservedInvalidPath : null;
        _revision = WorkspaceFileWrite.Commit(FilePath, _revision, Conflict,
            () => JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions),
            checkedFile: invalidCopy, checkedRevision: _revision);
        _state = SourceState.Loaded;
        PreservedInvalidPath = null;
        return true;
    });

    internal bool MatchesWorkspaceRevision(string? revision) =>
        (_state is SourceState.Absent or SourceState.Loaded) && _revision == revision;

    private SettingsSaveBlockedException Conflict()
    {
        _state = SourceState.Changed;
        return Blocked();
    }

    private SettingsSaveBlockedException Blocked() => new(_state switch
    {
        SourceState.ReadFailed => "RDCM could not read the existing preferences. Reopen RDCM to try again.",
        SourceState.Invalid => "RDCM could not preserve the damaged preferences. Check file access and reopen RDCM.",
        SourceState.Unsupported => "The preferences use an unsupported format. Reopen them with a compatible version of RDCM.",
        _ => "Preferences changed outside RDCM or could not be verified. Reopen RDCM to load the current file."
    });

    private void TryPreserveInvalidFile(byte[] bytes)
    {
        var staged = $"{InvalidCopyPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var existing = WorkspaceFileWrite.ReadRevision(InvalidCopyPath);
            if (existing == _revision)
            {
                PreservedInvalidPath = InvalidCopyPath;
                return;
            }
            var destination = existing is null ? InvalidCopyPath : $"{InvalidCopyPath}-{Guid.NewGuid():N}";
            WorkspaceFileWrite.WriteDurably(staged, bytes);
            if (WorkspaceFileWrite.ReadRevision(staged) != _revision)
                throw new IOException("The preserved settings could not be verified.");
            File.Move(staged, destination);
            PreservedInvalidPath = destination;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("The unreadable settings file could not be preserved.", exception);
        }
        finally { TransientFileRetry.TryDelete(staged); }
    }
}

internal sealed class SettingsSaveBlockedException(string message) : InvalidOperationException(message);
