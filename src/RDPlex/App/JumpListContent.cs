using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Shell;

namespace RDCM;

/// <summary>One taskbar jump list item: a saved connection's name and the request that opens it. Nothing else.</summary>
public sealed record JumpListEntry(string Category, string Title, Guid ProfileId)
{
    public string Arguments => ConnectHandoff.Arguments(ProfileId);
}

/// <summary>Publishes jump list items. The app uses the Windows taskbar; checks use a double and never touch the shell.</summary>
public interface IJumpListPublisher
{
    void Publish(IReadOnlyList<JumpListEntry> entries);
}

/// <summary>
/// A6: the taskbar jump list shows favourites and recent connections by name only. Hosts, usernames, groups, tags and
/// notes are never placed on the taskbar. Each item runs <c>RDPlex.exe --connect &lt;id&gt;</c>.
/// </summary>
public static class JumpListContent
{
    public const string FavouritesCategory = "Favourites";
    public const string RecentCategory = "Recent";
    public const int MaxFavourites = 10;
    public const int MaxRecent = 5;
    public const int MaxTitleLength = 80;

    /// <summary>
    /// Favourites in name order, then recent connections most recent first. A recent connection already listed as a
    /// favourite isn't repeated, and references to connections that are no longer saved are skipped.
    /// </summary>
    public static IReadOnlyList<JumpListEntry> Build(IEnumerable<ConnectionProfile> profiles, IReadOnlySet<Guid> favourites,
        IEnumerable<RecentConnection> recents)
    {
        var saved = new Dictionary<Guid, ConnectionProfile>();
        foreach (var profile in profiles) saved.TryAdd(profile.Id, profile);
        var entries = new List<JumpListEntry>(MaxFavourites + MaxRecent);
        var shown = new HashSet<Guid>();
        foreach (var profile in saved.Values.Where(profile => favourites.Contains(profile.Id))
                     .OrderBy(profile => Title(profile.Name), StringComparer.CurrentCultureIgnoreCase).ThenBy(profile => profile.Id)
                     .Take(MaxFavourites))
        {
            shown.Add(profile.Id);
            entries.Add(new(FavouritesCategory, Title(profile.Name), profile.Id));
        }
        var recentCount = 0;
        foreach (var recent in recents)
        {
            if (recentCount == MaxRecent) break;
            if (!saved.TryGetValue(recent.ProfileId, out var profile) || !shown.Add(profile.Id)) continue;
            entries.Add(new(RecentCategory, Title(profile.Name), profile.Id));
            recentCount++;
        }
        return entries.Where(entry => entry.Title.Length > 0).ToArray();
    }

    /// <summary>The name on one line: control and formatting characters become spaces, runs of spaces collapse, long names end in "…".</summary>
    public static string Title(string? name)
    {
        var text = new StringBuilder(Math.Min(name?.Length ?? 0, MaxTitleLength + 1));
        var space = false;
        foreach (var character in name ?? "")
        {
            var category = char.GetUnicodeCategory(character);
            var blank = char.IsWhiteSpace(character) || char.IsControl(character) ||
                category is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
                    or System.Globalization.UnicodeCategory.ParagraphSeparator;
            if (blank)
            {
                space = text.Length > 0;
                continue;
            }
            if (space) text.Append(' ');
            space = false;
            text.Append(character);
            if (text.Length > MaxTitleLength) break;
        }
        if (text.Length <= MaxTitleLength) return text.ToString();
        var cut = MaxTitleLength - 1;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text.ToString(0, cut) + "…";
    }
}

/// <summary>Replaces RDCM's jump list on the Windows taskbar. Only created by the running app, never by checks.</summary>
internal sealed class ShellJumpListPublisher : IJumpListPublisher
{
    public void Publish(IReadOnlyList<JumpListEntry> entries)
    {
        if (System.Windows.Application.Current is not { } application || Environment.ProcessPath is not { } path) return;
        try
        {
            var list = new JumpList { ShowFrequentCategory = false, ShowRecentCategory = false };
            foreach (var entry in entries)
            {
                list.JumpItems.Add(new JumpTask
                {
                    Title = entry.Title,
                    Description = entry.Title,
                    Arguments = entry.Arguments,
                    ApplicationPath = path,
                    IconResourcePath = path,
                    CustomCategory = entry.Category
                });
            }
            JumpList.SetJumpList(application, list);
            list.Apply();
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            // The taskbar is optional; connections and the app are unaffected.
            AppLog.Warning("The taskbar jump list couldn't be updated.", exception);
        }
    }
}
