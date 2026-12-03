namespace RDCM;

public sealed record ProfileChangeRow(string Profile, string Action, string Reason)
{
    public string AccessibleName => $"{Profile}. {Action}. {Reason}";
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
    internal IReadOnlyList<ConnectionProfile> Before { get; }
    internal IReadOnlyList<ConnectionProfile> After { get; }
    internal ProfileStore? SourceStore { get; set; }
    internal (string? Primary, string? Backup) SourceRevision { get; set; }

    private ProfileChangePlan(IReadOnlyList<ConnectionProfile> before, IReadOnlyList<ConnectionProfile> after,
        List<ProfileChangeRow> rows, string summary, bool canApply, bool isRestore, bool normalizeGroups = true)
    {
        Before = before.Select(profile => Copy(profile, normalizeGroups)).ToArray();
        After = after.Select(profile => Copy(profile, normalizeGroups)).ToArray();
        Rows = rows.AsReadOnly();
        Summary = summary;
        CanApply = canApply;
        IsRestore = isRestore;
    }

    public static ProfileChangePlan Import(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<ConnectionProfile?> incoming)
    {
        var ids = current.Select(profile => profile.Id).ToHashSet();
        var names = current.Select(profile => profile.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = current.ToList();
        var rows = new List<ProfileChangeRow>(incoming.Count);
        for (var index = 0; index < incoming.Count; index++)
        {
            var profile = incoming[index];
            var title = RowName(profile, index);
            var issue = InvalidReason(profile);
            if (issue is null && profile is not null)
            {
                issue = ids.Contains(profile.Id) ? "A profile with this identifier is already present."
                    : names.Contains(profile.Name.Trim()) ? "A profile with this name is already present." : null;
                if (issue is null)
                {
                    ids.Add(profile.Id);
                    names.Add(profile.Name.Trim());
                    result.Add(profile);
                }
            }
            rows.Add(issue is null
                ? new(title, "Add", $"Add this connection to {PreviewLabel(DisplayGroup(profile!.Group))}.{DescribeResources(profile.LocalResources)}{DescribeTags(profile.Tags)}")
                : new(title, "Skip", issue));
        }

        var added = result.Count - current.Count;
        return new(current, result, rows, $"{added} to add · {incoming.Count - added} to skip", added > 0, isRestore: false);
    }

    public static ProfileChangePlan Restore(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<ConnectionProfile?> saved)
    {
        var previous = current.ToDictionary(profile => profile.Id);
        var ids = new HashSet<Guid>();
        var result = new List<ConnectionProfile>(saved.Count);
        var rows = new List<ProfileChangeRow>();
        var added = 0;
        var replaced = 0;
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
                rows.Add(new(title, "Add", $"Bring back this connection in {PreviewLabel(DisplayGroup(profile.Group))}.{DescribeResources(profile.LocalResources)}{DescribeTags(profile.Tags)}"));
            }
            else if (DescribeReplacement(old, profile) is { } changes)
            {
                replaced++;
                rows.Add(new(title, "Replace", changes));
            }
            else
            {
                rows.Add(new(title, "Keep", "This connection already matches the recovery point."));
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
            rows.Add(new(PreviewLabel(profile.Name), "Remove", $"This connection is absent from the recovery point.{DescribeTags(profile.Tags)}"));
        }
        var hasChanges = added + replaced + removed > 0;
        var summary = hasChanges ? $"{added} to add · {replaced} to replace · {removed} to remove"
            : "Your profiles already match this recovery point.";
        return new(current, result, rows, summary, hasChanges, isRestore: true);
    }

    private static string? InvalidReason(ConnectionProfile? profile) =>
        profile is null ? "This entry does not contain a connection profile." : ProfileValidation.Validate(profile, [])?.Message;

    private static string RowName(ConnectionProfile? profile, int index) =>
        string.IsNullOrWhiteSpace(profile?.Name) ? $"Entry {index + 1}" : PreviewLabel(profile.Name);

    private static string PreviewLabel(string value) => value.Length <= 160 ? value : $"{value[..159]}…";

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
        return new(current, after, rows, $"{rows.Count} profiles affected", rows.Count > 0, isRestore: false,
            normalizeGroups: false);
    }

    private static ConnectionProfile Copy(ConnectionProfile profile, bool normalizeGroups)
    {
        var copy = profile.Copy();
        if (normalizeGroups) copy.Group = DisplayGroup(profile.Group);
        return copy;
    }

    private static string? DescribeReplacement(ConnectionProfile previous, ConnectionProfile saved)
    {
        var metadataChanges = DescribeResources(saved.LocalResources, previous.LocalResources ?? RdpLocalResources.Defaults) +
            DescribeTags(saved.Tags, previous.Tags, compare: true);
        var fields = new[]
        {
            previous.Name != saved.Name ? $"name (was {PreviewLabel(previous.Name)})" : null,
            previous.Host != saved.Host || previous.Port != saved.Port ? $"address ({previous.Address} → {saved.Address})" : null,
            previous.Username != saved.Username ? "username" : null,
            DisplayGroup(previous.Group) != DisplayGroup(saved.Group) ? "group" : null,
            previous.Notes != saved.Notes ? "notes" : null
        }.OfType<string>().ToArray();
        return fields.Length == 0
            ? (metadataChanges.Length == 0 ? null : metadataChanges.TrimStart())
            : $"Restore {string.Join(", ", fields)} from the recovery point.{metadataChanges}";
    }

    private static string DescribeTags(IReadOnlyList<string>? tags, IReadOnlyList<string>? previous = null, bool compare = false)
    {
        if (compare && (previous ?? []).SequenceEqual(tags ?? [], StringComparer.Ordinal)) return "";
        static string Display(IReadOnlyList<string>? list) => list is { Count: > 0 }
            ? string.Join(", ", list.Select(tag => $"“{tag}”")) : "none";
        return compare ? $" Tags: {Display(previous)} → {Display(tags)}."
            : tags is null ? "" : $" Tags: {Display(tags)}.";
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
