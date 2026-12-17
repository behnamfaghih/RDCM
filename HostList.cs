using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace RDCM;

/// <summary>A11: one computer from a pasted list, read like Quick Connect reads it, or the reason it can't be added.</summary>
public sealed record HostListEntry(string Text, QuickConnectEndpoint? Endpoint, string? Problem);

/// <summary>
/// A11: reads a pasted list of computers for <see cref="AddSeveralDialog"/>. Entries are separated by line breaks,
/// commas, semicolons, spaces or tabs, and each may carry a port (<c>host:port</c>, <c>[IPv6]:port</c>). A numeric range
/// in brackets, such as <c>web[01-12].example.com</c>, adds one entry per number and keeps leading zeros; several ranges
/// multiply. Nothing is resolved or contacted.
/// </summary>
public static partial class HostList
{
    public const int MaxEntries = 500;
    public const string TooManyMessage = "A list can add at most 500 connections at once.";
    public const string EmptyMessage = "Enter at least one computer name or address.";
    public const string TooLongMessage = "Paste at most 100,000 characters at once.";
    private const int MaxTextLength = 100_000;
    // Longer than any computer name with a port, even after its ranges are expanded: refused before expanding.
    private const int MaxEntryLength = 1_500;
    private static readonly char[] Separators = ['\r', '\n', ',', ';', ' ', '\t'];

    // ASCII digits only: \d also matches other scripts' digits, which the number parser refuses.
    [GeneratedRegex(@"\[([0-9]{1,6})-([0-9]{1,6})\]", RegexOptions.CultureInvariant)]
    private static partial Regex RangePattern();

    /// <summary>The entries in order, or none and an error that applies to the whole list.</summary>
    public static IReadOnlyList<HostListEntry> Parse(string text, out string? error)
    {
        error = null;
        if (text.Length > MaxTextLength)
        {
            error = TooLongMessage;
            return [];
        }
        var entries = new List<HostListEntry>();
        foreach (var token in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Length > MaxEntryLength)
            {
                entries.Add(new(Shorten(token), null, "This entry is too long for a computer name."));
                continue;
            }
            var ranges = RangePattern().Matches(token);
            if (ranges.FirstOrDefault(range => Number(range, 1) > Number(range, 2)) is { } backwards)
            {
                entries.Add(new(token, null, $"The range {backwards.Value} must count up, such as [01-12]."));
            }
            // Capped as it multiplies, so many ranges can never overflow past the limit.
            else if (ranges.Aggregate(1L, (product, range) =>
                         Math.Min(product * (Number(range, 2) - Number(range, 1) + 1), MaxEntries + 1L)) >
                     MaxEntries - entries.Count)
            {
                error = TooManyMessage;
                return [];
            }
            else
            {
                entries.AddRange(Expand(token, ranges).Select(Read));
            }
            if (entries.Count > MaxEntries)
            {
                error = TooManyMessage;
                return [];
            }
        }
        if (entries.Count == 0) error = EmptyMessage;
        return entries;
    }

    private static long Number(Match range, int group) => long.Parse(range.Groups[group].Value, CultureInfo.InvariantCulture);

    /// <summary>Every combination of the ranges, the first range changing slowest.</summary>
    private static IEnumerable<string> Expand(string token, MatchCollection ranges)
    {
        IEnumerable<string> results = [""];
        var position = 0;
        foreach (Match range in ranges)
        {
            var before = token[position..range.Index];
            var start = range.Groups[1].Value;
            // A leading zero sets the width: [01-12] gives 01 to 12, [1-12] gives 1 to 12.
            var width = start.Length > 1 && start[0] == '0' ? start.Length : 0;
            var numbers = Enumerable.Range(0, (int)(Number(range, 2) - Number(range, 1) + 1))
                .Select(offset => (Number(range, 1) + offset).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0'))
                .ToArray();
            results = results.SelectMany(prefix => numbers.Select(number => prefix + before + number)).ToArray();
            position = range.Index + range.Length;
        }
        var rest = token[position..];
        return results.Select(prefix => prefix + rest);
    }

    private static HostListEntry Read(string text)
    {
        if (!QuickConnectEndpoint.TryParse(text, "", "", out var endpoint, out var issue))
            return new(text, null, issue?.Message ?? "This isn't a computer name or address.");
        // Windows reads 010 as octal and 192.168.1 as 192.168.0.1, and 10.0.0.08 isn't an address at all: a host of
        // only digits and dots must be an IPv4 address written in full, so a range can't point a name at another host.
        var colon = text.IndexOf(':');
        var written = colon >= 0 && colon == text.LastIndexOf(':') ? text[..colon] : text;
        if (written.All(character => character is '.' or (>= '0' and <= '9')) &&
            !(IPAddress.TryParse(written, out var address) && address.AddressFamily == AddressFamily.InterNetwork &&
              address.ToString() == written))
            return new(text, null, "Write an IPv4 address as four numbers from 0 to 255 without leading zeros, such as 10.0.0.8.");
        return new(text, endpoint, null);
    }

    private static string Shorten(string text) => text.Length <= 80 ? text : $"{text[..79]}…";
}
