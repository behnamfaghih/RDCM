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
    /// <summary>C8: a command that acts on Go to…'s current item (the selected connections or the current session).</summary>
    public bool IsContextAction { get; init; }
    /// <summary>A connection's address, group and user name, the most useful first; the row shows those that fit whole.</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
    /// <summary>The environment, said before Enter opens the item: an open session's own, as on its tab, or the saved connection's.</summary>
    public string? Environment => SearchSession is { } session ? session.Environment : SearchProfile?.Environment;
    public string AutomationName => string.Join(", ", new[]
    {
        Title, IsFavourite ? "Favourite" : null, string.IsNullOrWhiteSpace(Environment) ? null : $"{Environment} environment", Subtitle, Label
    }.Where(part => !string.IsNullOrWhiteSpace(part)));

    /// <summary>All that the row says of the item: with large text its explanation can be left out.</summary>
    public string Tip => string.IsNullOrWhiteSpace(Subtitle) ? Title : $"{Title}\n{Subtitle}";

    /// <summary>The shortcut split into keys for keycap display, for example ["Ctrl", "Shift", "P"].</summary>
    public IReadOnlyList<string> ShortcutKeys => Shortcut is null ? [] : Shortcut.Split('+');
}

public static class CommandPaletteSearch
{
    public const string CommandPrefix = ">";
    public const int MaxResults = 200;

    /// <summary>
    /// Ranks candidates for the palette text. "&gt;" limits results to commands. With no text, only suggested
    /// entries are listed in their given order, the current item's actions first (C8).
    /// </summary>
    public static IReadOnlyList<PaletteItem> Filter(string? text, IReadOnlyList<PaletteItem> candidates) =>
        Filter(text, candidates, out _);

    /// <param name="actionsOnly">C8: only the current item's actions, unavailable ones too (they say why).</param>
    internal static IReadOnlyList<PaletteItem> Filter(string? text, IReadOnlyList<PaletteItem> candidates, out string? error,
        bool actionsOnly = false)
    {
        text ??= "";
        var commandsOnly = text.TrimStart().StartsWith(CommandPrefix, StringComparison.Ordinal);
        var input = (commandsOnly ? text.TrimStart()[CommandPrefix.Length..] : text).Trim();
        var query = SearchQuery.Parse(input);
        error = query.Error;
        if (error is not null) return [];
        // In Actions mode ">" changes nothing: the item's own entry stays with its actions.
        var pool = actionsOnly ? candidates.Where(item => item.IsContextAction)
            : commandsOnly ? candidates.Where(item => item.Kind == PaletteItemKind.Command) : candidates;

        if (query.IsEmpty)
        {
            // The item's actions lead only where its own entry leads them, so Enter never runs one of them by default.
            return pool.Where(item => actionsOnly || commandsOnly || item.IsSuggested)
                .OrderByDescending(item => item.IsContextAction && (actionsOnly || !commandsOnly)).Take(MaxResults).ToList();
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
            if (!query.Fits(session.Host, session.Port, session.Group, tags, item.Environment, item.IsFavourite, item.IsRecent)) return 0;
            return query.Score(item.Title, [.. item.SearchFields], tags);
        }
        if (item.SearchProfile is { } profile)
            return ConnectionSearch.Score(query, profile, item.IsFavourite, item.IsRecent);
        return query.HasFilters ? 0 : query.Score(item.Title, [.. item.SearchFields]);
    }
}
