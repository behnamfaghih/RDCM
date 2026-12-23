using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace RDCM;

/// <summary>Parsed once per search. Free text and supported qualifiers all narrow the same result set.</summary>
public sealed class SearchQuery
{
    public static readonly SearchQuery Empty = new([], [], null);

    private readonly string[] _terms;
    private readonly Filter[] _filters;
    private enum Field { Text, Tag, Group, Environment, Favourite, Recent, Host, Port }
    private readonly record struct Filter(Field Field, string Value, int Port, bool Flag);

    private SearchQuery(string[] terms, Filter[] filters, string? error)
    {
        _terms = terms;
        _filters = filters;
        UsesFavourites = filters.Any(filter => filter.Field == Field.Favourite);
        UsesRecents = filters.Any(filter => filter.Field == Field.Recent);
        Error = error;
    }

    public IReadOnlyList<string> Terms => _terms;
    public string? Error { get; }
    /// <summary>What a filter takes, when its value isn't one of them and is looked for as ordinary text.</summary>
    public string? Hint { get; private init; }
    public bool HasFilters => _filters.Length > 0;
    public bool UsesFavourites { get; }
    public bool UsesRecents { get; }
    public bool IsEmpty => _terms.Length == 0 && !HasFilters && Error is null;
    /// <summary>A18: the normalised values of the tag: filters, in the order typed.</summary>
    internal IEnumerable<string> TagFilters => _filters.Where(filter => filter.Field == Field.Tag).Select(filter => filter.Value);
    /// <summary>A18: the values of the group: filters, as typed.</summary>
    internal IEnumerable<string> GroupFilters => _filters.Where(filter => filter.Field == Field.Group).Select(filter => filter.Value);

