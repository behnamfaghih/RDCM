namespace RDCM;

/// <summary>How a command treats a selection of several connections (A3). Every registered command has one.</summary>
public enum MultiSelectionBehaviour
{
    /// <summary>The command doesn't use the connection selection.</summary>
    NotSelectionBased,
    /// <summary>The command needs exactly one selected connection and is unavailable, with a reason, for several.</summary>
    SingleOnly,
    /// <summary>The command acts on every selected connection, through the review and a recovery point.</summary>
    AllSelected
}

/// <summary>
/// A3: what a bulk edit changes. A null or empty member keeps each selected profile's own value, so mixed values stay
/// mixed unless the user sets them. Nothing here is a credential: a username is the sign-in name only.
/// </summary>
public sealed record BulkProfileEdit
{
    /// <summary>The new group, or null to keep each profile's group. Blank becomes "General", as in the editor.</summary>
    public string? Group { get; init; }

    /// <summary>The new username, or null to keep each profile's username. Empty clears it.</summary>
    public string? Username { get; init; }

    public IReadOnlyList<string> AddTags { get; init; } = [];
    public IReadOnlyList<string> RemoveTags { get; init; } = [];

    /// <summary>Local resource preferences to set; a resource that isn't listed keeps each profile's preference.</summary>
    public IReadOnlyDictionary<RdpResource, RedirectionPreference> Resources { get; init; } =
        new Dictionary<RdpResource, RedirectionPreference>();

    /// <summary>A8: display preferences to set from a template, or null to keep each profile's own.</summary>
    public ProfileDisplay? Display { get; init; }

    /// <summary>A8: the environment to set from a template, or null to keep each profile's own. Never cleared this way.</summary>
    public string? Environment { get; init; }

    public bool IsEmpty => Group is null && Username is null && AddTags.Count == 0 && RemoveTags.Count == 0 && Resources.Count == 0 &&
        Display is null && Environment is null;
}

/// <summary>What the selected profiles share. A null value means the selection is mixed.</summary>
public sealed record SharedProfileValues(
    string? Group,
    string? Username,
    IReadOnlyDictionary<RdpResource, RedirectionPreference?> Resources,
    IReadOnlyList<string> CommonTags,
    IReadOnlyList<string> AnyTags)
{
    public static SharedProfileValues From(IReadOnlyList<ConnectionProfile> profiles)
    {
        static string? Shared(IEnumerable<string> values)
        {
            var distinct = values.Distinct(StringComparer.Ordinal).Take(2).ToArray();
            return distinct.Length == 1 ? distinct[0] : null;
        }
        var resources = new Dictionary<RdpResource, RedirectionPreference?>();
        foreach (var resource in ProfileSelection.BulkResources)
        {
            var values = profiles.Select(profile => (profile.LocalResources ?? RdpLocalResources.Defaults).GetPreference(resource))
                .Distinct().Take(2).ToArray();
            resources[resource] = values.Length == 1 ? values[0] : null;
        }
        var any = ProfileTags.Catalog(profiles);
        var common = any.Where(tag => profiles.All(profile => ProfileTags.Contains(profile.Tags, tag))).ToArray();
        return new(Shared(profiles.Select(profile => profile.Group)), Shared(profiles.Select(profile => profile.Username)),
            resources, common, any);
    }
}

public static class ProfileSelection
{
    /// <summary>The local resources a profile saves, in the editor's order.</summary>
    public static readonly RdpResource[] BulkResources =
        [RdpResource.Clipboard, RdpResource.Drives, RdpResource.Printers, RdpResource.Microphone];

    /// <summary>The "N selected" text the connection list announces when more than one connection is selected.</summary>
    public static string Announcement(int count) => count > 1 ? $"{count} selected" : "";

    /// <summary>Why a single-connection command can't run for the current selection, or null when it can.</summary>
    public static string? SingleOnlyReason(int count) => count switch
    {
        0 => "Select a connection first.",
        1 => null,
        _ => $"{count} connections are selected. Select one connection for this command."
    };

    /// <summary>Why a command for every selected connection can't run, or null when it can.</summary>
    public static string? AllSelectedReason(int count, int minimum = 1) => count >= minimum ? null
        : minimum <= 1 ? "Select a connection first."
        : "Select two or more connections with Ctrl or Shift to edit them together.";

    /// <summary>A4: connecting to more new tabs than this at once asks first.</summary>
    public const int BulkConnectLimit = 10;

    /// <summary>D3: the connections in a group and in the groups inside it, in their order.</summary>
    public static IReadOnlyList<ConnectionProfile> InGroup(IEnumerable<ConnectionProfile> profiles, string path) =>
        profiles.Where(profile => GroupPath.IsWithin(profile.Group, path)).ToArray();

    public static bool NeedsBulkConfirmation(int newTabs) => newTabs > BulkConnectLimit;

    /// <summary>A4: what connecting to several connections did, for the status bar.</summary>
    public static string BulkConnectSummary(string what, int opened, int alreadyOpen, int notConnected) =>
        (opened == 0 ? $"No new tabs for {what}" : $"Opened {opened} tab{(opened == 1 ? "" : "s")} for {what}") +
        (alreadyOpen > 0 ? $", {alreadyOpen} already open" : "") +
        (notConnected > 0 ? $", {notConnected} not connected" : "") + ".";
}
