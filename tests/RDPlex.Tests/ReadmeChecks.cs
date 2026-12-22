using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using RDCM;

/// <summary>
/// The repository's front page and the demo data set the screenshots come from. Reads files in the source tree only; the
/// import runs in a temporary folder.
/// </summary>
internal static class ReadmeChecks
{
    public const int MaxReadmeLines = 120;

    /// <summary>The README, the pages it hands its reference material to, and the pages whose links point into them.</summary>
    private static readonly string[] LinkedPages =
    [
        "README.md", "docs/screenshots/README.md", "docs/USER-GUIDE.md", "docs/INSTALL.md",
        "docs/ACCESSIBILITY.md", "CONTRIBUTING.md", "docs/FAQ.md", "docs/ARCHITECTURE.md", "docs/DEFINITION-OF-DONE.md", "docs/FEATURE-BACKLOG.md"
    ];

    public static void RunAll(Action<string, Action> run)
    {
        run($"README: at most {MaxReadmeLines} lines, and every relative link and image in README, the screenshot gallery, the user and install guides and the pages that link into them resolves, with GitHub's case-sensitive names (files and #anchors)",
            Links);
        run("demo data set: docs/screenshots/demo-profiles.json imports through RDPlex's JSON import as 20 to 28 fictional connections (hosts under example.com, example.net or .test, IPv4 only from the documentation ranges) in nested groups with every environment",
            DemoData);
        run("README links: GitHub heading anchors, duplicate headings, links in code ignored (also with CRLF line ends), external links skipped, missing files, wrongly cased names and missing anchors reported",
            LinkParsing);
    }

    private static void Links()
    {
        var root = RepositoryRoot();
        var readmeLines = File.ReadAllLines(Path.Combine(root, "README.md")).Length;
        var problems = new List<string>();
        if (readmeLines > MaxReadmeLines) problems.Add($"README.md has {readmeLines} lines (at most {MaxReadmeLines})");
        foreach (var page in LinkedPages)
        {
            var path = Path.Combine(root, page);
            if (!File.Exists(path))
            {
                problems.Add($"{page} is missing");
                continue;
            }
            problems.AddRange(BrokenLinks(root, path).Select(problem => $"{page}: {problem}"));
        }
        Require(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>Each relative link or image that names a missing file or a heading the target page doesn't have.</summary>
    internal static IEnumerable<string> BrokenLinks(string root, string page)
    {
        var folder = Path.GetDirectoryName(page)!;
        foreach (var target in Targets(File.ReadAllText(page)))
        {
            if (Regex.IsMatch(target, "^[A-Za-z][A-Za-z0-9+.-]*:")) continue; // https:, mailto: and other schemes
            var hash = target.IndexOf('#');
            var file = Uri.UnescapeDataString(hash < 0 ? target : target[..hash]);
            var anchor = hash < 0 ? "" : target[(hash + 1)..];
            var resolved = file.Length == 0 ? page : Path.GetFullPath(Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar)));
            if (!resolved.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                yield return $"{target} is outside the repository";
                continue;
            }
            if (!ExistsWithExactCase(root, resolved))
            {
                yield return $"{target} doesn't exist";
                continue;
            }
            if (anchor.Length > 0 && resolved.EndsWith(".md", StringComparison.OrdinalIgnoreCase) &&
                !Anchors(File.ReadAllText(resolved)).Contains(Uri.UnescapeDataString(anchor)))
                yield return $"{target}: no heading or anchor #{anchor}";
        }
    }

    /// <summary>
    /// Whether the file or folder exists under exactly this spelling, as on GitHub. File.Exists ignores case on Windows, so
    /// each segment below the repository root is compared ordinally with the names its folder really holds.
    /// </summary>
    internal static bool ExistsWithExactCase(string root, string path)
    {
        var current = Path.TrimEndingDirectorySeparator(root);
        foreach (var segment in Path.GetRelativePath(current, path).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue; // the repository root itself
            if (!Directory.Exists(current)) return false;
            var match = Directory.GetFileSystemEntries(current).FirstOrDefault(entry => string.Equals(Path.GetFileName(entry), segment, StringComparison.Ordinal));
            if (match is null) return false;
            current = match;
        }
        return File.Exists(current) || Directory.Exists(current);
    }

