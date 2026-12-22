namespace RDCM;

/// <summary>What the user can choose for one flagged import row (A2). Nothing is ever overwritten or merged.</summary>
public enum ImportChoice
{
    Add,
    AddAsCopy,
    Skip
}

public sealed record ImportChoiceOption(ImportChoice Choice, string Label)
{
    public override string ToString() => Label;
}

public sealed record ProfileChangeRow(string Profile, string Action, string Reason)
{
    /// <summary>The choices for a flagged duplicate or name collision; empty when the row has a single outcome.</summary>
    public IReadOnlyList<ImportChoiceOption> Options { get; init; } = [];
    public ImportChoice? Choice { get; init; }
    /// <summary>Each differing allowlisted field, as "field: saved value, imported value".</summary>
    public IReadOnlyList<string> Comparison { get; init; } = [];
    public bool HasChoices => Options.Count > 1;
    public bool HasComparison => Comparison.Count > 0;
    /// <summary>For a connection that is simply added or removed: which one it is, instead of the same sentence on every row.</summary>
    public string? Line { get; init; }
    /// <summary>The text under the name.</summary>
    public string Shown => Line ?? Reason;

    public string AccessibleName => Comparison.Count == 0 ? $"{Profile}. {Action}. {Shown}"
        : $"{Profile}. {Action}. {Shown} {string.Join(". ", Comparison)}.";
}

/// <summary>What a reviewed plan does; the review dialog names its title and Apply button after it.</summary>
public enum ProfileChangeKind
{
    Import,
    Restore,
    TagChange,
    BulkEdit,
    BulkRemove,
    MoveToGroup,
    /// <summary>A20: puts back the profiles from before the last change; applied directly, never reviewed.</summary>
    Undo,
    ApplyTemplate,
    /// <summary>A18: the chosen fixes from a workspace check.</summary>
    WorkspaceCheck
}

/// <summary>A read-only review of a proposed change to the saved profile inventory.</summary>
public sealed class ProfileChangePlan
{
    private static readonly RdpResource[] ProfileResources =
        [RdpResource.Clipboard, RdpResource.Drives, RdpResource.Printers, RdpResource.Microphone];
    public IReadOnlyList<ProfileChangeRow> Rows { get; }
    public string Summary { get; }
    public bool CanApply { get; }
    public bool IsRestore { get; }
    public ProfileChangeKind Kind { get; private init; }

    /// <summary>A3: the profiles a bulk edit or removal changes; empty for other plans.</summary>
    internal IReadOnlyList<Guid> ChangedIds { get; private init; } = [];
    internal IReadOnlyList<ConnectionProfile> Before { get; }
    internal IReadOnlyList<ConnectionProfile> After { get; }
    internal ProfileStore? SourceStore { get; set; }
    internal (string? Primary, string? Backup) SourceRevision { get; set; }
    // Rebuilds the same import with other per-row choices; null for plans without choices.
    private Func<IReadOnlyDictionary<int, ImportChoice>, ProfileChangePlan>? _rebuild;
    private IReadOnlyDictionary<int, ImportChoice> _choices = new Dictionary<int, ImportChoice>();

    private ProfileChangePlan(IReadOnlyList<ConnectionProfile> before, IReadOnlyList<ConnectionProfile> after,
        List<ProfileChangeRow> rows, string summary, bool canApply, bool isRestore, bool normalizeGroups = true)
    {
        Before = before.Select(profile => Copy(profile, normalizeGroups)).ToArray();
        After = after.Select(profile => Copy(profile, normalizeGroups)).ToArray();
        Rows = rows.AsReadOnly();
        Summary = summary;
        CanApply = canApply;
        IsRestore = isRestore;
        Kind = isRestore ? ProfileChangeKind.Restore : ProfileChangeKind.Import;
    }

    public static ProfileChangePlan Import(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<ConnectionProfile?> incoming,
        string? unrecognisedField = null) =>
        Import(current.ToArray(), incoming.ToArray(), unrecognisedField, new Dictionary<int, ImportChoice>());

    /// <summary>
    /// RDCM JSON import keeps its 1.5.3 identifier skip (TD-02). A name already in use by the same configuration is
    /// skipped; a name already in use by a different configuration defaults to Skip and offers Add as copy, so a
    /// legitimate second profile is never silently dropped. Saved profiles are never changed.
    /// </summary>
    private static ProfileChangePlan Import(ConnectionProfile[] current, ConnectionProfile?[] incoming, string? unrecognisedField,
        IReadOnlyDictionary<int, ImportChoice> choices)
    {
        var ids = current.Select(profile => profile.Id).ToHashSet();
        var savedIds = ids.ToHashSet();
        var byName = new Dictionary<string, ConnectionProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in current) byName.TryAdd(profile.Name.Trim(), profile);
        var result = current.ToList();
        var rows = new List<ProfileChangeRow>(incoming.Length);
        var flagged = false;
        var kept = false;
        for (var index = 0; index < incoming.Length; index++)
        {
            var profile = incoming[index];
            var title = RowName(profile, index);
            var issue = InvalidReason(profile) ?? (ids.Contains(profile!.Id) ? "A connection with this identifier is already present." : null);
            if (issue is not null)
            {
                rows.Add(new(title, "Skip", issue));
                continue;
            }
            var details = $"{DescribeResources(profile!.LocalResources)}{DescribeTags(profile.Tags)}{DescribeAddedGateway(profile.Gateway)}" +
                DescribeAddedWake(profile.WakeOnLan);
            if (byName.TryGetValue(profile.Name.Trim(), out var named))
            {
                var saved = savedIds.Contains(named.Id);
                var where = saved ? "saved" : "in this import";
                var comparison = Compare(named, profile, saved);
                if (ProfileIdentity.Compare(named, profile) == DuplicateKind.Exact)
                {
                    rows.Add(new(title, "Skip",
                        $"A connection with this name and the same computer, port and username is already {where} as {Quoted(named.Name)}.{RdcmOnlyNote(named, saved)}")
                        { Comparison = comparison });
                    continue;
                }
                flagged = true;
                ImportChoiceOption[] options =
                [
                    new(ImportChoice.Skip, $"Skip — the name {Quoted(named.Name)} is already {where}"),
                    new(ImportChoice.AddAsCopy, "Add as copy with a unique name")
                ];
                var choice = Pick(choices, index, options, ImportChoice.Skip);
                if (choice == ImportChoice.Skip)
                {
                    rows.Add(new(title, "Skip",
                        $"A connection with this name but a different configuration is already {where} as {Quoted(named.Name)}. Choose Add as copy to keep both.{RdcmOnlyNote(named, saved)}")
                        { Options = options, Choice = choice, Comparison = comparison });
                    continue;
                }
                var copy = profile.Copy();
                copy.Name = ProfileValidation.CopyName(profile.Name, byName.Keys);
                ids.Add(copy.Id);
                byName.TryAdd(copy.Name.Trim(), copy);
                result.Add(copy);
                rows.Add(new(title, "Add as copy",
                    $"Add this connection to {PreviewLabel(ShownGroup(copy.Group))} as {Quoted(copy.Name)}, because {Quoted(named.Name)} is already {where} with a different configuration.{details}{RdcmOnlyNote(named, saved)}")
                    { Options = options, Choice = choice, Comparison = comparison });
                continue;
            }
            if (ChoseSkip(choices, index))
            {
                kept = true;
                rows.Add(KeptSkip(title));
                continue;
            }
            ids.Add(profile.Id);
            byName.TryAdd(profile.Name.Trim(), profile);
            result.Add(profile);
            rows.Add(new(title, "Add", $"Add this connection to {PreviewLabel(ShownGroup(profile.Group))}.{details}")
                { Line = Identify(profile) + AddedSettings(profile) });
        }

