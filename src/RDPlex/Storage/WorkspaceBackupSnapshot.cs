using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RDCM;

internal enum BackupProblem { SourceChanged, InvalidWorkspace, Limit, LocalPath, DestinationExists, Write, Verification, Publication, PassphraseRequired, WrongPassphrase }

internal sealed class WorkspaceBackupException(BackupProblem problem, string message) : Exception(message)
{
    public BackupProblem Problem { get; } = problem;
}

internal sealed record BackupProfile(Guid Id, string Name, string Host, int Port, string Username, string Group,
    ImmutableArray<string> Tags, BackupLocalResources? LocalResources)
{
    private readonly string? _notes;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Notes
    {
        get => _notes;
        init => _notes = value ?? throw new JsonException("Notes must be text when present.");
    }

    /// <summary>
    /// D12: the exact notes, with "\n" line breaks, only for notes of several lines and only when Notes are included.
    /// Notes keeps the single-line form, as connections.json stores both (A14). Profiles schema 2.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MultilineNotes { get; init; }

    /// <summary>D11: the B2 display preferences, as connections.json stores them; absent when every value is the default. Profiles schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileDisplay? Display { get; init; }

    /// <summary>D11: the A15 environment label; absent when there is none. Profiles schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Environment { get; init; }

    /// <summary>D11: the B7 administrative-session choice; written only when on. Profiles schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AdminSession { get; init; }

    /// <summary>B13: the RD Gateway, as connections.json stores it; absent for a direct connection. Profiles schema 3.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileGateway? Gateway { get; init; }

    /// <summary>B10: the maximum reconnect attempts; absent to leave Remote Desktop's own setting. Profiles schema 3.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReconnectAttempts { get; init; }

    /// <summary>A13: Wake-on-LAN, as connections.json stores it; absent when not set. Profiles schema 4.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileWakeOnLan? WakeOnLan { get; init; }

    /// <summary>True when the payload, with or without Notes, has a member that only profiles schema 2 has.</summary>
    internal bool UsesSchema2(bool notesIncluded) =>
        notesIncluded && MultilineNotes is not null || Display is not null || Environment is not null || AdminSession;

    /// <summary>B13, B10: true when the payload has a member that only profiles schema 3 has.</summary>
    internal bool UsesSchema3 => Gateway is not null || ReconnectAttempts is not null;

    /// <summary>A13: true when the payload has the member that only profiles schema 4 has.</summary>
    internal bool UsesSchema4 => WakeOnLan is not null;

    public static BackupProfile Capture(ConnectionProfile source) =>
        new(source.Id, source.Name, source.Host, source.Port, source.Username, source.Group,
            source.Tags?.ToImmutableArray() ?? [], BackupLocalResources.From(source.LocalResources))
        {
            Notes = source.Notes is null ? null : ConnectionProfile.SingleLineNotes(source.Notes),
            MultilineNotes = source.HasMultilineNotes ? ConnectionProfile.NormalizeLineBreaks(source.Notes!) : null,
            Display = source.Display, Environment = source.Environment, AdminSession = source.AdminSession, Gateway = source.Gateway,
            ReconnectAttempts = source.ReconnectAttempts, WakeOnLan = source.WakeOnLan
        };

    /// <summary>The profile as RDCM loads it from connections.json, so a recovered payload means the same.</summary>
    internal ConnectionProfile ToNative() => new()
    {
        Id = Id, Name = Name, Host = Host, Port = Port, Username = Username, Group = Group, Tags = Tags,
        Notes = MultilineNotes ?? Notes ?? "", LocalResources = LocalResources?.ToNative(), Display = Display,
        Environment = Environment, AdminSession = AdminSession, Gateway = Gateway, ReconnectAttempts = ReconnectAttempts,
        WakeOnLan = WakeOnLan
    };
}

internal sealed record BackupLocalResources(RedirectionPreference Clipboard, RedirectionPreference Drives,
    RedirectionPreference Printers, RedirectionPreference Microphone)
{
    public static BackupLocalResources? From(RdpLocalResources? source) => source is null ? null :
        new(source.Clipboard, source.Drives, source.Printers, source.Microphone);

    public RdpLocalResources ToNative() => new()
    {
        Clipboard = Clipboard, Drives = Drives, Printers = Printers, Microphone = Microphone
    };
}

