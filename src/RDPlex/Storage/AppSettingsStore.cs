using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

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

    /// <summary>
    /// E2: the opt-in diagnostic log. Omitted while off (the default), so a default file keeps the 1.5.3 shape; 1.5.3 and
    /// older drop it on save, which turns the log off. Not part of workspace backups.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DiagnosticLogEnabled { get; set; }

    /// <summary>Group names (case-insensitive) collapsed in the connection list. Groups are expanded by default.</summary>
    public List<string> CollapsedGroups { get; set; } = [];

    /// <summary>Profile ids only; no connection details are duplicated here.</summary>
    public List<Guid> FavoriteProfileIds { get; set; } = [];

    /// <summary>Most recent first. Profile ids and timestamps only; never credentials.</summary>
    public List<RecentConnection> RecentConnections { get; set; } = [];

    /// <summary>A15: ask before connecting to a profile labelled Production. On by default; Settings turns it off.</summary>
    [JsonIgnore]
    public bool ConfirmProductionConnections { get; set; } = true;

    // TD-01 rule 1: saved only while turned off, so preferences that keep the default are written exactly as before.
    [JsonInclude, JsonPropertyName("ConfirmProductionConnections"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? StoredConfirmProductionConnections
    {
        get => ConfirmProductionConnections ? null : false;
        set => ConfirmProductionConnections = value ?? true;
    }

    /// <summary>The most connection dates kept; the newest are kept.</summary>
    public const int MaxConnectionDates = 20000;
    public const int MaxPinnedViews = 10;

    /// <summary>
    /// A18: when each connection last reached Connected, for every connection rather than only the
    /// <see cref="MaxRecentConnections"/> recent ones. Profile ids and timestamps only. Omitted until the first connection
    /// is recorded, so a default file keeps the 1.5.3 shape; 1.5.3 ignores it and drops it on save, after which dates are
    /// unknown again. Removing a connection keeps its date so Undo and restore still find it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RecentConnection>? ConnectionDates { get; set; }

    /// <summary>
    /// A18: since when <see cref="ConnectionDates"/> is complete; written and dropped together with it. A connection
    /// without a date has not been connected from RDCM since then. It starts at the first recorded connection and moves
    /// forward to the newest date dropped at <see cref="MaxConnectionDates"/>, so a dropped date is never mistaken for
    /// "not connected".
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ConnectionDatesSince { get; set; }

    /// <summary>
    /// A5: how the last attempt to connect to each saved connection ended, newest first, one per connection, at most
    /// <see cref="MaxConnectionDates"/>. Omitted until the first attempt is recorded, so a default file keeps its shape;
    /// 2.0 keeps a file with it as a newer copy, and 1.5.3 ignores it and drops it on save. Removing a connection keeps
    /// its entry so Undo still finds it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ConnectionAttempt>? LastAttempts { get; set; }

    /// <summary>
    /// A16: the saved views pinned to the sidebar, by id, in the order pinned, at most <see cref="MaxPinnedViews"/>.
    /// Omitted when none, so a default file keeps its shape; 2.0 keeps a file with it as a newer copy, and 1.5.3 ignores
    /// it and drops it on save. An id whose view no longer exists is ignored, and dropped the next time pins are saved.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? PinnedViews { get; set; }

    /// <summary>The most saved connections B11 reopens at startup.</summary>
    public const int MaxReopenedSessions = 20;

    /// <summary>
    /// B11: when RDCM starts, reopen the saved connections that had tabs when it last closed. Off by default and omitted
    /// while off, so a default file keeps its shape; 2.0 to 2.3.0 keep a file with it as a newer copy, and 1.5.3 ignores
    /// it and drops it on save. Part of workspace backups from 2.8 (I8).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReopenSessionsAtStartup { get; set; }

    /// <summary>
    /// B11: the saved connections that had tabs when RDCM last closed with <see cref="ReopenSessionsAtStartup"/> on, by
    /// profile id in tab order, at most <see cref="MaxReopenedSessions"/>. Profile ids only: never an address or a Quick
    /// Connect session. Omitted when none, and always while the option is off.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Guid>? LastSessions { get; set; }

    /// <summary>
    /// O1: Ctrl+Alt+arrow keys leave a windowed session instead of going to the remote computer. Off by default, as Windows
    /// has it from Windows 11 22H2, and omitted while off, so a default file keeps its shape; 2.0 to 2.7 keep a file with it
    /// as a newer copy. Part of workspace backups.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArrowKeysLeaveSession { get; set; }

    /// <summary>
    /// I3: when the last workspace backup from this PC was taken, for the menu and the backup window. The time only: never
    /// where the file is. Omitted until there is one, so a default file keeps its shape; 2.0 to 2.7 keep a file with it as
    /// a newer copy. It belongs to this PC, so a backup leaves it out.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastBackupAt { get; set; }

    /// <summary>B11: ids in tab order, without empty or repeated ids, at most the limit; none is null.</summary>
    public static List<Guid>? NormalizeSessions(IEnumerable<Guid>? ids) =>
        (ids ?? []).Where(id => id != Guid.Empty).Distinct().Take(MaxReopenedSessions).ToList() is { Count: > 0 } kept ? kept : null;

    /// <summary>A16: pins in order, without empty or repeated ids, at most the limit; none is null.</summary>
    public static List<Guid>? NormalizePins(IEnumerable<Guid>? ids) =>
        (ids ?? []).Where(id => id != Guid.Empty).Distinct().Take(MaxPinnedViews).ToList() is { Count: > 0 } pins ? pins : null;

    /// <summary>A5: records how an attempt ended as the connection's last attempt.</summary>
    public void RecordAttempt(Guid profileId, DateTimeOffset at, string outcome, string? failure) =>
        LastAttempts =
        [
            new ConnectionAttempt { ProfileId = profileId, At = at, Outcome = outcome, Failure = failure },
            .. (LastAttempts ?? []).Where(attempt => attempt.ProfileId != profileId).Take(MaxConnectionDates - 1)
        ];

    // Newest first, one per connection, at most MaxConnectionDates; none is written as no field.
    private static List<ConnectionAttempt>? NormalizeAttempts(IEnumerable<ConnectionAttempt?>? attempts)
    {
        var kept = (attempts ?? [])
            .OfType<ConnectionAttempt>()
            // An entry without a time (a hand edit) says nothing useful.
            .Where(attempt => attempt.ProfileId != Guid.Empty && !string.IsNullOrWhiteSpace(attempt.Outcome) && attempt.At != default)
            .OrderByDescending(attempt => attempt.At)
            .DistinctBy(attempt => attempt.ProfileId)
            .Take(MaxConnectionDates)
            .ToList();
        return kept.Count == 0 ? null : kept;
    }

    /// <summary>Records a connection in Recent and in the connection dates.</summary>
    public void RecordConnection(Guid profileId, DateTimeOffset connectedAt)
    {
        RecentConnections = RecentConnectionList.Record(RecentConnections, profileId, connectedAt);
        KeepConnectionDates(RecentConnectionList.Record(ConnectionDates ?? [], profileId, connectedAt, int.MaxValue));
    }

    // Newest first, one per profile, at most MaxConnectionDates. Dropping dates moves the start of complete history to
    // the newest dropped date; a start later than a kept date moves back to it.
    private void KeepConnectionDates(IEnumerable<RecentConnection?> dates)
    {
        var kept = RecentConnectionList.Normalize(dates, int.MaxValue);
        if (kept.Count == 0)
        {
            (ConnectionDates, ConnectionDatesSince) = (null, null);
            return;
        }
        if (kept.Count > MaxConnectionDates)
        {
            var newestDropped = kept[MaxConnectionDates].LastConnected;
            kept.RemoveRange(MaxConnectionDates, kept.Count - MaxConnectionDates);
            if (ConnectionDatesSince is not { } start || start < newestDropped) ConnectionDatesSince = newestDropped;
        }
        if (ConnectionDatesSince is not { } since || since > kept[^1].LastConnected) ConnectionDatesSince = kept[^1].LastConnected;
        ConnectionDates = kept;
    }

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
        // The dates and their start are kept together.
        KeepConnectionDates(ConnectionDates ?? []);
        LastAttempts = NormalizeAttempts(LastAttempts);
        PinnedViews = NormalizePins(PinnedViews);
        LastSessions = ReopenSessionsAtStartup ? NormalizeSessions(LastSessions) : null;
        MainWindow = MainWindow is { } placement && placement.HasPlausibleSize ? placement : null;
    }

    /// <summary>Drops favourite/recent references to profiles that no longer exist.</summary>
    public void PruneProfileReferences(IReadOnlySet<Guid> existingProfileIds)
    {
        FavoriteProfileIds = FavoriteProfileIds.Where(existingProfileIds.Contains).ToList();
        RecentConnections = RecentConnections.Where(recent => existingProfileIds.Contains(recent.ProfileId)).ToList();
    }
}