        var added = result.Count - current.Length;
        // Name the first unrecognised member only. Its value is never shown or imported.
        var note = unrecognisedField is null ? "" :
            $" · Some details aren't recognised by this version and won't be imported, such as {ProfileStore.DescribeField(unrecognisedField)}.";
        var choose = flagged ? " · Choose Skip or Add as copy for each name already in use." : "";
        var plan = new ProfileChangePlan(current, result, rows, $"{added} to add · {incoming.Length - added} to skip{choose}{note}", added > 0,
            isRestore: false);
        if (flagged || kept)
        {
            plan._choices = choices;
            plan._rebuild = next => Import(current, incoming, unrecognisedField, next);
        }
        return plan;
    }

    /// <summary>
    /// Reviews parsed .rdp files. Only allowlisted values were read; skipped files keep their reason. An exact duplicate
    /// (same computer, port and username) of a saved profile or an earlier row defaults to Skip and offers Add as copy;
    /// a similar one (same computer and port, different username) defaults to Add and offers Skip (TD-02, A2).
    /// </summary>
    public static ProfileChangePlan ImportRdp(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<RdpFileResult> files) =>
        ImportRdp(current.ToArray(), JoinSavedGroups(current, files), new Dictionary<int, ImportChoice>(), ImportNote(files));

    // What each kind of file in the import never applies, in the order .rdp, .rdg, mRemoteNG.
    private static string ImportNote(IReadOnlyList<RdpFileResult> files)
    {
        var notes = new List<string>();
        if (files.Count == 0 || files.Any(file => !file.FromRdg && !file.FromMremoteng)) notes.Add(RdpImportNote);
        if (files.Any(file => file.FromRdg)) notes.Add(RdgImportNote);
        if (files.Any(file => file.FromMremoteng)) notes.Add(MremotengImportNote);
        return string.Join(" ", notes);
    }

    // An imported group that differs from a saved group or parent only by case or spacing joins it, as Move to group and
    // Add several do; the parsed results aren't changed.
    private static RdpFileResult[] JoinSavedGroups(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<RdpFileResult> files)
    {
        var resolve = GroupPath.Resolver(current.Select(profile => profile.Group));
        return files.Select(file =>
        {
            if (file.Profile is not { } profile || resolve(profile.Group) is var group && group == profile.Group) return file;
            var joined = profile.Copy();
            joined.Group = group;
            return file with { Profile = joined };
        }).ToArray();
    }

    private const string RdpImportNote =
        "Passwords, sign-in, display and local resource settings in .rdp files are never applied.";

    /// <summary>A1b: what an .rdg import takes, and what it never applies.</summary>
    public const string RdgImportNote =
        "From .rdg files only server names, display names, stored ports and groups are imported; passwords, user names, " +
        "gateways, smart groups and every other RDCMan setting are never applied.";

    /// <summary>A12: what an mRemoteNG import takes, and what it never applies.</summary>
    public const string MremotengImportNote =
        "From mRemoteNG files only Remote Desktop connections are imported, with their names, computers, ports, user names, " +
        "descriptions, folders and RD Gateway; passwords and every other mRemoteNG setting are never applied.";

    /// <summary>
    /// A11: reviews new connections from a pasted list exactly as .rdp files are reviewed: duplicates, saved or in the
    /// list, get the same choices, entries that aren't computers are skipped with their reason, and names are made unique.
    /// </summary>
    public static ProfileChangePlan AddSeveral(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<HostListEntry> entries,
        string group, string username) =>
        AddSeveralTo(current, entries, GroupPath.Canonical(group, current.Select(profile => profile.Group)), username);

    // The group as an existing one is written when it differs only by case or spacing, as Move to group does.
    private static ProfileChangePlan AddSeveralTo(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<HostListEntry> entries,
        string group, string username) =>
        ImportRdp(current.ToArray(), entries.Select(entry => entry.Endpoint is { } endpoint
                ? new RdpFileResult(entry.Text, new ConnectionProfile
                {
                    Name = entry.Text, Host = endpoint.Host, Port = endpoint.Port, Group = group, Username = username
                }, null)
                : new RdpFileResult(entry.Text, null, entry.Problem)).ToArray(),
            new Dictionary<int, ImportChoice>(),
            $"Each new connection is in {Quoted(ShownGroup(group))}" +
            (username.Length > 0 ? $" with the user name {Quoted(username)}." : ".") + " Nothing is resolved or contacted.");

    private static ProfileChangePlan ImportRdp(ConnectionProfile[] current, RdpFileResult[] files,
        IReadOnlyDictionary<int, ImportChoice> choices, string note)
    {
        var ids = current.Select(profile => profile.Id).ToHashSet();
        var names = current.Select(profile => profile.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Keyed lookups keep a 1,000-file review linear; the first profile with a key wins, as in ProfileIdentity.Find.
        var savedExact = new Dictionary<string, ConnectionProfile>(StringComparer.Ordinal);
        var savedSimilar = new Dictionary<string, ConnectionProfile>(StringComparer.Ordinal);
        foreach (var profile in current)
        {
            savedExact.TryAdd(ProfileIdentity.Key(profile), profile);
            savedSimilar.TryAdd(ProfileIdentity.HostKey(profile.Host, profile.Port), profile);
        }
        var batchExact = new Dictionary<string, ConnectionProfile>(StringComparer.Ordinal);
        var batchSimilar = new Dictionary<string, ConnectionProfile>(StringComparer.Ordinal);
        var result = current.ToList();
        var rows = new List<ProfileChangeRow>(files.Length);
        var exactCount = 0;
        var similarCount = 0;
        var gatewayCount = 0;
        for (var index = 0; index < files.Length; index++)
        {
            var file = files[index];
            var profile = file.Profile;
            var issue = file.SkipReason ?? InvalidReason(profile) ??
                (ids.Contains(profile!.Id) ? "A connection with this identifier is already present." : null);
            if (issue is not null)
            {
                rows.Add(new(PreviewLabel(file.RowLabel ?? file.FileName), "Skip", issue));
                continue;
            }

            var candidate = profile!;
            var key = ProfileIdentity.Key(candidate);
            var hostKey = ProfileIdentity.HostKey(candidate.Host, candidate.Port);
            var kind = DuplicateKind.None;
            ConnectionProfile? existing = null;
            var saved = false;
            if (savedExact.TryGetValue(key, out var match)) (kind, existing, saved) = (DuplicateKind.Exact, match, true);
            else if (batchExact.TryGetValue(key, out match)) (kind, existing) = (DuplicateKind.Exact, match);
            else if (savedSimilar.TryGetValue(hostKey, out match)) (kind, existing, saved) = (DuplicateKind.Similar, match, true);
            else if (batchSimilar.TryGetValue(hostKey, out match)) (kind, existing) = (DuplicateKind.Similar, match);
            var where = saved ? "saved" : "in this import";
            // B13: a gateway named in a file is added only when chosen. Windows may sign in to that gateway with the
            // user's own Windows account, so an unknown file mustn't pick one by default.
            var gateway = candidate.Gateway;
            if (gateway is not null) gatewayCount++;
            IReadOnlyList<ImportChoiceOption> options = kind switch
            {
                DuplicateKind.Exact =>
                [
                    new(ImportChoice.Skip, $"Skip — already {where} as {Quoted(existing!.Name)}"),
                    new(ImportChoice.AddAsCopy, gateway is null ? "Add as copy with a unique name" : "Add as copy with its RD Gateway")
                ],
                DuplicateKind.Similar =>
                [
                    new(ImportChoice.Add, gateway is null ? "Add" : "Add with its RD Gateway"),
                    new(ImportChoice.Skip, $"Skip — similar to {Quoted(existing!.Name)}")
                ],
                _ when gateway is not null =>
                [
                    new(ImportChoice.Skip, "Skip — uses an RD Gateway named in the file"),
                    new(ImportChoice.Add, "Add with its RD Gateway")
                ],
                _ => []
            };
            if (kind == DuplicateKind.Exact) exactCount++;
            if (kind == DuplicateKind.Similar) similarCount++;
            var choice = kind switch
            {
                DuplicateKind.Exact => Pick(choices, index, options, ImportChoice.Skip),
                DuplicateKind.Similar => Pick(choices, index, options, gateway is null ? ImportChoice.Add : ImportChoice.Skip),
                _ => gateway is null ? ImportChoice.Add : Pick(choices, index, options, ImportChoice.Skip)
            };
            IReadOnlyList<string> comparison = existing is null ? [] : Compare(existing, candidate, saved);
            var rdcmOnly = existing is null ? "" : RdcmOnlyNote(existing, saved);
            var flag = kind switch
            {
                DuplicateKind.Exact => $"Already {where} as {Quoted(existing!.Name)} with the same computer, port and username.",
                DuplicateKind.Similar => $"Similar to {Quoted(existing!.Name)} {where}: same computer and port, different username.",
                _ => ""
            };
            if (choice == ImportChoice.Skip)
            {
                var next = kind switch
                {
                    DuplicateKind.Exact => gateway is null ? " Choose Add as copy to keep both." : " Choose Add as copy with its RD Gateway to keep both.",
                    DuplicateKind.Similar => gateway is null ? " Choose Add to keep both." : " Choose Add with its RD Gateway to keep both.",
                    _ => ""
                };
                var warning = gateway is null ? "" : $" {GatewayImportWarning(gateway)}";
                rows.Add(new(PreviewLabel(file.RowLabel ?? file.FileName), "Skip", $"{flag}{next}{warning}{rdcmOnly}".TrimStart())
                    { Options = options, Choice = choice, Comparison = comparison });
                continue;
            }

            var added = candidate.Copy();
            var described = file;
            if (names.Contains(added.Name.Trim()))
            {
                added.Name = ProfileValidation.CopyName(added.Name, names);
                described = file with { RenamedFrom = candidate.Name };
            }
            ids.Add(added.Id);
            names.Add(added.Name.Trim());
            batchExact.TryAdd(key, added);
            batchSimilar.TryAdd(hostKey, added);
            result.Add(added);
            var prefix = kind == DuplicateKind.None ? "" : $"{flag} ";
            rows.Add(new(PreviewLabel(added.Name), choice == ImportChoice.AddAsCopy ? "Add as copy" : "Add",
                $"{prefix}{DescribeRdp(described, added)}{rdcmOnly}")
                { Options = options, Choice = kind == DuplicateKind.None && gateway is null ? null : choice, Comparison = comparison });
        }

        var addedCount = result.Count - current.Length;
        var duplicates = exactCount + similarCount == 0 ? ""
            : $" · {exactCount} exact duplicate{(exactCount == 1 ? "" : "s")}, {similarCount} similar";
        var plan = new ProfileChangePlan(current, result, rows,
            $"{addedCount} to add · {files.Length - addedCount - files.Count(file => file.IsInformation)} to skip{duplicates} · {note}",
            addedCount > 0, isRestore: false);
        if (exactCount + similarCount + gatewayCount > 0)
        {
            plan._choices = choices;
            plan._rebuild = next => ImportRdp(current, files, next, note);
        }
        return plan;
    }

    /// <summary>
    /// The same review with a different choice for one flagged row. It stays bound to the reviewed source revision,
    /// so Apply still refuses it if the saved connections changed, and it never changes a saved profile.
    /// </summary>
    public ProfileChangePlan WithChoice(int row, ImportChoice choice)
    {
        if (_rebuild is null || row < 0 || row >= Rows.Count || Rows[row].Options.All(option => option.Choice != choice))
            throw new ArgumentException("This row doesn't offer that choice.", nameof(choice));
        var choices = new Dictionary<int, ImportChoice>(_choices) { [row] = choice };
        var plan = _rebuild(choices);
        plan.SourceStore = SourceStore;
        plan.SourceRevision = SourceRevision;
        return plan;
    }

    public bool HasChoices => _rebuild is not null;

    private static ImportChoice Pick(IReadOnlyDictionary<int, ImportChoice> choices, int index,
        IReadOnlyList<ImportChoiceOption> options, ImportChoice fallback) =>
        choices.TryGetValue(index, out var chosen) && options.Any(option => option.Choice == chosen) ? chosen : fallback;

    private static bool ChoseSkip(IReadOnlyDictionary<int, ImportChoice> choices, int index) =>
        choices.TryGetValue(index, out var chosen) && chosen == ImportChoice.Skip;

    private static readonly ImportChoiceOption[] KeptSkipOptions =
        [new(ImportChoice.Add, "Add"), new(ImportChoice.Skip, "Skip — as you chose")];

    // A row the reviewer explicitly skipped stays skipped when another row's choice removes its conflict (A2).
    private static ProfileChangeRow KeptSkip(string title) =>
        new(title, "Skip", "Skipped as you chose. After your other choices it no longer matches another connection; choose Add to include it.")
            { Options = KeptSkipOptions, Choice = ImportChoice.Skip };

    private static string Quoted(string name) => $"“{PreviewLabel(name.Trim())}”";

    private static IReadOnlyList<string> Compare(ConnectionProfile existing, ConnectionProfile incoming, bool saved) => saved
        ? ProfileIdentity.Differences(existing, incoming)
        : ProfileIdentity.Differences(existing, incoming, "earlier row", "this row");

    private static string RdcmOnlyNote(ConnectionProfile existing, bool saved) => saved
        ? $" Tags, favourites and local resources of {Quoted(existing.Name)} are not changed."
        : "";

    /// <summary>B13: why a file's RD Gateway isn't added unless the reviewer chooses it.</summary>
    internal static string GatewayImportWarning(ProfileGateway gateway) =>
        $"The file connects through RD Gateway “{PreviewLabel(gateway.Address)}”. Windows may sign in to that gateway with your " +
        "Windows account, so RDPlex adds this connection only when you choose to, if you trust the file and the gateway.";

    private static string DescribeRdp(RdpFileResult file, ConnectionProfile profile)
    {
        var text = new System.Text.StringBuilder(
            $"Add {PreviewLabel(profile.Address)} to {PreviewLabel(ShownGroup(profile.Group))} from “{PreviewLabel(file.FileName)}”.");
        if (profile.Username.Length > 0) text.Append($" Username: {PreviewLabel(profile.Username)}.");
        if (file.RenamedFrom is { } original) text.Append($" Named “{PreviewLabel(profile.Name)}” because “{PreviewLabel(original)}” is already in use.");
        if (file.PasswordDiscarded) text.Append(" A saved password was discarded unread.");
        if (file.NotApplied.Count > 0) text.Append($" Not applied, RDPlex keeps its own settings: {string.Join(", ", file.NotApplied)}.");
        if (file.Signed) text.Append(profile.Gateway is null
            ? " The file's signature isn't checked, because only the address and username are imported."
            : " The file's signature isn't checked, so who published the file and its RD Gateway isn't confirmed.");
        if (file.IgnoredCount > 0) text.Append($" {file.IgnoredCount} other setting(s) ignored.");
        if (file.Note is { } note) text.Append($" {note}");
        return text.ToString();
    }

    public static ProfileChangePlan Restore(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<ConnectionProfile?> saved)
    {
        var previous = current.ToDictionary(profile => profile.Id);
        var ids = new HashSet<Guid>();
        var result = new List<ConnectionProfile>(saved.Count);
        var rows = new List<ProfileChangeRow>();
        var added = 0;
        var replaced = 0;
        var kept = 0;
        var invalid = 0;
        for (var index = 0; index < saved.Count; index++)
        {
            var profile = saved[index];
            var title = RowName(profile, index);
            var issue = InvalidReason(profile);
            if (issue is null && profile is not null && !ids.Add(profile.Id))
            {
                issue = "The recovery point contains this identifier more than once.";
            }
            if (issue is not null)
            {
                invalid++;
                rows.Add(new(title, "Invalid", issue));
                continue;
            }

            result.Add(profile!);
            if (!previous.TryGetValue(profile!.Id, out var old))
            {
                added++;
                rows.Add(new(title, "Add", $"Bring back this connection in {PreviewLabel(ShownGroup(profile.Group))}.{DescribeResources(profile.LocalResources)}{DescribeTags(profile.Tags)}{DescribeAddedGateway(profile.Gateway)}{DescribeAddedWake(profile.WakeOnLan)}")
                    { Line = Identify(profile) + AddedSettings(profile) });
            }
            else if (DescribeReplacement(old, profile) is { } changes)
            {
                replaced++;
                rows.Add(new(title, "Replace", changes));
            }
            else
            {
                kept++;
                rows.Add(new(title, "Keep", "This connection already matches the recovery point.") { Line = Identify(profile) });
            }
        }

        if (invalid > 0)
        {
            return new(current, current, rows, $"{invalid} invalid entries · This recovery point cannot be applied.",
                canApply: false, isRestore: true);
        }
        var removed = 0;
        foreach (var profile in current.Where(profile => !ids.Contains(profile.Id)))
        {
            removed++;
            rows.Add(new(PreviewLabel(profile.Name), "Remove", $"This connection is absent from the recovery point.{DescribeTags(profile.Tags)}")
                { Line = Identify(profile) });
        }
        var hasChanges = added + replaced + removed > 0;
        var summary = hasChanges ? $"{added} to add · {replaced} to replace · {removed} to remove · {kept} to keep"
            : "Your connections already match this recovery point.";
        // What changes is read first; the connections that stay as they are follow.
        return new(current, result, [.. rows.OrderBy(row => row.Action == "Keep")], summary, hasChanges, isRestore: true);
    }

    /// <summary>A20 (TD-10): the restore of the in-memory list from before the last change, in its order and with its ids.</summary>
    internal static ProfileChangePlan Undo(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<ConnectionProfile> before)
    {
        var restore = Restore(current, before);
        return new(restore.Before, restore.After, [.. restore.Rows], restore.Summary, restore.CanApply, isRestore: true)
            { Kind = ProfileChangeKind.Undo };
    }

    private static string? InvalidReason(ConnectionProfile? profile) =>
        profile is null ? "This entry does not contain a connection." : ProfileValidation.Validate(profile, [])?.Message;

    private static string RowName(ConnectionProfile? profile, int index) =>
        string.IsNullOrWhiteSpace(profile?.Name) ? $"Entry {index + 1}" : PreviewLabel(profile.Name);

    private static string PreviewLabel(string value) => value.Length <= 160 ? value : $"{value[..159]}…";

    /// <summary>Address, group and tags in one line, as the connection list has them.</summary>
    private static string Identify(ConnectionProfile profile) => string.Join(" · ", new[]
    {
        PreviewLabel(profile.Address), PreviewLabel(ShownGroup(profile.Group)),
        profile.Tags is { Count: > 0 } tags ? string.Join(", ", tags) : null
    }.OfType<string>());

    /// <summary>What else comes with an added connection, so nothing is added unseen.</summary>
    private static string AddedSettings(ConnectionProfile profile) =>
        $"{DescribeResources(profile.LocalResources)}{DescribeAddedGateway(profile.Gateway)}{DescribeAddedWake(profile.WakeOnLan)}" is { Length: > 0 } settings
            ? $" ·{settings}" : "";

    private static string ShownGroup(string group) => string.IsNullOrWhiteSpace(group) ? "Ungrouped" : GroupPath.Shown(group);

    private static string DisplayGroup(string group) => string.IsNullOrWhiteSpace(group) ? "Ungrouped" : group;

    internal static ProfileChangePlan ChangeTags(IReadOnlyList<ConnectionProfile> current, string tag, string? replacement)
    {
        if (!ProfileTags.TryNormalizeName(tag, out var oldName) ||
            replacement is not null && !ProfileTags.TryNormalizeName(replacement, out replacement))
            throw new ArgumentException(ProfileTags.Limits);

        var sameTag = ProfileTags.Comparer.Equals(oldName, replacement);
        if (replacement is not null && !sameTag &&
            current.Any(profile => profile.Tags?.Contains(replacement, ProfileTags.Comparer) == true))
            throw new ArgumentException("That tag already exists. Choose another name.");

        var rows = new List<ProfileChangeRow>();
        var after = new ConnectionProfile[current.Count];
        for (var index = 0; index < current.Count; index++)
        {
            var profile = current[index];
            after[index] = profile;
            if (profile.Tags?.Contains(oldName, ProfileTags.Comparer) != true) continue;
            var updated = profile.Copy();
            updated.Tags = profile.Tags.Where(value => !ProfileTags.Comparer.Equals(value, oldName))
                .Concat(replacement is null ? [] : [replacement]).ToArray();
            var description = DescribeTags(updated.Tags, profile.Tags, compare: true);
            if (description.Length == 0) continue;
            after[index] = updated;
            rows.Add(new(PreviewLabel(profile.Name), replacement is null ? "Remove tag" : "Rename tag", description.TrimStart()));
        }
        return new(current, after, rows, $"{rows.Count} connections affected", rows.Count > 0, isRestore: false,
            normalizeGroups: false) { Kind = ProfileChangeKind.TagChange };
    }

    /// <summary>
    /// A3: one change applied to each selected profile. Values the edit doesn't set stay as each profile has them, so
    /// mixed values are kept. A selected profile that is no longer saved, or that the change would make invalid, is
    /// skipped with its reason. Saved data keeps its exact form: groups aren't normalised, and the only members a 1.5.3
    /// file lacks that it can add are a template's Display and Environment (A8), which the profile store's 1.7.0 and
    /// 1.9.0 checkpoints cover.
    /// </summary>
    internal static ProfileChangePlan BulkEdit(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected,
        BulkProfileEdit edit)
    {
        string? group = null;
        if (edit.Group is not null)
        {
            if (ConnectionProfile.ContainsLineBreak(edit.Group)) throw new ArgumentException("Group cannot contain line breaks.");
            group = edit.Group.Trim();
            if (group.Length == 0) group = "General";
        }
        string? username = null;
        if (edit.Username is not null)
        {
            if (ConnectionProfile.ContainsLineBreak(edit.Username)) throw new ArgumentException("Username cannot contain line breaks.");
            username = edit.Username.Trim();
        }
        var add = NormalizeTags(edit.AddTags);
        var remove = NormalizeTags(edit.RemoveTags);
        if (add.Any(tag => ProfileTags.Contains(remove, tag)))
            throw new ArgumentException("A tag can't be added and removed in the same change.");
        if (edit.Resources.Any(item => !ProfileResources.Contains(item.Key) || !Enum.IsDefined(item.Value)))
            throw new ArgumentException("Choose Default, Allow or Block for each local resource.");

        var wanted = selected.ToHashSet();
        var rows = new List<ProfileChangeRow>();
        var changed = new List<Guid>();
        var after = new ConnectionProfile[current.Count];
        var unchanged = 0;
        var skipped = 0;
        for (var index = 0; index < current.Count; index++)
        {
            var profile = current[index];
            after[index] = profile;
            if (!wanted.Remove(profile.Id)) continue;
            var updated = profile.Copy();
            if (group is not null) updated.Group = group;
            if (username is not null) updated.Username = username;
            if (add.Count + remove.Count > 0)
            {
                var tags = (profile.Tags ?? []).Where(tag => !ProfileTags.Contains(remove, tag)).Concat(add).ToArray();
                updated.Tags = tags.Length == 0 ? null : tags;
            }
            if (edit.Resources.Count > 0)
            {
                var resources = profile.LocalResources ?? RdpLocalResources.Defaults;
                foreach (var (resource, preference) in edit.Resources)
                {
                    resources = resource switch
                    {
                        RdpResource.Clipboard => resources with { Clipboard = preference },
                        RdpResource.Drives => resources with { Drives = preference },
                        RdpResource.Printers => resources with { Printers = preference },
                        _ => resources with { Microphone = preference }
                    };
                }
                // As the editor saves it: all defaults is no LocalResources member, so 1.5.3 reads the profile unchanged.
                updated.LocalResources = resources == RdpLocalResources.Defaults ? null : resources;
            }
            if (edit.Display is { } display) updated.Display = display;
            if (edit.Environment is { } environment) updated.Environment = environment;
            var title = PreviewLabel(profile.Name);
            if (ProfileValidation.Validate(updated, []) is { } issue)
            {
                skipped++;
                rows.Add(new(title, "Skip", $"Not changed: {issue.Message}"));
                continue;
            }
            var description = DescribeBulkEdit(profile, updated);
            if (description.Length == 0)
            {
                unchanged++;
                rows.Add(new(title, "Keep", "This connection already has these values."));
                continue;
            }
            after[index] = updated;
            changed.Add(profile.Id);
            rows.Add(new(title, "Change", description));
        }
        foreach (var _ in wanted)
        {
            skipped++;
            rows.Add(new("Selected connection", "Skip", "This connection is no longer saved, so it isn't changed."));
        }
        var summary = $"{changed.Count} to change · {unchanged} already match · {skipped} skipped · Open sessions stay connected; reconnect them to use the new values.";
        return new(current, after, rows, summary, changed.Count > 0, isRestore: false, normalizeGroups: false)
            { Kind = ProfileChangeKind.BulkEdit, ChangedIds = changed };
    }

    /// <summary>
    /// A17: moves the selected profiles to one group, as a bulk edit of the group only. A case or spacing variant of an
    /// existing group or parent joins that group (A9), so no near duplicate is made; the path stays one Group string.
    /// </summary>
    internal static ProfileChangePlan MoveToGroup(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected,
        string target)
    {
        if (!GroupPath.TryParseTarget(target, out var path, out var error)) throw new ArgumentException(error);
        path = GroupPath.Canonical(path, current.Select(profile => profile.Group));
        var plan = BulkEdit(current, selected, new BulkProfileEdit { Group = path });
        var moved = plan.ChangedIds.Count;
        var kept = plan.Rows.Count(row => row.Action == "Keep");
        var skipped = plan.Rows.Count - moved - kept;
        return new(plan.Before, plan.After, [.. plan.Rows],
            $"{moved} to move to “{PreviewLabel(path)}” · {kept} already there · {skipped} skipped · Open sessions stay connected.",
            plan.CanApply, isRestore: false, normalizeGroups: false)
            { Kind = ProfileChangeKind.MoveToGroup, ChangedIds = plan.ChangedIds, TargetGroup = path };
    }

    /// <summary>A17: the group a move reviewed; null for other plans.</summary>
    internal string? TargetGroup { get; private init; }

    /// <summary>
    /// A8: copies a template's values into the selected profiles, as a bulk edit (see <see cref="ConnectionTemplate.ToBulkEdit"/>).
    /// Values are copied once; the profiles don't follow later changes to the template. Nothing a template doesn't hold
    /// is cleared, and a username changes only through the row in this review that shows it.
    /// </summary>
    internal static ProfileChangePlan ApplyTemplate(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected,
        ConnectionTemplate template)
    {
        if (ConnectionTemplate.Validate(template) is { } issue) throw new ArgumentException(issue.Message);
        var plan = BulkEdit(current, selected, template.ToBulkEdit());
        var changed = plan.ChangedIds.Count;
        var kept = plan.Rows.Count(row => row.Action == "Keep");
        var skipped = plan.Rows.Count - changed - kept;
        return new(plan.Before, plan.After, [.. plan.Rows],
            $"Template “{PreviewLabel(template.Name)}”: {changed} to change · {kept} already match · {skipped} skipped · " +
            "Addresses, ports, names and notes aren't changed. Open sessions stay connected; reconnect them to use the new values.",
            plan.CanApply, isRestore: false, normalizeGroups: false)
            { Kind = ProfileChangeKind.ApplyTemplate, ChangedIds = plan.ChangedIds, TemplateName = template.Name };
    }

    /// <summary>A8: the template an apply reviewed; null for other plans.</summary>
    internal string? TemplateName { get; private init; }

    /// <summary>A3: removes the selected profiles. Open sessions stay connected; favourites and recents are cleaned by the caller.</summary>
    internal static ProfileChangePlan BulkRemove(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected)
    {
        var wanted = selected.ToHashSet();
        var rows = new List<ProfileChangeRow>();
        var removed = new List<Guid>();
        var after = new List<ConnectionProfile>(current.Count);
        foreach (var profile in current)
        {
            if (!wanted.Remove(profile.Id))
            {
                after.Add(profile);
                continue;
            }
            removed.Add(profile.Id);
            rows.Add(new(PreviewLabel(profile.Name), "Remove",
                $"Remove this saved connection from {PreviewLabel(ShownGroup(profile.Group))}. It leaves Favourites and Recent; an open session stays connected.{DescribeTags(profile.Tags)}")
                { Line = Identify(profile) });
        }
        foreach (var _ in wanted)
        {
            rows.Add(new("Selected connection", "Skip", "This connection is no longer saved, so there is nothing to remove."));
        }
        var summary = $"{removed.Count} to remove · {rows.Count - removed.Count} skipped · Open sessions stay connected.";
        return new(current, after, rows, summary, removed.Count > 0, isRestore: false, normalizeGroups: false)
            { Kind = ProfileChangeKind.BulkRemove, ChangedIds = removed };
    }

    /// <summary>A18: the profiles a workspace check's chosen fixes remove; empty for other plans.</summary>
    internal IReadOnlyList<Guid> RemovedIds { get; private init; } = [];
    /// <summary>A18: the saved views a workspace check's chosen fixes remove; empty for other plans.</summary>
    internal IReadOnlyList<Guid> RemovedViewIds { get; private init; } = [];
    /// <summary>Whether applying the plan writes the connections file; a workspace check may only remove saved views.</summary>
    internal bool ChangesProfiles => Kind != ProfileChangeKind.WorkspaceCheck || ChangedIds.Count + RemovedIds.Count > 0;

    /// <summary>
    /// A18: one row per workspace finding, each offering its fix or Keep. Removals default to Keep and tidy-ups to the
    /// fix. Saved data keeps its exact form: groups aren't normalised beyond the reviewed fix and no new member is
    /// written. A profile both edited and removed is removed. Nothing is written until the reviewed plan is applied.
    /// </summary>
    internal static ProfileChangePlan WorkspaceFix(IReadOnlyList<ConnectionProfile> current, WorkspaceCheckResult result) =>
        WorkspaceFix(current.ToArray(), result.Findings.ToArray(), result.Summary, new Dictionary<int, ImportChoice>());

    private static ProfileChangePlan WorkspaceFix(ConnectionProfile[] current, WorkspaceFinding[] findings, string summary,
        IReadOnlyDictionary<int, ImportChoice> choices)
    {
        var byId = new Dictionary<Guid, ConnectionProfile>(current.Length);
        foreach (var profile in current) byId.TryAdd(profile.Id, profile);
        var edits = new Dictionary<Guid, ConnectionProfile>();
        var removed = new HashSet<Guid>();
        var views = new List<Guid>();
        var rows = new List<ProfileChangeRow>(findings.Length);
        for (var index = 0; index < findings.Length; index++)
        {
            var finding = findings[index];
            ImportChoiceOption[] options = [new(ImportChoice.Add, finding.FixLabel), new(ImportChoice.Skip, "Keep as it is")];
            var choice = Pick(choices, index, options, finding.FixByDefault ? ImportChoice.Add : ImportChoice.Skip);
            var fix = choice == ImportChoice.Add;
            if (fix && finding.ViewId is { } view)
            {
                if (!views.Contains(view)) views.Add(view);
            }
            else if (fix && finding.ProfileId is { } id && byId.TryGetValue(id, out var profile))
            {
                if (finding.RemovesProfile) removed.Add(id);
                else
                {
                    if (!edits.TryGetValue(id, out var edited)) edits[id] = edited = profile.Copy();
                    if (finding.NewName is { } name) edited.Name = name;
                    if (finding.NewGroup is { } group) edited.Group = group;
                }
            }
            rows.Add(new($"{finding.Heading}: {PreviewLabel(finding.Item)}", fix ? finding.FixAction : "Keep", finding.Detail)
                { Options = options, Choice = choice });
        }

        var after = new List<ConnectionProfile>(current.Length);
        var changed = new List<Guid>();
        foreach (var profile in current)
        {
            if (removed.Contains(profile.Id)) continue;
            if (edits.TryGetValue(profile.Id, out var edited))
            {
                after.Add(edited);
                changed.Add(profile.Id);
            }
            else after.Add(profile);
        }
        // A view's findings share one removal, so it is counted once.
        var fixes = rows.Where((row, index) => row.Choice == ImportChoice.Add && findings[index].ViewId is null).Count() + views.Count;
        var total = findings.Count(finding => finding.ViewId is null) + findings.Select(finding => finding.ViewId).OfType<Guid>().Distinct().Count();
        var text = findings.Length == 0 ? summary : $"{fixes} of {total} fixes chosen · {summary}";
        var plan = new ProfileChangePlan(current, after, rows, text, changed.Count + removed.Count + views.Count > 0, isRestore: false,
            normalizeGroups: false)
            { Kind = ProfileChangeKind.WorkspaceCheck, ChangedIds = changed, RemovedIds = [.. removed], RemovedViewIds = views };
        if (findings.Length > 0)
        {
            plan._choices = choices;
            plan._rebuild = next => WorkspaceFix(current, findings, summary, ShareViewChoices(findings, choices, next));
        }
        return plan;
    }

    // A choice made on one finding of a saved view applies to all of that view's findings, which share its removal.
    private static IReadOnlyDictionary<int, ImportChoice> ShareViewChoices(WorkspaceFinding[] findings,
        IReadOnlyDictionary<int, ImportChoice> previous, IReadOnlyDictionary<int, ImportChoice> next)
    {
        var shared = new Dictionary<int, ImportChoice>(next);
        foreach (var (index, choice) in next)
        {
            if (previous.TryGetValue(index, out var before) && before == choice || findings[index].ViewId is not { } view) continue;
            for (var other = 0; other < findings.Length; other++)
                if (findings[other].ViewId == view) shared[other] = choice;
        }
        return shared;
    }

    private static IReadOnlyList<string> NormalizeTags(IReadOnlyList<string> values)
    {
        var tags = new List<string>(values.Count);
        foreach (var value in values)
        {
            if (!ProfileTags.TryNormalizeName(value, out var tag)) throw new ArgumentException(ProfileTags.Limits);
            if (!ProfileTags.Contains(tags, tag)) tags.Add(tag);
        }
        return tags;
    }

    private static string DescribeBulkEdit(ConnectionProfile before, ConnectionProfile after)
    {
        var text = new System.Text.StringBuilder();
        if (!string.Equals(before.Group, after.Group, StringComparison.Ordinal))
        {
            // Two spellings of one path read the same with room around the "/"; then they are shown as they are.
            var (from, to) = (ShownGroup(before.Group), ShownGroup(after.Group));
            text.Append(from == to ? $" Group: {PreviewLabel(before.Group)} → {PreviewLabel(after.Group)}." : $" Group: {PreviewLabel(from)} → {PreviewLabel(to)}.");
        }
        if (!string.Equals(before.Username, after.Username, StringComparison.Ordinal))
            text.Append($" Username: {UsernameLabel(before.Username)} → {UsernameLabel(after.Username)}.");
        text.Append(DescribeTags(after.Tags, before.Tags, compare: true));
        text.Append(DescribeResources(after.LocalResources, before.LocalResources ?? RdpLocalResources.Defaults));
        text.Append(DescribeDisplay(before.Display, after.Display));
        text.Append(DescribeEnvironment(before.Environment, after.Environment));
        return text.ToString().TrimStart();
    }

    // A8/A15: a restore brings back the environment too, so the 1.9.0 checkpoint can undo it.
    private static string DescribeEnvironment(string? previous, string? saved) =>
        string.Equals(previous, saved, StringComparison.Ordinal) ? ""
            : $" Environment: {PreviewLabel(previous ?? "none")} → {PreviewLabel(saved ?? "none")}.";

    // B7: a restore brings back the administrative session choice too, so the 2.1.0 checkpoint can undo it.
    private static string DescribeAdminSession(bool previous, bool saved) =>
        previous == saved ? "" : $" Administrative session: {(previous ? "on" : "off")} → {(saved ? "on" : "off")}.";

    // B13: likewise the RD Gateway, so the before-2.4.0 checkpoint can undo it.
    private static string DescribeGateway(ProfileGateway? previous, ProfileGateway? saved) =>
        previous == saved ? "" : $" RD Gateway: {GatewayLabel(previous)} → {GatewayLabel(saved)}.";

    // B10: likewise the maximum reconnect attempts, under the same checkpoint.
    private static string DescribeReconnectAttempts(int? previous, int? saved) =>
        previous == saved ? "" : $" Maximum reconnect attempts: {ReconnectLabel(previous)} → {ReconnectLabel(saved)}.";

    // A13: likewise Wake-on-LAN, so the before-2.5.0 checkpoint can undo it.
    private static string DescribeWakeOnLan(ProfileWakeOnLan? previous, ProfileWakeOnLan? saved) => previous == saved ? ""
        : $" Wake-on-LAN: {WakeLabel(previous)} → {WakeLabel(saved)}.";

    private static string WakeLabel(ProfileWakeOnLan? wake) =>
        wake is null ? "none" : $"“{PreviewLabel(ProfileWakeOnLan.Describe(wake))}”";

    internal static string ReconnectLabel(int? attempts) =>
        attempts?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "Remote Desktop's setting";

    // B13: an added connection's gateway, so a JSON import or a restore never adds one unseen.
    private static string DescribeAddedGateway(ProfileGateway? gateway) =>
        gateway is null ? "" : $" Connects through RD Gateway {GatewayLabel(gateway)}.";

    // A13: likewise an added connection's Wake-on-LAN, so where Wake would send is never added unseen.
    private static string DescribeAddedWake(ProfileWakeOnLan? wake) => wake is null ? "" : $" Wake-on-LAN {WakeLabel(wake)}.";

    private static string GatewayLabel(ProfileGateway? gateway) => gateway is null ? "none" : $"“{PreviewLabel(gateway.Address)}”" +
        (gateway.BypassForLocalAddresses ? ", bypassed for local addresses" : "") + (gateway.UseGatewaySignInForComputer ? ", sign-in shared" : "");

    private static string UsernameLabel(string username) => username.Length == 0 ? "none" : $"“{PreviewLabel(username)}”";

    private static ConnectionProfile Copy(ConnectionProfile profile, bool normalizeGroups)
    {
        var copy = profile.Copy();
        if (normalizeGroups) copy.Group = DisplayGroup(profile.Group);
        return copy;
    }

    private static string? DescribeReplacement(ConnectionProfile previous, ConnectionProfile saved)
    {
        var metadataChanges = DescribeResources(saved.LocalResources, previous.LocalResources ?? RdpLocalResources.Defaults) +
            DescribeTags(saved.Tags, previous.Tags, compare: true) + DescribeDisplay(previous.Display, saved.Display) +
            DescribeEnvironment(previous.Environment, saved.Environment) + DescribeAdminSession(previous.AdminSession, saved.AdminSession) +
            DescribeGateway(previous.Gateway, saved.Gateway) + DescribeReconnectAttempts(previous.ReconnectAttempts, saved.ReconnectAttempts) +
            DescribeWakeOnLan(previous.WakeOnLan, saved.WakeOnLan);
        var fields = new[]
        {
            previous.Name != saved.Name ? $"name from “{PreviewLabel(previous.Name)}” to “{PreviewLabel(saved.Name)}”" : null,
            previous.Host != saved.Host || previous.Port != saved.Port ? $"address from {previous.Address} to {saved.Address}" : null,
            previous.Username != saved.Username ? "username" : null,
            DisplayGroup(previous.Group) != DisplayGroup(saved.Group) ? "group" : null,
            previous.Notes != saved.Notes ? "notes" : null
        }.OfType<string>().ToArray();
        return fields.Length == 0
            ? (metadataChanges.Length == 0 ? null : metadataChanges.TrimStart())
            : $"Change {string.Join(", ", fields)}.{metadataChanges}";
    }

    private static string DescribeTags(IReadOnlyList<string>? tags, IReadOnlyList<string>? previous = null, bool compare = false)
    {
        if (compare && (previous ?? []).SequenceEqual(tags ?? [], StringComparer.Ordinal)) return "";
        static string Display(IReadOnlyList<string>? list) => list is { Count: > 0 }
            ? string.Join(", ", list.Select(tag => $"“{tag}”")) : "none";
        return compare ? $" Tags: {Display(previous)} → {Display(tags)}."
            : tags is null ? "" : $" Tags: {Display(tags)}.";
    }

    // B2: a restore must bring back display preferences too, so the 1.7.0 checkpoint can undo them.
    private static string DescribeDisplay(ProfileDisplay? previous, ProfileDisplay? saved)
    {
        previous = ProfileDisplay.Normalize(previous);
        saved = ProfileDisplay.Normalize(saved);
        return previous == saved ? "" : $" Display preferences for new tabs: {FormatDisplay(previous)} → {FormatDisplay(saved)}.";
    }

    private static string FormatDisplay(ProfileDisplay? display)
    {
        if (display is null) return "defaults";
        var parts = new List<string>();
        if (display.Width != 0 || display.Height != 0) parts.Add($"{display.Width} × {display.Height}");
        if (display.Scale != 0) parts.Add($"{display.Scale}%");
        if (display.StartFullScreen) parts.Add("start in full screen");
        if (display.WindowsKeys != WindowsKeyTarget.FullScreen)
        {
            parts.Add("Windows key combinations " + display.WindowsKeys switch
            {
                WindowsKeyTarget.Remote => "on the remote computer",
                WindowsKeyTarget.Local => "on this computer",
                _ => "set by a later version"
            });
        }
        if (display.Monitors != FullScreenMonitors.Current)
        {
            parts.Add(display.Monitors == FullScreenMonitors.All ? "full screen on all monitors" : "full screen monitors set by a later version");
        }
        return string.Join(", ", parts);
    }

    private static string DescribeResources(RdpLocalResources? saved, RdpLocalResources? previous = null)
    {
        var preferences = saved ?? RdpLocalResources.Defaults;
        var changes = new List<string>();
        foreach (var resource in ProfileResources)
        {
            var after = preferences.GetPreference(resource);
            var before = previous?.GetPreference(resource) ?? RedirectionPreference.Default;
            if (before == after)
            {
                continue;
            }
            var value = previous is null ? Format(resource, after) : $"{Format(resource, before)} → {Format(resource, after)}";
            changes.Add($"{RdpRedirection.Label(resource)}: {value}");
        }
        return changes.Count == 0 ? "" : $" Local resources ({string.Join(", ", changes)}).";
    }

    private static string Format(RdpResource resource, RedirectionPreference preference) =>
        resource == RdpResource.Drives && preference == RedirectionPreference.Allow ? "Allow all" : preference.ToString();
}