/// <summary>
/// A connection template as templates.json stores it. I8: Username, Tags, LocalResources, Display and Environment are
/// templates schema 2, each absent when the template doesn't set it; RDPlex 2.7 and older left them out of a backup.
/// </summary>
internal sealed record BackupTemplate(Guid Id, string Name, int Port, string Group)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Username { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<string>? Tags { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BackupLocalResources? LocalResources { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProfileDisplay? Display { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Environment { get; init; }

    /// <summary>True when the payload has a member that only templates schema 2 has.</summary>
    internal bool UsesSchema2 => Username is not null || Tags is not null || LocalResources is not null || Display is not null ||
                                 Environment is not null;

    public static BackupTemplate Capture(ConnectionTemplate source) => new(source.Id, source.Name, source.Port, source.Group)
    {
        Username = source.Username, Tags = source.Tags?.ToImmutableArray(), LocalResources = BackupLocalResources.From(source.LocalResources),
        Display = source.Display, Environment = source.Environment
    };

    /// <summary>The template as RDPlex loads it from templates.json, so a recovered payload means the same.</summary>
    internal ConnectionTemplate ToNative() => new(Id, Name, Port, Group)
    {
        Username = Username, Tags = Tags, LocalResources = LocalResources?.ToNative(), Display = Display, Environment = Environment
    };

