namespace RDCM;

/// <summary>Undo is offered only for the file RDCM last saved; anything saved since, inside or outside RDCM, ends it.</summary>
public sealed class ProfileUndoUnavailableException() : InvalidOperationException(
    "Undo is no longer available because the saved connections changed since. Use Restore connections to go back to an earlier recovery point.");

/// <summary>
/// A20 (TD-10): the single undo step. It holds, in memory only, the profile list before the last profile change, the
/// revision of the file that change saved, and the favourites and recent entries at that time. Nothing is written to disk
/// until Undo runs, and then only through a plan applied with a recovery point first.
/// </summary>
public sealed class ProfileUndo
{
    private ProfileUndo(string description, IReadOnlyList<ConnectionProfile> before, string revision,
        IReadOnlySet<Guid> favourites, IReadOnlyList<RecentConnection> recents)
    {
        Description = description;
        Before = before;
        Revision = revision;
        Favourites = favourites;
        Recents = recents;
    }

    /// <summary>What the change did, for the Undo action and the status after undoing, such as "removed “Web”".</summary>
    public string Description { get; }
    internal IReadOnlyList<ConnectionProfile> Before { get; }
    internal string Revision { get; }
    internal object Token { get; } = new();
    internal IReadOnlySet<Guid> Favourites { get; }
    internal IReadOnlyList<RecentConnection> Recents { get; }

    /// <summary>
    /// Captures an undo step after a successful profile change. Null when the store can't vouch for the file it saved,
    /// so Undo is never offered against data RDCM didn't just write.
    /// </summary>
    internal static ProfileUndo? Capture(ProfileStore store, string description, IEnumerable<ConnectionProfile> before,
        IEnumerable<Guid> favourites, IEnumerable<RecentConnection> recents)
    {
        if (store.UndoRevision is not { } revision) return null;
        var profiles = before.Select(profile => profile.Copy()).ToArray();
        var ids = profiles.Select(profile => profile.Id).ToHashSet();
        var undo = new ProfileUndo(description, profiles, revision,
            favourites.Where(ids.Contains).ToHashSet(),
            recents.Where(recent => ids.Contains(recent.ProfileId))
                .Select(recent => new RecentConnection { ProfileId = recent.ProfileId, LastConnected = recent.LastConnected }).ToArray());
        store.RegisterUndo(undo);
        return undo;
    }

    /// <summary>
    /// After Undo brings profiles back, their favourite membership and recent entries come back too. Favourites and recents
    /// the user has since changed for other connections are kept; nothing is removed.
    /// </summary>
    internal (HashSet<Guid> Favourites, List<RecentConnection> Recents) RestoreReferences(IReadOnlySet<Guid> favourites,
        IEnumerable<RecentConnection> recents, IReadOnlySet<Guid> restoredIds)
    {
        var restoredFavourites = favourites.Concat(Favourites.Where(restoredIds.Contains)).ToHashSet();
        var current = recents.ToArray();
        var restoredRecents = RecentConnectionList.Normalize(current.Concat(Recents.Where(recent =>
            restoredIds.Contains(recent.ProfileId) && current.All(item => item.ProfileId != recent.ProfileId))));
        return (restoredFavourites, restoredRecents);
    }
}
