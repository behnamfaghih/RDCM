namespace RDCM;

/// <summary>One group or parent in the connection tree, with the number of connections in it and its children.</summary>
public sealed record GroupTreeNode(string Path, string Name, int Depth, int Count)
{
    public override string ToString() => $"{Path} ({Count})";
}

/// <summary>
/// A9: nested groups are written as "Parent/Child" in the existing Group string, so the saved data keeps its 1.5.3
/// shape and older builds show the whole path as one flat group name. A group without "/" is one part exactly as
/// saved, so existing groups look, sort and match as before.
/// </summary>
public static class GroupPath
{
    public const char Separator = '/';

    /// <summary>The parts of a group, trimmed and without blanks. A group without "/" (or with nothing else) is one part as saved.</summary>
    public static IReadOnlyList<string> Segments(string? group)
    {
        group ??= "";
        if (group.IndexOf(Separator) < 0) return [group];
        var parts = group.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 ? [group] : parts;
    }

    /// <summary>The group with its parts joined by "/", without spaces around them. A flat group is returned as saved.</summary>
    public static string Normalize(string? group) =>
        group is null || group.IndexOf(Separator) < 0 ? group ?? "" : string.Join(Separator, Segments(group));

    /// <summary>The number of levels, counted without allocating.</summary>
    public static int Depth(string? group)
    {
        if (string.IsNullOrEmpty(group) || group.IndexOf(Separator) < 0) return 1;
        var depth = 0;
        foreach (var range in group.AsSpan().Split(Separator))
        {
            if (!group.AsSpan()[range].IsWhiteSpace()) depth++;
        }
        return Math.Max(depth, 1);
    }

    /// <summary>The path of the first <paramref name="depth"/> parts, or null when the group has fewer parts.</summary>
    public static string? Prefix(string? group, int depth)
    {
        if (depth < 1) return null;
        if (group is null || group.IndexOf(Separator) < 0) return depth == 1 ? group ?? "" : null;
        var parts = Segments(group);
        return depth > parts.Count ? null : string.Join(Separator, parts.Take(depth));
    }

    /// <summary>The last part, shown as a tree header.</summary>
    public static string Leaf(string? path) => Segments(path)[^1];

    /// <summary>The whole path with room around each "/", wherever it is only read. A field where it's typed has it as it's typed.</summary>
    public static string Shown(string? path) => string.Join(" / ", Segments(path));

    /// <summary>Whether a group is <paramref name="path"/> or one of its children, ignoring case and spaces around "/".</summary>
    public static bool IsWithin(string? group, string path)
    {
        if (group is null) return false;
        if (group.IndexOf(Separator) < 0 && path.IndexOf(Separator) < 0)
            return string.Equals(group, path, StringComparison.OrdinalIgnoreCase);
        var normalized = Normalize(group);
        var target = Normalize(path);
        return normalized.Length == target.Length
            ? string.Equals(normalized, target, StringComparison.OrdinalIgnoreCase)
            : normalized.Length > target.Length && normalized[target.Length] == Separator &&
              normalized.StartsWith(target, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Every group and parent, parents first and siblings in name order, each counting its own connections and its
    /// children's. Paths compare exactly, as the connection list groups them.
    /// </summary>
    public static IReadOnlyList<GroupTreeNode> Tree(IEnumerable<string?> groups)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var parts = Segments(group);
            for (var depth = 1; depth <= parts.Count; depth++)
            {
                var path = parts.Count == 1 ? parts[0] : string.Join(Separator, parts.Take(depth));
                counts[path] = counts.GetValueOrDefault(path) + 1;
            }
        }
        return counts.Select(item => new GroupTreeNode(item.Key, Leaf(item.Key), Segments(item.Key).Count, item.Value))
            .Order(Comparer<GroupTreeNode>.Create(Compare))
            .ToArray();
    }