    /// <summary>Whether the file holds exactly what templates.json would, so a restore reads it unchanged.</summary>
    internal bool IsAsStored(ConnectionTemplate native) =>
        string.Equals(native.Username, Username, StringComparison.Ordinal) &&
        (Tags is { } tags ? native.Tags is { } kept && tags.SequenceEqual(kept, StringComparer.Ordinal) : native.Tags is null) &&
        BackupLocalResources.From(native.LocalResources) == LocalResources && native.Display == Display &&
        string.Equals(native.Environment, Environment, StringComparison.Ordinal);
}

internal sealed record BackupSavedView(Guid Id, string Name, string Search, ConnectionListMode Mode);
internal sealed record BackupTemplates(int Version, ImmutableArray<BackupTemplate> Templates);
internal sealed record BackupSavedViews(int Version, ImmutableArray<BackupSavedView> Views);
internal sealed record BackupPreferences(string Appearance, bool CompactConnectionList, bool SidebarCollapsed,
    ImmutableArray<string> CollapsedGroups, ImmutableArray<Guid> FavoriteProfileIds)
{
    /// <summary>I8: the pinned saved views in their order, by id; absent when none. Every one is a view of this backup. Preferences schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<Guid>? PinnedViews { get; init; }

    /// <summary>I8: written, as false, only when RDPlex doesn't ask before connecting to Production, as settings.json has it. Preferences schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConfirmProductionConnections { get; init; }

    /// <summary>I8: the choice to reopen sessions at start-up; written only when on. Which sessions were open isn't in a backup. Preferences schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReopenSessionsAtStartup { get; init; }

    /// <summary>O1: the choice that Ctrl+Alt+arrow keys leave a session; written only when on. Preferences schema 2.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArrowKeysLeaveSession { get; init; }

    /// <summary>True when the payload has a member that only preferences schema 2 has.</summary>
    internal bool UsesSchema2 => PinnedViews is not null || ConfirmProductionConnections is not null || ReopenSessionsAtStartup || ArrowKeysLeaveSession;
}

internal sealed record WorkspaceBackupSnapshot(ImmutableArray<BackupProfile> Profiles, BackupTemplates Templates,
    BackupSavedViews SavedViews, BackupPreferences Preferences)
{
    public const int MaxProfiles = 50_000;
    public const int MaxNotesBytes = 256 * 1024;

    /// <summary>
    /// D11/D12: profiles schema 2 adds MultilineNotes, Display, Environment and AdminSession. A backup whose profiles
    /// payload has none of them is still written as schema 1, so RDCM 2.2 and older verify it as before. B13: schema 3
    /// adds Gateway (and B10 ReconnectAttempts); a backup without them is written as schema 2 or 1, so RDCM 2.3 (and older) verify it, and they refuse
    /// a schema 3 backup rather than restore its connections without their gateway. A13: schema 4 adds WakeOnLan in the same
    /// way, so RDCM 2.4 (and older) refuse a backup with it rather than restore its connections without it.
    /// </summary>
    public const int ProfilesSchemaVersion = 4;

    public int ProfilesSchema(bool notesIncluded) =>
        Profiles.Any(profile => profile.UsesSchema4) ? 4 : Profiles.Any(profile => profile.UsesSchema3) ? 3
            : Profiles.Any(profile => profile.UsesSchema2(notesIncluded)) ? 2 : 1;

    /// <summary>
    /// I8: schema 2 of the templates and of the preferences, written in the same way: only when one of their members is set,
    /// so a file without them is as RDPlex 2.7 and older write it. Those versions refuse a file with them.
    /// </summary>
    public const int TemplatesSchemaVersion = 2;
    public const int PreferencesSchemaVersion = 2;
    public int TemplatesSchema => Templates.Templates.Any(template => template.UsesSchema2) ? 2 : 1;
    public int PreferencesSchema => Preferences.UsesSchema2 ? 2 : 1;

    // The native profile editor does not cap these free-text fields. Bound their portable UTF-8 representation.
    public const int MaxTextBytes = 64 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public void Validate(bool notesIncluded, bool readingArchive, CancellationToken cancellation)
    {
        if (Profiles.IsDefault || Templates?.Version != 1 || Templates.Templates.IsDefault ||
            SavedViews?.Version != 1 || SavedViews.Views.IsDefault || Preferences is null ||
            Preferences.CollapsedGroups.IsDefault || Preferences.FavoriteProfileIds.IsDefault)
            throw Invalid("Workspace backup data is missing or uses an unsupported schema.");

        if (Profiles.Length > MaxProfiles || Templates.Templates.Length > TemplateStore.MaxTemplates ||
            SavedViews.Views.Length > SavedViewStore.MaxViews ||
            Preferences.CollapsedGroups.Length > AppSettings.MaxCollapsedGroups ||
            Preferences.FavoriteProfileIds.Length > MaxProfiles)
            throw new WorkspaceBackupException(BackupProblem.Limit, "The workspace exceeds RDPlex’s supported backup item limits.");

        var profileIds = new HashSet<Guid>();
        var profileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Profiles.Length; ++i)
        {
            cancellation.ThrowIfCancellationRequested();
            var profile = Profiles[i];
            if (profile is null || profile.Name is null || profile.Tags.IsDefault ||
                profile.Tags.Length > ProfileTags.MaxCount ||
                !profileIds.Add(profile.Id) || !profileNames.Add(profile.Name.Trim()))
                throw Invalid($"Connection {i + 1} is invalid or has a duplicate name or identifier. Check your connections.");
            if ((readingArchive || notesIncluded) && (profile.Notes is not null) != notesIncluded)
                throw Invalid("The connection Notes do not match the backup’s Notes setting.");

            CheckText(profile.Name);
            CheckText(profile.Username);
            CheckText(profile.Group);
            if (notesIncluded) CheckText(profile.Notes, MaxNotesBytes);
            if (profile.MultilineNotes is { } lines)
            {
                // Only with Notes in a backup file, only for several lines, and always matching the single-line Notes beside it.
                // Without Notes they aren't written, so they aren't checked either: excluding Notes still backs up a long note.
                if (readingArchive && !notesIncluded) throw Invalid("The connection Notes do not match the backup’s Notes setting.");
                if (notesIncluded)
                {
                    CheckText(lines, MaxNotesBytes);
                    if (!lines.Contains('\n') || lines.Contains('\r') ||
                        !string.Equals(ConnectionProfile.SingleLineNotes(lines), profile.Notes, StringComparison.Ordinal))
                        throw Invalid($"Connection {i + 1} has multi-line Notes that don't match its Notes.");
                }
            }
            if (profile.Environment is not null) CheckText(profile.Environment);
            foreach (var tag in profile.Tags)
                CheckText(tag, ProfileTags.MaxLength * 4);
            // Display and Environment must be exactly what connections.json would hold, so a restore reads them unchanged.
            // Sizes are kept as connections.json keeps them; a new tab falls back to the default for a size it can't use.
            var native = profile.ToNative();
            if (ProfileValidation.Validate(native, []) is not null ||
                !profile.Tags.SequenceEqual(native.Tags ?? [], StringComparer.Ordinal) ||
                !Equals(native.Display, profile.Display) ||
                !string.Equals(native.Environment, profile.Environment, StringComparison.Ordinal) ||
                native.Gateway != profile.Gateway || native.ReconnectAttempts != profile.ReconnectAttempts || native.WakeOnLan != profile.WakeOnLan)
                throw Invalid($"Connection {i + 1} is invalid. Check your connections before backing up.");
        }

        var favouriteIds = new HashSet<Guid>();
        foreach (var favourite in Preferences.FavoriteProfileIds)
            if (!profileIds.Contains(favourite) || !favouriteIds.Add(favourite))
                throw Invalid("A Favourite does not refer to a unique connection in this workspace. Check your Favourites and try again.");

        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Preferences.CollapsedGroups)
        {
            CheckText(group);
            if (string.IsNullOrWhiteSpace(group) || group != group.Trim() || !groups.Add(group))
                throw Invalid("A collapsed group in the workspace preferences is invalid.");
        }
        if (Preferences.Appearance is not ("System" or "Light" or "Dark"))
            throw Invalid("The workspace appearance preference is invalid.");

        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var template in Templates.Templates)
        {
            cancellation.ThrowIfCancellationRequested();
            if (template is null || template.Name is null || template.Group is null ||
                template.Name != template.Name.Trim() || template.Group != template.Group.Trim() ||
                !ids.Add(template.Id) || !names.Add(template.Name.Trim()) || template.Tags is { IsDefaultOrEmpty: true } ||
                template.ToNative() is var native && (ConnectionTemplate.Validate(native) is not null || !template.IsAsStored(native)))
                throw Invalid("A connection template is invalid or duplicated. Open Manage connection templates and check the list.");
            CheckText(template.Name);
            CheckText(template.Group);
            if (template.Username is not null) CheckText(template.Username);
            foreach (var tag in template.Tags ?? []) CheckText(tag, ProfileTags.MaxLength * 4);
        }

