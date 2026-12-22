using System.IO;
using System.Text.RegularExpressions;

/// <summary>
/// The Microsoft Store texts in store/ that are pasted into Partner Center, against the limits Partner Center enforces.
/// Reads files in the source tree only.
/// </summary>
internal static class StoreTextChecks
{
    public const int MaxFullTrustJustification = 500;
    public const int MaxWhatsNew = 1500;

    public static void RunAll(Action<string, Action> run)
    {
        run($"Store text: the runFullTrust justification in store/certification.md fits Partner Center's {MaxFullTrustJustification} characters, " +
            $"and each What's new text in store/listing.md its {MaxWhatsNew}", Limits);
        run("Store text: a block over the limit, or a missing section or block, is reported", LimitParsing);
    }

    private static void Limits()
    {
        var store = Path.Combine(ReadmeChecks.RepositoryRoot(), "store");
        var problems = Problems(File.ReadAllText(Path.Combine(store, "certification.md")), File.ReadAllText(Path.Combine(store, "listing.md")));
        Require(problems.Count == 0, string.Join("; ", problems));
    }

    private static void LimitParsing()
    {
        static string Certification(string text) =>
            $"## Submission options and restricted capability\r\n\r\nPaste:\r\n\r\n```text\r\n{text}\r\n```\r\n\r\n## Notes for certification\r\n";
        static string Listing(params string[] texts) =>
            "## What's new in this version (release notes)\n\n" + string.Concat(texts.Select(text => $"Intro:\n\n```text\n{text}\n```\n\n")) +
            "## Product features\n\n```text\nnot release notes\n```\n";
        Require(Problems(Certification(new string('a', MaxFullTrustJustification)), Listing("short", new string('b', MaxWhatsNew))).Count == 0,
            "Texts at the limits pass, CRLF line ends included.");
        var over = Problems(Certification(new string('a', MaxFullTrustJustification + 1)), Listing("short", new string('b', MaxWhatsNew + 1)));
        Require(over.Count == 2 && over[0].Contains("501", StringComparison.Ordinal) && over[1].Contains("1501", StringComparison.Ordinal),
            $"One character over each limit is reported with the length ({string.Join("; ", over)}).");
        Require(Problems("## Notes for certification\n", "## Product features\n").Count == 2, "Missing sections are reported.");
        Require(Problems("## Submission options and restricted capability\n\nNo block.\n## Notes\n", Listing()).Count == 2,
            "A section without a text block is reported.");
    }

    /// <summary>Each Store text over its limit, and each section or block that couldn't be found.</summary>
    internal static List<string> Problems(string certification, string listing)
    {
        var problems = new List<string>();
        var justification = Blocks(Section(certification, "Submission options and restricted capability")).FirstOrDefault();
        if (justification is null) problems.Add("store/certification.md: no runFullTrust justification block");
        else if (justification.Length > MaxFullTrustJustification)
            problems.Add($"store/certification.md: the runFullTrust justification has {justification.Length} characters (at most {MaxFullTrustJustification})");
        var notes = Blocks(Section(listing, "What's new in this version (release notes)"));
        if (notes.Count == 0) problems.Add("store/listing.md: no What's new text block");
        problems.AddRange(notes.Where(text => text.Length > MaxWhatsNew).Select(text =>
            $"store/listing.md: a What's new text has {text.Length} characters (at most {MaxWhatsNew}): \"{text[..Math.Min(40, text.Length)]}…\""));
        return problems;
    }

    // The text from a "## " heading to the next one, or "" when the heading is missing.
    private static string Section(string markdown, string heading)
    {
        var text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = text.IndexOf($"## {heading}\n", StringComparison.Ordinal);
        if (start < 0) return "";
        var end = text.IndexOf("\n## ", start + 3, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static List<string> Blocks(string section) =>
        [.. Regex.Matches(section, @"```text\n(.*?)\n```", RegexOptions.Singleline).Select(match => match.Groups[1].Value)];

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException($"Store text check failed: {scenario}");
    }
}
