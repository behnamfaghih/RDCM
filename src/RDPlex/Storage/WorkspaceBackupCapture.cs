using System.Collections.Immutable;
using System.IO;

namespace RDCM;

internal static class WorkspaceBackupCapture
{
    // The owner calls this synchronously on its dispatcher. Read handles exclude writers and renames until
    // the copy is complete, including writers in another Windows session. Missing files are checked again
    // while those handles are held. No dispatcher work is pumped while assembling the snapshot.
    public static WorkspaceBackupSnapshot Take(ProfileStore profiles, AppSettingsStore settings, TemplateStore templates,
        SavedViewStore views, IReadOnlyCollection<ConnectionProfile> currentProfiles, IReadOnlyList<SavedView> currentViews,
        string appearance, bool compact, bool sidebarCollapsed, IEnumerable<string> collapsedGroups,
        IEnumerable<Guid> favourites, IEnumerable<Guid> pinnedViews, bool confirmProduction, bool reopenSessions,
        bool arrowKeysLeaveSession, CancellationToken cancellation, Action? beforeSourceChecks = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (currentProfiles.Count > WorkspaceBackupSnapshot.MaxProfiles)
            throw new WorkspaceBackupException(BackupProblem.Limit, "There are too many connections for one workspace backup.");
        try
        {
            using var profilePath = new WorkspaceBackupDirectory(profiles.FilePath, allowMissingDirectory: true);
            using var settingsPath = new WorkspaceBackupDirectory(settings.FilePath, allowMissingDirectory: true);
            using var viewsPath = new WorkspaceBackupDirectory(views.WorkspaceFilePath, allowMissingDirectory: true);
            using var templatePath = new WorkspaceBackupDirectory(templates.WorkspaceFilePath, allowMissingDirectory: true);
            using var profileFile = profilePath.OpenWorkspaceSource();
            using var settingsFile = settingsPath.OpenWorkspaceSource();
            using var viewsFile = viewsPath.OpenWorkspaceSource();
            using var templateFile = templatePath.OpenWorkspaceSource();
            var sources = new[] { (profilePath, profileFile, true), (settingsPath, settingsFile, false),
                (viewsPath, viewsFile, true), (templatePath, templateFile, true) };
            using var nameChanges = new WorkspaceSourceNameChanges(sources.Where(source => source.Item2 is null)
                .Select(source => source.Item1.PinnedDirectory));
            // These limits bound source hashing, allowing overhead for native indented storage and excluded fields.
            if (!profiles.MatchesWorkspaceRevision(WorkspaceBackupDirectory.Revision(profileFile, 128L * 1024 * 1024, cancellation)) ||
                !settings.MatchesWorkspaceRevision(WorkspaceBackupDirectory.Revision(settingsFile, 16 * 1024 * 1024, cancellation)) ||
                !views.MatchesWorkspaceRevision(WorkspaceBackupDirectory.Revision(viewsFile, 8 * 1024 * 1024, cancellation)))
                throw SourceChanged();

            var portableProfiles = ImmutableArray.CreateBuilder<BackupProfile>(currentProfiles.Count);
            foreach (var profile in currentProfiles)
            {
                cancellation.ThrowIfCancellationRequested();
                if (profile is null || !profile.HasValidTags || profile.Notes is null)
                    throw WorkspaceBackupSnapshot.Invalid("A connection is invalid. Check your connections before backing up.");
                portableProfiles.Add(BackupProfile.Capture(profile));
            }

            var allTemplates = templateFile is null ? [] : TemplateStore.ReadForWorkspace(templateFile);
            // A pin whose view was removed stays in the settings until pins are next saved, and is ignored everywhere.
            var pins = pinnedViews.Where(id => currentViews.Any(view => view.Id == id)).ToImmutableArray();
            var snapshot = new WorkspaceBackupSnapshot(portableProfiles.MoveToImmutable(),
                new(1, [.. allTemplates.Select(BackupTemplate.Capture)]),
                new(1, [.. currentViews.Select(view => new BackupSavedView(view.Id, view.Name, view.Search, view.Mode))]),
                new(appearance, compact, sidebarCollapsed, [.. collapsedGroups.Order(StringComparer.OrdinalIgnoreCase)],
                    [.. favourites.Order()])
                {
                    PinnedViews = pins.IsEmpty ? null : pins, ConfirmProductionConnections = confirmProduction ? null : false,
                    ReopenSessionsAtStartup = reopenSessions, ArrowKeysLeaveSession = arrowKeysLeaveSession
                });
            beforeSourceChecks?.Invoke();
            foreach (var (path, file, checkBackup) in sources)
                ConfirmSource(path, file, checkBackup);
            nameChanges.RequireQuiet();
            cancellation.ThrowIfCancellationRequested();
            return snapshot;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            throw WorkspaceBackupSnapshot.Invalid("A workspace store is invalid or uses an unsupported format. Check your connections, templates, Saved Views and preferences before backing up.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw SourceChanged();
        }
    }

    private static void ConfirmSource(WorkspaceBackupDirectory path, FileStream? original, bool checkBackup)
    {
        if (original is not null) return;
        path.ConfirmMissingDirectory();
        using var current = path.OpenWorkspaceSource();
        using var backup = checkBackup ? path.OpenWorkspaceSource(".bak") : null;
        if (current is not null || backup is not null) throw SourceChanged();
    }

    internal static WorkspaceBackupException SourceChanged() => new(BackupProblem.SourceChanged,
        "Workspace data is unavailable or changed outside this window. Reopen RDPlex, resolve any recovery notices, and try again.");
}