    /// <summary>Link and image targets in Markdown and inline HTML, outside code blocks and code spans.</summary>
    internal static IEnumerable<string> Targets(string markdown)
    {
        // Line ends as on a CRLF checkout would otherwise keep the fence pattern's $ from matching.
        var text = Regex.Replace(markdown.Replace("\r\n", "\n"), @"(?ms)^ {0,3}(```|~~~).*?^ {0,3}\1[^\r\n]*$", "");
        text = Regex.Replace(text, @"(`+)[^`\r\n].*?\1", "");
        foreach (Match match in Regex.Matches(text, @"\]\(\s*<?([^)\s>]+)>?(?:\s+""[^""]*"")?\s*\)"))
            yield return match.Groups[1].Value;
        foreach (Match match in Regex.Matches(text, @"(?m)^ {0,3}\[[^\]]+\]:\s*<?(\S+?)>?(?:\s|$)"))
            yield return match.Groups[1].Value;
        foreach (Match match in Regex.Matches(text, @"\b(?:src|href)\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase))
            yield return match.Groups[1].Value;
        foreach (Match match in Regex.Matches(text, @"\bsrcset\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase))
        {
            foreach (var candidate in match.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                yield return candidate.Split(' ', 2)[0];
        }
    }

    /// <summary>The anchors GitHub gives a page: one per heading (repeats get -1, -2, …) plus explicit id or name anchors.</summary>
    internal static HashSet<string> Anchors(string markdown)
    {
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var fenced = false;
        foreach (var line in markdown.Split('\n'))
        {
            if (Regex.IsMatch(line, @"^ {0,3}(```|~~~)"))
            {
                fenced = !fenced;
                continue;
            }
            if (fenced) continue;
            foreach (Match match in Regex.Matches(line, @"<a\s+(?:id|name)\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase))
                anchors.Add(match.Groups[1].Value);
            var heading = Regex.Match(line.TrimEnd('\r'), @"^ {0,3}#{1,6}\s+(.*?)(?:\s+#+)?\s*$");
            if (!heading.Success) continue;
            var slug = Slug(heading.Groups[1].Value);
            if (counts.TryGetValue(slug, out var seen))
            {
                counts[slug] = seen + 1;
                slug = $"{slug}-{seen}";
            }
            else
            {
                counts[slug] = 1;
            }
            anchors.Add(slug);
        }
        return anchors;
    }

    /// <summary>GitHub's heading slug: link text only, no tags, lower case, punctuation dropped and each space a hyphen.</summary>
    internal static string Slug(string heading)
    {
        var text = Regex.Replace(heading, @"!?\[([^\]]*)\]\([^)]*\)", "$1");
        text = Regex.Replace(text, "<[^>]+>", "");
        var slug = new StringBuilder();
        foreach (var character in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character) || character is '-' or '_') slug.Append(character);
            else if (character == ' ') slug.Append('-');
        }
        return slug.ToString();
    }

    private static void LinkParsing()
    {
        Require(Slug("Coming from mstsc") == "coming-from-mstsc", "plain heading");
        Require(Slug("Tags, filters, and saved views") == "tags-filters-and-saved-views", "punctuation");
        Require(Slug("Demo mode (not yet in a release)") == "demo-mode-not-yet-in-a-release", "brackets");
        Require(Slug("**Go to…** and `Ctrl+Shift+P`") == "go-to-and-ctrlshiftp", "emphasis, code and an ellipsis");
        Require(Slug("See [the guide](docs/USER-GUIDE.md)") == "see-the-guide", "link text");
        var anchors = Anchors("# RDPlex\n\n## Install\n\n```\n## Not a heading\n```\n\n## Install\n<a id=\"kept\"></a>\n");
        Require(anchors.SetEquals(["rdplex", "install", "install-1", "kept"]), $"anchors {string.Join(", ", anchors)}");
        var crlf = Targets("```\r\n[fenced](in-fence.md)\r\n```\r\n[real](outside-fence.md)\r\n").ToList();
        Require(crlf.SequenceEqual(["outside-fence.md"]), $"CRLF fences: {string.Join(", ", crlf)}");

        var folder = Directory.CreateTempSubdirectory("rdcm-readme-links-");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "docs"));
            File.WriteAllText(Path.Combine(folder.FullName, "docs", "GUIDE.md"), "# Guide\n\n## Full screen\n");
            File.WriteAllText(Path.Combine(folder.FullName, "hero.png"), "");
            var page = Path.Combine(folder.FullName, "README.md");
            File.WriteAllText(page, string.Join("\n",
                "# Page", "[![badge](https://example.com/b.svg)](https://example.com/)", "![hero](hero.png)",
                "<picture><source srcset=\"hero.png\"><img src=\"hero.png\" alt=\"\"></picture>",
                "[ok](docs/GUIDE.md#full-screen) [here](#page) [mail](mailto:someone@example.com)",
                "`[code](missing-in-code.md)`", "```", "[fenced](missing-in-fence.md)", "```",
                "[gone](docs/MISSING.md) [bad anchor](docs/GUIDE.md#nothing) ![lost](lost.png)", "[out](../outside.md)",
                "[case](docs/guide.md) [folder case](Docs/GUIDE.md)", "<img src=\"absent.png\">"));
            var broken = BrokenLinks(folder.FullName, page).ToList();
            Require(broken.SequenceEqual([
                "docs/MISSING.md doesn't exist", "docs/GUIDE.md#nothing: no heading or anchor #nothing", "lost.png doesn't exist",
                "../outside.md is outside the repository", "docs/guide.md doesn't exist", "Docs/GUIDE.md doesn't exist",
                "absent.png doesn't exist"]), $"reported {string.Join(" | ", broken)}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void DemoData()
    {
        var path = Path.Combine(RepositoryRoot(), "docs", "screenshots", "demo-profiles.json");
        var profiles = ProfileStore.Deserialize(File.ReadAllText(path));
        Require(profiles.Count is >= 20 and <= 28, $"{profiles.Count} connections");
        Require(profiles.Select(profile => profile.Id).Distinct().Count() == profiles.Count, "every id is different");
        foreach (var profile in profiles)
        {
            Require(IsFictionalHost(profile.Host), $"{profile.Name}: {profile.Host} isn't a reserved example name or documentation address");
            Require(ProfileValidation.Validate(profile, profiles.Where(other => other.Id != profile.Id).ToList()) is null,
                $"{profile.Name} is a valid connection");
            Require(profile.Tags is { Count: > 0 } && profile.Notes.Length > 0 && profile.Username.Length > 0,
                $"{profile.Name} has tags, a note and a user name");
        }
        Require(profiles.Any(profile => profile.Group.Contains('/')), "some groups are nested");
        Require(new[] { "Production", "Staging", "Test", "Development" }.All(environment =>
            profiles.Any(profile => profile.Environment == environment)), "every environment is used");
        Require(profiles.Any(profile => IPAddress.TryParse(profile.Host, out _)), "some connections use an address");

        var folder = Directory.CreateTempSubdirectory("rdcm-demo-data-");
        try
        {
            var store = new ProfileStore(Path.Combine(folder.FullName, "connections.json"));
            var plan = store.PreviewImport(store.Load(), path);
            Require(plan.CanApply, "the import can be applied");
            store.Apply(plan);
            var imported = store.Load();
            Require(imported.Count == profiles.Count && imported.Select(profile => profile.Id).Order()
                .SequenceEqual(profiles.Select(profile => profile.Id).Order()), "the import adds every connection");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Names under example.com, example.net or .test (RFC 2606) and IPv4 documentation addresses (RFC 5737).</summary>
    internal static bool IsFictionalHost(string host)
    {
        if (IPAddress.TryParse(host, out var address))
        {
            if (address.AddressFamily != AddressFamily.InterNetwork) return false;
            var bytes = address.GetAddressBytes();
            return (bytes[0], bytes[1], bytes[2]) is (192, 0, 2) or (198, 51, 100) or (203, 0, 113);
        }
        var name = host.TrimEnd('.').ToLowerInvariant();
        return name is "example.com" or "example.net" || name.EndsWith(".example.com", StringComparison.Ordinal) ||
               name.EndsWith(".example.net", StringComparison.Ordinal) || name.EndsWith(".test", StringComparison.Ordinal);
    }

    internal static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) && File.Exists(Path.Combine(directory.FullName, "README.md")))
                return directory.FullName;
        }
        throw new InvalidOperationException("The RDPlex source folder (RDPlex.sln with README.md) wasn't found above the test runner.");
    }

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException(scenario);
    }
}
