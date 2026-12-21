using System.Globalization;
using System.Text;

namespace RDCM;

public static class ProfileTags
{
    public const int MaxCount = 20;
    public const int MaxLength = 48;
    public static StringComparer Comparer { get; } = StringComparer.OrdinalIgnoreCase;
    public static string Limits => $"Use up to {MaxCount} tags, each up to {MaxLength} characters without control characters.";

    public static bool TryNormalizeName(string? value, out string tag)
    {
        tag = "";
        if (!HasVisibleLabel(value)) return false;
        try
        {
            tag = string.Join(' ', value!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            return false;
        }
        return tag.Length <= MaxLength;
    }

    internal static bool HasVisibleLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var visible = false;
        foreach (var rune in value.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Control ||
                category == UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D))
                return false;
            if (!Rune.IsWhiteSpace(rune) && category is not (UnicodeCategory.Format or
                UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark))
                visible = true;
        }
        return visible;
    }

    public static bool TryNormalize(IEnumerable<string?>? values, out IReadOnlyList<string>? tags)
    {
        tags = null;
        if (values is null) return true;
        var unique = new HashSet<string>(Comparer);
        foreach (var value in values)
        {
            if (!TryNormalizeName(value, out var tag)) return false;
            unique.Add(tag);
            if (unique.Count > MaxCount) return false;
        }
        if (unique.Count > 0)
            tags = Array.AsReadOnly(unique.Order(Comparer).ToArray());
        return true;
    }

    public static string[] Catalog(IEnumerable<ConnectionProfile> profiles) =>
        profiles.SelectMany(profile => profile.Tags ?? []).Distinct(Comparer).Order(Comparer).ToArray();

    internal static bool Contains(IReadOnlyList<string>? tags, string value)
    {
        if (tags is null) return false;
        for (var index = 0; index < tags.Count; index++)
            if (Comparer.Equals(tags[index], value)) return true;
        return false;
    }
}
