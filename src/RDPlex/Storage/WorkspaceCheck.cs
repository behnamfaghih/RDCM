using System.Globalization;
using System.Net;

namespace RDCM;

/// <summary>A18: the six kinds of workspace finding, in the order the report lists them.</summary>
public enum WorkspaceFindingKind
{
    Duplicate,
    InvalidValue,
    UnusedTag,
    EmptyGroup,
    ViewMatchesNothing,
    NotConnectedRecently
}

/// <summary>
/// One workspace finding and the single fix the review offers for it. Text names connections, tags, groups and views,
/// except a value that contains a saved computer name, address or username: that is replaced by a neutral label, so
/// a computer name, address or username never appears.
/// </summary>
public sealed record WorkspaceFinding(WorkspaceFindingKind Kind, string Item, string Detail, string FixAction, string FixLabel,
    bool FixByDefault)
{
    /// <summary>The connection the fix changes or removes; null for a saved-view fix.</summary>
    internal Guid? ProfileId { get; init; }
    internal bool RemovesProfile { get; init; }
    internal string? NewName { get; init; }
    internal string? NewGroup { get; init; }
    /// <summary>The saved view the fix removes; null for a connection fix. Several findings can share one view.</summary>
    internal Guid? ViewId { get; init; }
    /// <summary>A label in the text replaces a value that contains a computer name, address or username.</summary>
    internal bool HidesName { get; init; }

    public string Heading => Kind switch
    {
        WorkspaceFindingKind.Duplicate => "Duplicate",
        WorkspaceFindingKind.InvalidValue => "Invalid value",
        WorkspaceFindingKind.UnusedTag => "Unused tag",
        WorkspaceFindingKind.EmptyGroup => "Empty group",
        WorkspaceFindingKind.ViewMatchesNothing => "View matches nothing",
        _ => "Not connected in 180 days"
    };
}

/// <summary>What the check reads. Everything is already in memory; nothing is loaded, resolved or contacted.</summary>
public sealed record WorkspaceCheckInput(IReadOnlyList<ConnectionProfile> Profiles, IReadOnlyList<SavedView> Views,
    IReadOnlyCollection<Guid> Favourites, IReadOnlyList<RecentConnection> Recents, DateTimeOffset Now)
{
    /// <summary>Saved views couldn't be read, so the view findings are left out and the summary says so.</summary>
    public bool ViewsUnavailable { get; init; }

    /// <summary>The date of each connection's last connection (<see cref="AppSettings.ConnectionDates"/>).</summary>
    public IReadOnlyList<RecentConnection> ConnectionDates { get; init; } = [];

    /// <summary>Start of the complete retained history in <see cref="ConnectionDates"/>, or null if unknown.</summary>
    public DateTimeOffset? ConnectionDatesSince { get; init; }
}

public sealed record WorkspaceCheckResult(IReadOnlyList<WorkspaceFinding> Findings, string Summary);

/// <summary>
/// A18: an on-demand, local, read-only check of the saved workspace. One pass with keyed lookups keeps 5,000 profiles
/// well under a second, and the cancellation token is checked throughout. It reads only data RDCM already keeps:
/// <list type="bullet">
/// <item>Duplicates: a later connection with the same computer, port and username as an earlier one (TD-02 identity).</item>
/// <item>Invalid values: a name another connection already uses (the editor refuses it), and a group with spaces or empty
/// parts around "/" or at its ends.</item>
/// <item>Unused tags and empty groups: every distinct tag: or group: filter of a saved view that no connection has or is
/// in. Tags and groups exist only as values on connections, so a reference from a view is the only place one can be
/// unused. The findings of one view share its single removal.</item>
/// <item>Views matching nothing: any other saved view that shows no connection in its list.</item>
/// <item>Not connected in 180 days: every connection is judged from its latest recorded date (Recent and
/// <see cref="AppSettings.ConnectionDates"/>), and flagged when that is 180 or more days ago. A connection without a
/// date is flagged only when RDCM's complete history (<see cref="AppSettings.ConnectionDatesSince"/>) began 180 or more
/// days ago; otherwise its date is unknown and it is counted, not flagged.</item>
/// </list>
/// Fixes are offered through the profile review: removals default to Keep, tidy-ups default to Fix.
/// </summary>
public static class WorkspaceCheck
{
    public const int StaleDays = 180;
    private const int CancellationStride = 256;