    private static int Compare(GroupTreeNode? left, GroupTreeNode? right)
    {
        var leftParts = Segments(left?.Path);
        var rightParts = Segments(right?.Path);
        for (var index = 0; index < Math.Min(leftParts.Count, rightParts.Count); index++)
        {
            var order = StringComparer.CurrentCultureIgnoreCase.Compare(leftParts[index], rightParts[index]);
            if (order != 0) return order;
        }
        var depth = leftParts.Count.CompareTo(rightParts.Count);
        return depth != 0 ? depth : string.CompareOrdinal(left?.Path, right?.Path);
    }

    /// <summary>
    /// The target path spelled as an existing group or parent when only case or spacing differs, so a move joins the
    /// existing group instead of making a near duplicate. New parts keep the spelling typed. Each level is resolved in
    /// turn: an exact existing path always wins, because the tree keeps groups that differ only by case apart (such as
    /// "Prod" and "prod"); otherwise a case variant under the already resolved parent is used, the ordinal-first one
    /// when there are several.
    /// </summary>
    public static string Canonical(string target, IEnumerable<string?> existing) => Resolver(existing)(target);

    /// <summary>
    /// <see cref="Canonical(string, IEnumerable{string?})"/> for many targets against the same groups, such as every row
    /// of an import: the groups are read once.
    /// </summary>
    public static Func<string, string> Resolver(IEnumerable<string?> existing)
    {
        var paths = Tree(existing).Select(node => node.Path).ToArray();
        var known = paths.ToHashSet(StringComparer.Ordinal);
        var variants = paths.GroupBy(path => path, StringComparer.OrdinalIgnoreCase).ToDictionary(
            group => group.Key, group => group.Order(StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);
        return target =>
        {
            var parts = Segments(target);
            var path = "";
            for (var depth = 1; depth <= parts.Count; depth++)
            {
                var parent = path;
                var candidate = Normalize(depth == 1 ? parts[0] : $"{parent}{Separator}{parts[depth - 1]}");
                if (known.Contains(candidate))
                {
                    path = candidate;
                    continue;
                }
                var prefix = $"{parent}{Separator}";
                path = variants.TryGetValue(candidate, out var spellings)
                    ? spellings.FirstOrDefault(item => depth == 1 || item.StartsWith(prefix, StringComparison.Ordinal)) ?? candidate
                    : candidate;
            }
            return path;
        };
    }

    /// <summary>The longest group path an import writes; deeper levels go into the deepest group that fits.</summary>
    public const int MaxImportedLength = 256;

    // Names MaxImportedLength's value.
    public const string ShortenedNote =
        "Its group path is longer than 256 characters, so it's added to the deepest group that fits.";

    /// <summary>
    /// The imported levels joined as "Parent/Child", keeping the first levels while the path stays within
    /// <see cref="MaxImportedLength"/> characters. The first level is always kept: importers cut each name to 128 characters.
    /// </summary>
    public static string FitImported(IReadOnlyList<string> parts, out bool shortened)
    {
        var path = parts.Count == 0 ? "" : parts[0];
        var count = 1;
        while (count < parts.Count && path.Length + 1 + parts[count].Length <= MaxImportedLength)
        {
            path = $"{path}{Separator}{parts[count]}";
            count++;
        }
        shortened = count < parts.Count;
        return path;
    }

    /// <summary>A group typed for Move to group…, tidied to "Parent/Child", or the reason it can't be used.</summary>
    public static bool TryParseTarget(string? text, out string path, out string? error)
    {
        path = "";
        var trimmed = text?.Trim() ?? "";
        error = trimmed.Length == 0 ? "Enter a group, or choose Cancel."
            : ConnectionProfile.ContainsLineBreak(trimmed) ? "Group cannot contain line breaks."
            : trimmed.IndexOf(Separator) >= 0 && Segments(trimmed) is [var only] && only == trimmed
                ? "Enter a group name between the slashes, such as Production/Web."
                : null;
        if (error is not null) return false;
        path = Normalize(trimmed);
        return true;
    }
}