    public static SearchQuery Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Empty;
        if (!text.Contains(':') && !text.Contains('"'))
            return new(text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), [], null);

        var terms = new List<string>();
        var filters = new List<Filter>();
        string? hint = null;
        var index = 0;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }
            var start = index;
            while (index < text.Length && text[index] is not (':' or '"') && !char.IsWhiteSpace(text[index])) index++;
            var field = index < text.Length && text[index] == ':' ? ReadField(text.AsSpan(start, index - start)) : Field.Text;
            index = field == Field.Text ? start : index + 1;
            var value = ReadToken(text, ref index);
            if (value is null) return Invalid("Close the quotation marks to search.");
            if (field == Field.Text)
            {
                if (value.Length != 0) terms.Add(value);
                continue;
            }
            if (field == Field.Environment)
            {
                // I6: up to 2.7 env: was ordinary text, and saved views may hold any. What names no environment still is.
                if (EnvironmentNamed(value) is { } environment) filters.Add(new(field, environment, 0, false));
                else
                {
                    terms.Add(text[start..(start + 4)] + value);
                    hint = "The env filter takes production, staging, test, development or none.";
                }
                continue;
            }
            if (string.IsNullOrWhiteSpace(value)) return Invalid("Enter a value after the filter name.");

            var port = 0;
            var flag = false;
            if (field == Field.Tag && !ProfileTags.TryNormalizeName(value, out value))
                return Invalid("Enter a valid value for the tag filter.");
            if (field == Field.Port && (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                port is < 1 or > 65535))
                return Invalid("Enter a port between 1 and 65535 for the port filter.");
            if (field is Field.Favourite or Field.Recent && !bool.TryParse(value, out flag))
                return Invalid("Use true or false for favourite and recent filters.");
            filters.Add(new(field, value, port, flag));
        }
        return new([.. terms], [.. filters], null) { Hint = hint };
    }

    /// <summary>The start of a name is enough, so the list narrows while it's typed. No two start alike.</summary>
    private static string? EnvironmentNamed(string text) => string.IsNullOrWhiteSpace(text) ? null :
        ProfileEnvironment.Choices.FirstOrDefault(name => name.StartsWith(text.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A tag such as env:production, which the same words found up to 2.7.</summary>
    private static bool IsEnvironmentTag(string tag, string environment) =>
        tag.StartsWith("env:", StringComparison.OrdinalIgnoreCase) && EnvironmentNamed(tag[4..]) == environment;

    private static SearchQuery Invalid(string message) => new([], [], message);

    private static Field ReadField(ReadOnlySpan<char> name) => name.ToString().ToLowerInvariant() switch
    {
        "tag" => Field.Tag, "group" => Field.Group, "env" => Field.Environment, "fav" => Field.Favourite,
        "recent" => Field.Recent, "host" => Field.Host, "port" => Field.Port, _ => Field.Text
    };

    private static string? ReadToken(string text, ref int index)
    {
        var start = index;
        while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '"') index++;
        if (index == text.Length || text[index] != '"') return text[start..index];

        var value = new StringBuilder();
        value.Append(text.AsSpan(start, index - start));
        var quoted = false;
        while (index < text.Length && (quoted || !char.IsWhiteSpace(text[index])))
        {
            var character = text[index++];
            if (character == '"') quoted = !quoted;
            else if (character == '\\' && quoted && index < text.Length && text[index] is '\\' or '"')
                value.Append(text[index++]);
            else value.Append(character);
        }
        return quoted ? null : value.ToString();
    }

    internal static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    internal bool Fits(ConnectionProfile profile, bool favourite, bool recent) =>
        Fits(profile.Host, profile.Port, profile.Group, profile.Tags, profile.Environment, favourite, recent);

    internal bool Fits(string host, int port, string group, IReadOnlyList<string>? tags, string? environment, bool favourite, bool recent)
    {
        if (Error is not null) return false;
        foreach (var filter in _filters)
        {
            var matches = filter.Field switch
            {
                Field.Tag => ProfileTags.Contains(tags, filter.Value),
                // A9: a group matches its children too; flat names still need the whole name.
                Field.Group => GroupPath.IsWithin(group, filter.Value),
                Field.Environment => ProfileEnvironment.ToChoice(ProfileEnvironment.Normalize(environment)) == filter.Value ||
                    tags?.Any(tag => IsEnvironmentTag(tag, filter.Value)) == true,
                Field.Favourite => favourite == filter.Flag,
                Field.Recent => recent == filter.Flag,
                Field.Host => host.Contains(filter.Value, StringComparison.OrdinalIgnoreCase),
                Field.Port => port == filter.Port,
                _ => false
            };
            if (!matches) return false;
        }
        return true;
    }

    public bool Matches(params ReadOnlySpan<string?> fields) => Matches(fields, null);

    internal bool Matches(ReadOnlySpan<string?> fields, IReadOnlyList<string>? tags)
    {
        if (Error is not null) return false;
        foreach (var term in _terms)
        {
            var found = false;
            foreach (var field in fields)
            {
                if (field?.Contains(term, StringComparison.OrdinalIgnoreCase) == true)
                {
                    found = true;
                    break;
                }
            }
            if (!found && tags is not null)
            {
                for (var index = 0; index < tags.Count && !found; index++)
                    found = tags[index].Contains(term, StringComparison.OrdinalIgnoreCase);
            }
            if (!found) return false;
        }
        return true;
    }

    public int Score(string title, params ReadOnlySpan<string?> secondary) => Score(title, secondary, null);

    internal int Score(string title, ReadOnlySpan<string?> secondary, IReadOnlyList<string>? tags)
    {
        if (Error is not null) return 0;
        var total = 0;
        foreach (var term in _terms)
        {
            var best = ScoreField(title, term, 100, 70, 40);
            foreach (var field in secondary)
                best = Math.Max(best, ScoreField(field, term, 25, 20, 10));
            if (tags is not null)
            {
                for (var index = 0; index < tags.Count; index++)
                    best = Math.Max(best, ScoreField(tags[index], term, 25, 20, 10));
            }
            if (best == 0) return 0;
            total += best;
        }
        return Math.Max(total, 1);
    }

    private static int ScoreField(string? field, string term, int prefix, int wordStart, int contains)
    {
        if (string.IsNullOrEmpty(field)) return 0;
        var index = field.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return 0;
        if (index == 0) return prefix;
        // Prefer a later match that starts a word ("prod" in "web-prod") over the first inner match.
        for (var i = index; i >= 0 && i < field.Length; i = field.IndexOf(term, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (!char.IsLetterOrDigit(field[i - 1])) return wordStart;
        }
        return contains;
    }
}

public static class ConnectionSearch
{
    public static bool Matches(SearchQuery query, ConnectionProfile profile, bool favourite = false, bool recent = false) =>
        query.Fits(profile, favourite, recent) && (query.Terms.Count == 0 ||
            query.Matches([profile.Name, Address(profile), profile.Username, profile.Group, profile.Notes], profile.Tags));

    public static int Score(SearchQuery query, ConnectionProfile profile, bool favourite = false, bool recent = false)
    {
        if (!query.Fits(profile, favourite, recent)) return 0;
        return query.Terms.Count == 0 ? 1 :
            query.Score(profile.Name, [Address(profile), profile.Username, profile.Group, profile.Notes], profile.Tags);
    }

    // The weak cache reuses the formatted address while a profile is alive. Tags are normalized by the profile itself.
    private sealed record SearchAddress(string Host, int Port, string Value);
    private static readonly ConditionalWeakTable<ConnectionProfile, SearchAddress> Addresses = new();

    internal static string Address(ConnectionProfile profile)
    {
        if (Addresses.TryGetValue(profile, out var entry) && entry.Host == profile.Host && entry.Port == profile.Port)
            return entry.Value;
        var current = new SearchAddress(profile.Host, profile.Port, profile.Address);
        Addresses.AddOrUpdate(profile, current);
        return current.Value;
    }
}