/// <summary>
/// A5: how an attempt to connect to a saved connection ended. The profile id, the time, the outcome and the failure
/// category only: never an address, a user name or a message.
/// </summary>
public sealed class ConnectionAttempt
{
    public const string Connected = "Connected";
    public const string Failed = "Failed";
    public const string ConnectionLost = "ConnectionLost";
    public const string Cancelled = "Cancelled";

    public Guid ProfileId { get; set; }
    public DateTimeOffset At { get; set; }
    public string Outcome { get; set; } = "";

    /// <summary>The failure category's name (<see cref="RdpFailureCategory"/>) for a failure or a lost connection.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Failure { get; set; }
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
    private static readonly JsonSerializerOptions StrictJsonOptions = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    // Newer: the file has members this version doesn't recognise. The next save keeps it aside unchanged.
    private enum SourceState { Unknown, Absent, Loaded, Newer, ReadFailed, Invalid, Unsupported, Changed }
    private SourceState _state;
    private string? _revision;

    public AppSettingsStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(DataLocation.Folder, "settings.json");
    }

    public string FilePath { get; }
    public string InvalidCopyPath => $"{FilePath}.invalid";
    internal string? PreservedInvalidPath { get; private set; }

    /// <summary>JSON path of the first preference this version doesn't recognise, or null.</summary>
    internal string? UnrecognisedField { get; private set; }

    /// <summary>The previous file the last save kept aside, unchanged, because it had unrecognised preferences.</summary>
    internal string? PreservedNewerDataPath { get; private set; }

    /// <summary>Where the next save will keep the current file, which has unrecognised preferences. Chosen when the file
    /// is read, so the startup notice can name it even when the only save happens as RDCM closes. Nothing is stored.</summary>
    internal string? PendingNewerDataPath { get; private set; }

    public AppSettings Load()
    {
        _state = SourceState.ReadFailed;
        _revision = null;
        PreservedInvalidPath = null;
        UnrecognisedField = null;
        PreservedNewerDataPath = null;
        PendingNewerDataPath = null;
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
            if (document.RootElement.ValueKind == JsonValueKind.Object && StoredJson.TryGetMember(document.RootElement, "Version", out _))
                throw new NotSupportedException("The preferences use an unsupported format.");
            var settings = Read(document.RootElement, out var unrecognised);
            settings.Normalize();
            UnrecognisedField = unrecognised;
            _state = unrecognised is null ? SourceState.Loaded : SourceState.Newer;
            PendingNewerDataPath = unrecognised is null ? null : NewerDataPath();
            return settings;
        }
        catch (JsonException exception)
        {
            _state = SourceState.Invalid;
            TryPreserveInvalidFile(bytes);
            // The reader's own message can quote member names from the file.
            throw ProfileStore.SafeJsonException(exception);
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
        // The replaced file is kept unchanged under a new name instead of being discarded. Moving it duplicates nothing.
        var newerCopy = _state == SourceState.Newer ? PendingNewerDataPath ??= NewerDataPath() : null;
        var privateCopy = newerCopy is null ? null : NewerDataPath();
        _revision = WorkspaceFileWrite.Commit(FilePath, _revision, Conflict,
            () => JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions),
            replaceBackup: privateCopy,
            checkedFile: invalidCopy, checkedRevision: _revision,
            beforeReplace: () =>
            {
                // The startup notice revealed this name. Refuse if another writer has since taken it.
                if (newerCopy is not null && File.Exists(newerCopy)) throw new SettingsSaveBlockedException("The original preferences filename is already in use. Choose another time to save or reopen RDPlex.");
            });
        _state = SourceState.Loaded;
        PreservedInvalidPath = null;
        PreservedNewerDataPath = privateCopy;
        if (privateCopy is not null && newerCopy is not null)
        {
            try
            {
                File.Move(privateCopy, newerCopy);
                PreservedNewerDataPath = newerCopy;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLog.Warning($"Original preferences retained as {Path.GetFileName(privateCopy)}.", exception);
            }
        }
        PendingNewerDataPath = null;
        UnrecognisedField = null;
        return true;
    });

    private string NewerDataPath() => $"{FilePath}.newer-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json";

    internal bool MatchesWorkspaceRevision(string? revision) =>
        (_state is SourceState.Absent or SourceState.Loaded or SourceState.Newer) && _revision == revision;

    private static AppSettings Read(JsonElement root, out string? unrecognisedField)
    {
        unrecognisedField = null;
        try
        {
            return Deserialize(root, StrictJsonOptions);
        }
        catch (JsonException strict)
        {
            var settings = Deserialize(root, null);
            unrecognisedField = strict.Path ?? "$";
            return settings;
        }

        static AppSettings Deserialize(JsonElement root, JsonSerializerOptions? options) =>
            root.Deserialize<AppSettings>(options) ?? throw new JsonException("The settings file must contain a JSON object.");
    }

    private SettingsSaveBlockedException Conflict()
    {
        _state = SourceState.Changed;
        return Blocked();
    }

    private SettingsSaveBlockedException Blocked() => new(_state switch
    {
        SourceState.ReadFailed => "RDPlex could not read the existing preferences. Reopen RDPlex to try again.",
        SourceState.Invalid => "RDPlex could not preserve the damaged preferences. Check file access and reopen RDPlex.",
        SourceState.Unsupported => "The preferences use an unsupported format. Reopen them with a compatible version of RDPlex.",
        _ => "Preferences changed outside RDPlex or could not be verified. Reopen RDPlex to load the current file."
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
