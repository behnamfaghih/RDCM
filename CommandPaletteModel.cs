namespace RDCM;

public enum PaletteItemKind
{
    Session,
    Connection,
    Command,
    SavedView
}

/// <summary>One command palette entry. <see cref="IsSuggested"/> entries are listed before anything is typed.</summary>
public sealed record PaletteItem(
    PaletteItemKind Kind,
    string Title,
    string? Subtitle,
    string Icon,
    string Label,
    string? Shortcut,
    Action Execute,
    IReadOnlyList<string> SearchFields,
    bool IsSuggested)
{
    public ConnectionProfile? SearchProfile { get; init; }
    public SessionIdentity? SearchSession { get; init; }
    public bool IsFavourite { get; init; }
    public bool IsRecent { get; init; }
    public string AutomationName => string.IsNullOrWhiteSpace(Subtitle)
        ? $"{Title}, {Label}"
        : $"{Title}, {Subtitle}, {Label}";

    /// <summary>The shortcut split into keys for keycap display, for example ["Ctrl", "Shift", "P"].</summary>
    public IReadOnlyList<string> ShortcutKeys => Shortcut is null ? [] : Shortcut.Split('+');
}

public static class CommandPaletteSearch
{
    public const string CommandPrefix = ">";
    public const int MaxResults = 200;

    /// <summary>
    /// Ranks candidates for the palette text. "&gt;" limits results to commands. With no text, only suggested
    /// entries are listed in their given order.
    /// </summary>
    public static IReadOnlyList<PaletteItem> Filter(string? text, IReadOnlyList<PaletteItem> candidates) =>
        Filter(text, candidates, out _);

    internal static IReadOnlyList<PaletteItem> Filter(string? text, IReadOnlyList<PaletteItem> candidates, out string? error)
    {
        text ??= "";
        var commandsOnly = text.TrimStart().StartsWith(CommandPrefix, StringComparison.Ordinal);
        var input = (commandsOnly ? text.TrimStart()[CommandPrefix.Length..] : text).Trim();
        var query = SearchQuery.Parse(input);
        error = query.Error;
        if (error is not null) return [];
        var pool = commandsOnly ? candidates.Where(item => item.Kind == PaletteItemKind.Command) : candidates;

        if (query.IsEmpty)
        {
            return pool.Where(item => commandsOnly || item.IsSuggested).Take(MaxResults).ToList();
        }

        var savedCount = 0;
        var exactTitle = query.Terms.Count == 1 ? query.Terms[0] : input;
        return pool
            .Select(item => (Item: item, Score: Score(query, item)))
            .Where(result => result.Score > 0)
            .OrderByDescending(result => !query.HasFilters &&
                string.Equals(result.Item.Title, exactTitle, StringComparison.CurrentCultureIgnoreCase))
            .ThenByDescending(result => result.Score)
            .ThenBy(result => result.Item.Kind)
            .ThenBy(result => result.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Where(result => result.Item.Kind != PaletteItemKind.SavedView || ++savedCount <= 12)
            .Take(MaxResults)
            .Select(result => result.Item)
            .ToList();
    }

    private static int Score(SearchQuery query, PaletteItem item)
    {
        if (item.SearchSession is { } session)
        {
            var tags = item.SearchProfile?.Tags;
            if (!query.Fits(session.Host, session.Port, session.Group, tags, item.IsFavourite, item.IsRecent)) return 0;
            return query.Score(item.Title, [.. item.SearchFields], tags);
        }
        if (item.SearchProfile is { } profile)
            return ConnectionSearch.Score(query, profile, item.IsFavourite, item.IsRecent);
        return query.HasFilters ? 0 : query.Score(item.Title, [.. item.SearchFields]);
    }
}
