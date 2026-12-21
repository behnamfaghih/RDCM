using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace RDCM;

public enum DuplicateKind
{
    None,
    /// <summary>Same computer, port and username.</summary>
    Exact,
    /// <summary>Same computer and port, different username.</summary>
    Similar
}

/// <summary>A saved (or earlier imported) profile that a candidate duplicates.</summary>
public sealed record DuplicateMatch(DuplicateKind Kind, ConnectionProfile Existing);

/// <summary>
/// The one duplicate identity shared by the import review and the connection editor (TD-02, A2): computer, port and
/// username. Computer names are trimmed, lower-cased and lose a trailing dot; IPv6 addresses compare in canonical form;
/// usernames compare case-insensitively. "user@domain" and "DOMAIN\user" stay different, because the NetBIOS domain
/// can't be inferred.
/// </summary>
public static class ProfileIdentity
{
    public static string HostKey(string? host, int port) => $"{NormalizeHost(host)}|{port.ToString(CultureInfo.InvariantCulture)}";

    public static string Key(string? host, int port, string? username) =>
        $"{HostKey(host, port)}|{(username ?? "").Trim().ToUpperInvariant()}";

    public static string Key(ConnectionProfile profile) => Key(profile.Host, profile.Port, profile.Username);

    public static DuplicateKind Compare(ConnectionProfile existing, ConnectionProfile candidate) =>
        Key(existing) == Key(candidate) ? DuplicateKind.Exact
        : HostKey(existing.Host, existing.Port) == HostKey(candidate.Host, candidate.Port) ? DuplicateKind.Similar
        : DuplicateKind.None;

    /// <summary>The first exact match, otherwise the first similar one. A profile never matches itself (same ID).</summary>
    public static DuplicateMatch? Find(ConnectionProfile candidate, IEnumerable<ConnectionProfile> existing)
    {
        DuplicateMatch? similar = null;
        foreach (var profile in existing)
        {
            if (profile.Id == candidate.Id) continue;
            switch (Compare(profile, candidate))
            {
                case DuplicateKind.Exact:
                    return new(DuplicateKind.Exact, profile);
                case DuplicateKind.Similar:
                    similar ??= new(DuplicateKind.Similar, profile);
                    break;
            }
        }
        return similar;
    }

    /// <summary>
    /// Every allowlisted field that differs, as "field: saved value, imported value". Values up to 80 characters are shown
    /// whole. When longer values only differ after their first 60 characters, both show the same excerpt starting 20
    /// characters before the first difference, and the row names that character, so the difference is always visible.
    /// </summary>
    public static IReadOnlyList<string> Differences(ConnectionProfile saved, ConnectionProfile incoming, string savedLabel = "saved",
        string incomingLabel = "imported")
    {
        string Row(string field, string before, string after)
        {
            var (a, b) = (before.Trim(), after.Trim());
            var common = 0;
            while (common < a.Length && common < b.Length && a[common] == b[common]) common++;
            var start = a.Length <= QuoteLimit && b.Length <= QuoteLimit || common < 60 ? 0 : common - 20;
            if (start > 0 && char.IsLowSurrogate(a[start])) start--;
            var at = start == 0 ? "" : $" — first difference at character {(common + 1).ToString(CultureInfo.InvariantCulture)}";
            return $"{field}: {savedLabel} {Quote(a, start)}, {incomingLabel} {Quote(b, start)}{at}";
        }
        var rows = new List<string>();
        if (!string.Equals(saved.Name.Trim(), incoming.Name.Trim(), StringComparison.Ordinal))
            rows.Add(Row("Name", saved.Name, incoming.Name));
        if (!string.Equals(saved.Host.Trim(), incoming.Host.Trim(), StringComparison.Ordinal))
            rows.Add(Row("Computer", saved.Host, incoming.Host));
        if (saved.Port != incoming.Port)
            rows.Add(Row("Port", saved.Port.ToString(CultureInfo.InvariantCulture), incoming.Port.ToString(CultureInfo.InvariantCulture)));
        if (!string.Equals(saved.Username.Trim(), incoming.Username.Trim(), StringComparison.Ordinal))
            rows.Add(Row("Username", saved.Username, incoming.Username));
        if (!string.Equals(Group(saved.Group), Group(incoming.Group), StringComparison.Ordinal))
            rows.Add(Row("Group", Group(saved.Group), Group(incoming.Group)));
        // B13: a gateway changes where the connection goes, so a duplicate that differs only there says so.
        if (saved.Gateway != incoming.Gateway)
            rows.Add(Row("RD Gateway", Gateway(saved.Gateway), Gateway(incoming.Gateway)));
        if (saved.ReconnectAttempts != incoming.ReconnectAttempts)
            rows.Add(Row("Maximum reconnect attempts", ProfileChangePlan.ReconnectLabel(saved.ReconnectAttempts),
                ProfileChangePlan.ReconnectLabel(incoming.ReconnectAttempts)));
        if (saved.WakeOnLan != incoming.WakeOnLan)
            rows.Add(Row("Wake-on-LAN", ProfileWakeOnLan.Describe(saved.WakeOnLan), ProfileWakeOnLan.Describe(incoming.WakeOnLan)));
        return rows;
    }

    private static string Gateway(ProfileGateway? gateway) => gateway is null ? "none" : gateway.Address +
        (gateway.BypassForLocalAddresses ? " (bypassed for local addresses)" : "") + (gateway.UseGatewaySignInForComputer ? " (sign-in shared)" : "");

    private static string Group(string? group) => string.IsNullOrWhiteSpace(group) ? "General" : group.Trim();

    private const int QuoteLimit = 80;

    private static string Quote(string text, int start)
    {
        if (text.Length == 0) return "(none)";
        if (start == 0) return $"“{(text.Length <= QuoteLimit ? text : $"{text[..(QuoteLimit - 1)]}…")}”";
        var end = Math.Min(text.Length, start + QuoteLimit - 1);
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
        return $"“…{text[start..end]}{(end < text.Length ? "…" : "")}”";
    }

    private static string NormalizeHost(string? host)
    {
        var text = (host ?? "").Trim();
        if (text.StartsWith('[') && text.EndsWith(']')) text = text[1..^1];
        if (text.Contains(':') && IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.ToString().ToLowerInvariant();
        return text.TrimEnd('.').ToLowerInvariant();
    }
}