        ids.Clear();
        names.Clear();
        foreach (var view in SavedViews.Views)
        {
            cancellation.ThrowIfCancellationRequested();
            if (view is null || view.Name is null || !ids.Add(view.Id) || !names.Add(view.Name.Trim()) ||
                view.Name != view.Name.Trim() || view.Search != view.Search?.Trim() ||
                SavedView.Validate(new(view.Id, view.Name, view.Search, view.Mode)) is not null)
                throw Invalid("A Saved View is invalid or duplicated. Open Saved Views and check the list.");
            CheckText(view.Name);
            CheckText(view.Search);
        }

        // The ids are those of the views now. Settings that are at their default aren't written, as in settings.json.
        if (Preferences.PinnedViews is { } pins &&
            (pins.IsDefaultOrEmpty || pins.Length > AppSettings.MaxPinnedViews || pins.Distinct().Count() != pins.Length || !pins.All(ids.Contains)))
            throw Invalid("A pinned view does not refer to a unique saved view in this workspace. Open Saved Views and check the list.");
        if (Preferences.ConfirmProductionConnections is true)
            throw Invalid("The workspace preferences are invalid.");
    }

    private static void CheckText(string? value, int maxBytes = MaxTextBytes)
    {
        if (value is null) throw Invalid("A required workspace backup value is missing.");
        try
        {
            if (StrictUtf8.GetByteCount(value) > maxBytes)
                throw new WorkspaceBackupException(BackupProblem.Limit, "A workspace value exceeds the backup size limit. Check long text or try excluding Notes.");
        }
        catch (EncoderFallbackException)
        {
            throw Invalid("The workspace contains invalid text. Fix the affected entry before backing up.");
        }
    }

    internal static WorkspaceBackupException Invalid(string message) => new(BackupProblem.InvalidWorkspace, message);
}