    public static WorkspaceCheckResult Run(WorkspaceCheckInput input, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var profiles = input.Profiles;
        var findings = new List<WorkspaceFinding>();
        var counts = new int[6];
        void Add(WorkspaceFinding finding)
        {
            findings.Add(finding);
            counts[(int)finding.Kind]++;
        }

        var identifiers = new Identifiers(profiles, cancellation);
        // A name that contains a computer name or username is shown by its position in the saved list instead.
        bool Hidden(int index) => identifiers.Reveals(profiles[index].Name);
        string ProfileItem(int index) => Hidden(index) ? $"Connection {index + 1} (name hidden)" : profiles[index].Name.Trim();
        string ProfileQuoted(int index) => Hidden(index) ? $"connection {index + 1} (name hidden)" : Quoted(profiles[index].Name);

        // Duplicates: the first connection with an identity is kept, as ProfileIdentity.Find picks the first.
        var firstByKey = new Dictionary<string, int>(profiles.Count, StringComparer.Ordinal);
        for (var index = 0; index < profiles.Count; index++)
        {
            if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
            var profile = profiles[index];
            var key = ProfileIdentity.Key(profile);
            if (firstByKey.TryAdd(key, index)) continue;
            var kept = firstByKey[key];
            Add(new(WorkspaceFindingKind.Duplicate, ProfileItem(index),
                $"Same computer, port and username as {ProfileQuoted(kept)}, which is kept. Removing it leaves Favourites and Recent; an open session stays connected.",
                "Remove", "Remove this duplicate", FixByDefault: false)
                { ProfileId = profile.Id, RemovesProfile = true, HidesName = Hidden(index) || Hidden(kept) });
        }

        // Invalid values: names the editor would refuse, and untidy group paths.
        var names = new HashSet<string>(profiles.Count, StringComparer.OrdinalIgnoreCase);
        var firstByName = new Dictionary<string, int>(profiles.Count, StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < profiles.Count; index++)
        {
            if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
            names.Add(profiles[index].Name.Trim());
        }
        for (var index = 0; index < profiles.Count; index++)
        {
            if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
            var profile = profiles[index];
            var name = profile.Name.Trim();
            if (!firstByName.TryAdd(name, index))
            {
                var renamed = ProfileValidation.CopyName(name, names);
                names.Add(renamed);
                var first = firstByName[name];
                var renameHidden = identifiers.Reveals(renamed);
                Add(new(WorkspaceFindingKind.InvalidValue, ProfileItem(index),
                    $"Another connection is already named {ProfileQuoted(first)}, and the editor won't save a duplicate name.",
                    "Rename", renameHidden ? "Rename as a copy (name hidden)" : $"Rename to {Quoted(renamed)}", FixByDefault: true)
                    { ProfileId = profile.Id, NewName = renamed, HidesName = Hidden(index) || Hidden(first) || renameHidden });
            }
            var group = profile.Group ?? "";
            var tidy = GroupPath.Normalize(group.Trim());
            if (tidy.Length > 0 && !string.Equals(tidy, group, StringComparison.Ordinal))
            {
                var hidden = identifiers.Reveals(group) || identifiers.Reveals(tidy);
                Add(new(WorkspaceFindingKind.InvalidValue, ProfileItem(index),
                    hidden ? "Its group (name hidden) has spaces or empty parts at its ends or around “/”."
                        : $"The group {Quoted(group)} has spaces or empty parts at its ends or around “/”.",
                    "Tidy group", hidden ? "Tidy the group (name hidden)" : $"Change the group to {Quoted(tidy)}", FixByDefault: true)
                    { ProfileId = profile.Id, NewGroup = tidy, HidesName = hidden || Hidden(index) });
            }
        }

        // Saved views: every distinct unused tag and empty group a view filters on; one removal covers them all.
        if (input.Views.Count > 0)
        {
            var tags = new HashSet<string>(ProfileTags.Catalog(profiles), ProfileTags.Comparer);
            var groups = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < profiles.Count; index++)
            {
                if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
                groups.Add(profiles[index].Group ?? "");
            }
            var favourites = input.Favourites as IReadOnlySet<Guid> ?? input.Favourites.ToHashSet();
            var recents = input.Recents.Select(recent => recent.ProfileId).ToHashSet();
            const string Outcome = " Removing the view doesn't change any connection.";
            for (var position = 0; position < input.Views.Count; position++)
            {
                cancellation.ThrowIfCancellationRequested();
                var view = input.Views[position];
                var query = SearchQuery.Parse(view.Search);
                var viewHidden = identifiers.Reveals(view.Name);
                var label = viewHidden ? $"number {position + 1} (name hidden)" : Quoted(view.Name);
                var unused = query.TagFilters.Where(tag => !tags.Contains(tag)).Distinct(ProfileTags.Comparer)
                    .Select(tag => (Kind: WorkspaceFindingKind.UnusedTag, Value: tag))
                    .Concat(query.GroupFilters.Where(filter => !groups.Any(group => GroupPath.IsWithin(group, filter)))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => (Kind: WorkspaceFindingKind.EmptyGroup, Value: path)))
                    .ToArray();
                var shared = unused.Length > 1 ? $" Removing the view covers all {unused.Length} of its findings." : "";
                foreach (var (kind, value) in unused)
                {
                    var tag = kind == WorkspaceFindingKind.UnusedTag;
                    var valueHidden = identifiers.Reveals(value);
                    var item = valueHidden ? $"{(tag ? "Tag" : "Group")} (name hidden)" : value;
                    Add(ViewFinding(kind, item, view, label, viewHidden || valueHidden, tag
                        ? $"The saved view {label} filters on this tag, but no connection has it, so the view shows nothing.{Outcome}{shared}"
                        : $"The saved view {label} filters on this group, but no connection is in it, so the view shows nothing.{Outcome}{shared}"));
                }
                if (unused.Length == 0 && !MatchesAny(view, query, profiles, favourites, recents, cancellation))
                {
                    Add(ViewFinding(WorkspaceFindingKind.ViewMatchesNothing, viewHidden ? $"Saved view {position + 1} (name hidden)" : view.Name.Trim(),
                        view, label, viewHidden, $"The saved view {label} shows no connection in {view.ListLabel}.{Outcome}"));
                }
            }
        }

        // Not connected in 180 days: every connection, from its latest recorded date.
        var lastConnected = new Dictionary<Guid, DateTimeOffset>();
        var dated = 0;
        foreach (var recent in input.Recents.Concat(input.ConnectionDates))
        {
            if (dated++ % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
            if (!lastConnected.TryGetValue(recent.ProfileId, out var known) || recent.LastConnected > known)
                lastConnected[recent.ProfileId] = recent.LastConnected;
        }
        var cutoff = input.Now.AddDays(-StaleDays);
        var since = input.ConnectionDatesSince;
        var judged = new HashSet<Guid>(profiles.Count);
        var undated = 0;
        for (var index = 0; index < profiles.Count; index++)
        {
            if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
            var profile = profiles[index];
            if (!judged.Add(profile.Id)) continue;
            string detail;
            if (lastConnected.TryGetValue(profile.Id, out var date))
            {
                if (date > cutoff) continue;
                detail = $"Last connected on {Date(date)}, {StaleDays} or more days ago.";
            }
            else if (since is { } start && start <= cutoff)
            {
                detail = $"No connection to this profile appears in the complete history retained since {Date(start)}, {StaleDays} or more days ago.";
            }
            else
            {
                undated++;
                continue;
            }
            Add(new(WorkspaceFindingKind.NotConnectedRecently, ProfileItem(index),
                $"{detail} Removing it leaves Favourites and Recent; an open session stays connected.",
                "Remove", "Remove this connection", FixByDefault: false)
                { ProfileId = profile.Id, RemovesProfile = true, HidesName = Hidden(index) });
        }

        var summary = findings.Count == 0 ? "No issues found." :
            $"{counts[0]} duplicate{Plural(counts[0])}, {counts[1]} invalid value{Plural(counts[1])}, {counts[2]} unused tag{Plural(counts[2])}, " +
            $"{counts[3]} empty group{Plural(counts[3])}, {counts[4]} view{Plural(counts[4])} matching nothing, {counts[5]} not connected in {StaleDays} days.";
        if (undated > 0)
        {
            summary += $" {undated} connection{(undated == 1 ? " has" : "s have")} no recorded connection date, so {(undated == 1 ? "it wasn't" : "they weren't")} judged against {StaleDays} days. " +
                (since is { } start ? $"RDPlex has recorded the date of every connection since {Date(start)}." : "RDPlex records the date of every connection from the next one on.");
        }
        if (findings.Any(finding => finding.HidesName))
            summary += " Names that contain a computer name, address or username are hidden; connections and views are numbered in their saved order.";
        if (input.ViewsUnavailable) summary += " Saved views couldn't be read, so they weren't checked.";
        cancellation.ThrowIfCancellationRequested();
        return new(findings, summary);
    }

    private static WorkspaceFinding ViewFinding(WorkspaceFindingKind kind, string item, SavedView view, string label, bool hidden, string detail) =>
        new(kind, item, detail, "Remove view", $"Remove the view {label}", FixByDefault: false) { ViewId = view.Id, HidesName = hidden };

    // As the connection list filters: the view's list first, then its search.
    private static bool MatchesAny(SavedView view, SearchQuery query, IReadOnlyList<ConnectionProfile> profiles,
        IReadOnlySet<Guid> favourites, HashSet<Guid> recents, CancellationToken cancellation)
    {
        for (var index = 0; index < profiles.Count; index++)
        {
            if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
            var profile = profiles[index];
            var favourite = favourites.Contains(profile.Id);
            var recent = recents.Contains(profile.Id);
            if (view.Mode == ConnectionListMode.Favorites && !favourite || view.Mode == ConnectionListMode.Recent && !recent) continue;
            if (ConnectionSearch.Matches(query, profile, favourite, recent)) return true;
        }
        return false;
    }

    private static string Date(DateTimeOffset date) =>
        date.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.CurrentCulture);

    private static string Plural(int count) => count == 1 ? "" : "s";

    private static string Quoted(string value)
    {
        value = value.Trim();
        return $"“{(value.Length <= 160 ? value : $"{value[..159]}…")}”";
    }

    /// <summary>
    /// Every saved computer name (whole, without brackets, and its first DNS label) and username (whole, and its account
    /// and domain parts). A displayed value reveals one when the identifier appears anywhere in it, ignoring case, even
    /// joined to other letters or digits ("Backupjdoe01"). Hiding too much is preferred to showing an identifier. Only
    /// the lengths saved identifiers have are tried, and each value is judged once. Parsing an address contacts nothing.
    /// </summary>
    private sealed class Identifiers
    {
        private readonly HashSet<string> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> _lookup;
        private readonly SortedSet<int> _lengths = [];
        private readonly Dictionary<string, bool> _judged = new(StringComparer.Ordinal);

        public Identifiers(IReadOnlyList<ConnectionProfile> profiles, CancellationToken cancellation)
        {
            for (var index = 0; index < profiles.Count; index++)
            {
                if (index % CancellationStride == 0) cancellation.ThrowIfCancellationRequested();
                var host = (profiles[index].Host ?? "").Trim();
                if (host.Length > 2 && host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
                Add(host);
                if (!IPAddress.TryParse(host, out _) && host.IndexOf('.') is > 0 and var dot) Add(host[..dot]);
                var username = (profiles[index].Username ?? "").Trim();
                Add(username);
                foreach (var part in username.Split('\\', '@')) Add(part.Trim());
            }
            _lookup = _values.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        private void Add(string value)
        {
            if (value.Length == 0 || !_values.Add(value)) return;
            _lengths.Add(value.Length);
        }

        public bool Reveals(string? text)
        {
            if (string.IsNullOrEmpty(text) || _values.Count == 0) return false;
            if (_judged.TryGetValue(text, out var known)) return known;
            var reveals = false;
            foreach (var length in _lengths)
            {
                if (length > text.Length || reveals) break;
                for (var start = 0; start + length <= text.Length; start++)
                {
                    if (!_lookup.Contains(text.AsSpan(start, length))) continue;
                    reveals = true;
                    break;
                }
            }
            _judged[text] = reveals;
            return reveals;
        }
    }
}
