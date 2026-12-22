namespace RDCM;

/// <summary>How a dialog names the connections it is about: the first two and how many more, with every name in the tooltip.</summary>
internal static class ChosenConnections
{
    private const int LongestName = 60;
    private const int MostInTooltip = 25;

    public static string Describe(IReadOnlyList<string> names) => names switch
    {
        [] => "",
        [var only] => Short(only),
        [var first, var second] => $"{Short(first)} and {Short(second)}",
        [var first, var second, ..] => $"{Short(first)}, {Short(second)} and {names.Count - 2} more"
    };

    /// <summary>All of them, one on a line, as far as a tooltip can show them.</summary>
    public static string List(IReadOnlyList<string> names) => names.Count <= 2 ? Describe(names)
        : string.Join('\n', names.Take(MostInTooltip).Select(Short)) + (names.Count > MostInTooltip ? $"\nand {names.Count - MostInTooltip} more" : "");

    private static string Short(string name) => name.Length <= LongestName ? name : $"{name[..(LongestName - 1)]}…";
}
