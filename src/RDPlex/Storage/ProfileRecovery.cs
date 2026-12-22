using System.Globalization;
using System.IO;
using System.Text.Json;

namespace RDCM;

public sealed class ProfileSourceChangedException : InvalidOperationException
{
    public ProfileSourceChangedException()
        : base("The saved connections changed outside RDPlex or could not be verified. Your connection changes were not saved. Reopen RDPlex and try again.")
    {
    }

    /// <summary>The save failed after the connections backup was kept aside, and the backup couldn't safely go back.
    /// <paramref name="keptFileName"/> is the name RDCM generated for it, never text from the file.</summary>
    internal ProfileSourceChangedException(string keptFileName, Exception innerException)
        : base("The saved connections changed outside RDPlex or could not be verified. Your connection changes were not saved. " +
            $"The connections backup was kept unchanged as {keptFileName} in the same folder, so a later save can't replace it; " +
            "compare it with your connections. Reopen RDPlex and try again.", innerException)
    {
    }
}

public sealed record ProfileRecoveryPoint(string FilePath, DateTimeOffset CreatedAt)
{
    public string? UpgradeVersion { get; init; }
    public bool IsUpgradeCheckpoint => UpgradeVersion is not null;
    public string DisplayName => (UpgradeVersion is { } version ? $"Before {version} connection changes · " : "") +
        CreatedAt.LocalDateTime.ToString("d MMMM yyyy", CultureInfo.CurrentCulture) + ", " + CreatedAt.LocalDateTime.ToString("T", CultureInfo.CurrentCulture);
}

public sealed partial class ProfileStore
{
    public const int MaxRecoveryPoints = 5;
    private const string RecoveryTimestamp = "yyyyMMdd'T'HHmmssfffffff'Z'";
    private const string TagsCheckpointVersion = "1.3.0";
    private const string PreviousCheckpointVersion = "1.2.0";
    // TD-01 rule 3 for B2: the release that first writes a profile's Display member, as planned in the roadmap.
    internal const string DisplayCheckpointVersion = "1.7.0";
    // TD-01 rule 3 for A8/A15: the release that first writes a profile's Environment member, as planned in the roadmap.
    internal const string EnvironmentCheckpointVersion = "1.9.0";
    // TD-01 rule 3 for B7: the release that first writes a profile's AdminSession member.
    internal const string AdminSessionCheckpointVersion = "2.1.0";
    // TD-01 rule 3 for B13: the release that first writes a profile's Gateway member, as planned (the next after 2.3.0).
    internal const string GatewayCheckpointVersion = "2.4.0";
    // TD-01 rule 3 for A13: the release that first writes a profile's WakeOnLan member, as planned (the next after 2.4.0).
    internal const string WakeOnLanCheckpointVersion = "2.5.0";
    private bool _displayCheckpointChecked;
    private bool _environmentCheckpointChecked;
    private bool _adminSessionCheckpointChecked;
    private bool _gatewayCheckpointChecked;
    private bool _wakeOnLanCheckpointChecked;
    private string RecoveryDirectory => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FilePath))!, "profile-recovery");

    /// <summary>The folder holding recovery points and upgrade checkpoints, which an export must never replace.</summary>
    internal string RecoveryFolder => RecoveryDirectory;
    private string UpgradeDirectory(string version) => Path.Combine(RecoveryDirectory, $"before-{version}");

    public static List<ConnectionProfile> ReadImport(string path) => ReadImport(path, out _);

    /// <summary>Reads an export. Members this version doesn't recognise are never imported.</summary>
    public static List<ConnectionProfile> ReadImport(string path, out string? unrecognisedField)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxImportBytes)
        {
            throw new InvalidDataException($"Choose a connection export no larger than {MaxImportBytes / (1024 * 1024)} MiB.");
        }
        using var reader = new StreamReader(file);
        return Deserialize(reader.ReadToEnd(), out unrecognisedField);
    }

    public IReadOnlyList<ProfileRecoveryPoint> GetRecoveryPoints() =>
        EnumerateRecoveryPoints(RecoveryDirectory).Take(MaxRecoveryPoints).Concat(UpgradePoints(WakeOnLanCheckpointVersion))
            .Concat(UpgradePoints(GatewayCheckpointVersion))
            .Concat(UpgradePoints(AdminSessionCheckpointVersion))
            .Concat(UpgradePoints(EnvironmentCheckpointVersion))
            .Concat(UpgradePoints(DisplayCheckpointVersion))
            .Concat(UpgradePoints(TagsCheckpointVersion)).Concat(UpgradePoints(PreviousCheckpointVersion)).ToArray();

    private IEnumerable<ProfileRecoveryPoint> UpgradePoints(string version) =>
        EnumerateRecoveryPoints(UpgradeDirectory(version)).Take(1).Select(point => point with { UpgradeVersion = version });

    public ProfileChangePlan PreviewImport(IReadOnlyList<ConnectionProfile> current, string path) =>
        BindToSource(ProfileChangePlan.Import(current, ReadImport(path, out var unrecognised), unrecognised));

    /// <summary>Reviews .rdp files without writing anything; the selected files are only read.</summary>
    public ProfileChangePlan PreviewRdpImport(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<string> paths) =>
        BindToSource(ProfileChangePlan.ImportRdp(current, RdpFileImport.ReadAll(paths, current.Select(profile => profile.Name))));

    /// <summary>A11: reviews new connections from a pasted list, bound to the saved revision it was reviewed against.</summary>
    public ProfileChangePlan PreviewAddSeveral(IReadOnlyList<ConnectionProfile> current, IReadOnlyList<HostListEntry> entries,
        string group, string username) => BindToSource(ProfileChangePlan.AddSeveral(current, entries, group, username));

    public ProfileChangePlan PreviewRestore(IReadOnlyList<ConnectionProfile> current, ProfileRecoveryPoint point) =>
        BindToSource(ProfileChangePlan.Restore(current, ReadRecoveryPoint(point)));

    public ProfileChangePlan PreviewTagChange(IReadOnlyList<ConnectionProfile> current, string tag, string? replacement) =>
        BindToSource(ProfileChangePlan.ChangeTags(current, tag, replacement));

    /// <summary>A3: reviews one change to the selected profiles, bound to the saved revision it was reviewed against.</summary>
    public ProfileChangePlan PreviewBulkEdit(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected,
        BulkProfileEdit edit) => BindToSource(ProfileChangePlan.BulkEdit(current, selected, edit));

    /// <summary>A17: reviews moving the selected profiles to one group, bound to the saved revision it was reviewed against.</summary>
    public ProfileChangePlan PreviewMoveToGroup(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected,
        string group) => BindToSource(ProfileChangePlan.MoveToGroup(current, selected, group));

    /// <summary>A8: reviews copying a template's values into the selected profiles, bound to the saved revision it was reviewed against.</summary>
    public ProfileChangePlan PreviewApplyTemplate(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected,
        ConnectionTemplate template) => BindToSource(ProfileChangePlan.ApplyTemplate(current, selected, template));

    /// <summary>A3: reviews removing the selected profiles, bound to the saved revision it was reviewed against.</summary>
    public ProfileChangePlan PreviewBulkRemove(IReadOnlyList<ConnectionProfile> current, IReadOnlyCollection<Guid> selected) =>
        BindToSource(ProfileChangePlan.BulkRemove(current, selected));

    /// <summary>A18: reviews a workspace check's fixes, bound to the saved revision it was checked against.</summary>
    public ProfileChangePlan PreviewWorkspaceCheck(IReadOnlyList<ConnectionProfile> current, WorkspaceCheckResult result) =>
        BindToSource(ProfileChangePlan.WorkspaceFix(current, result));

    /// <summary>A20: the revision of the file this store last read or wrote, while it is a usable, recognised primary.</summary>
    internal string? UndoRevision => _sourceKnown && !_primaryUnusable && !_newerFormat && !RecoveredFromBackup ? _primaryRevision : null;

    // Undo can restore an earlier file revision without reviving its undo step.
    private object? _latestUndoToken;
    internal void RegisterUndo(ProfileUndo undo) => _latestUndoToken = undo.Token;

    /// <summary>
    /// A20 (TD-10): the plan that puts back the profiles from before the last change. Refused with
    /// <see cref="ProfileUndoUnavailableException"/> unless the file is still exactly the one that change saved, so Undo
    /// can never overwrite a later change made in RDCM or outside it. Apply then writes a recovery point first.
    /// </summary>
    internal ProfileChangePlan PreviewUndo(IReadOnlyList<ConnectionProfile> current, ProfileUndo undo)
    {
        if (!ReferenceEquals(_latestUndoToken, undo.Token) || UndoRevision != undo.Revision ||
            WorkspaceFileWrite.ReadRevision(FilePath) != undo.Revision)
            throw new ProfileUndoUnavailableException();
        return BindToSource(ProfileChangePlan.Undo(current, undo.Before));
    }

    private ProfileChangePlan BindToSource(ProfileChangePlan plan)
    {
        EnsureCurrentSource();
        plan.SourceStore = this;
        plan.SourceRevision = (_primaryRevision, _backupRevision);
        return plan;
    }

    private static IEnumerable<ProfileRecoveryPoint> EnumerateRecoveryPoints(string directory)
    {
        try
        {
            return Directory.GetFiles(directory, "*.json")
                .Select(path => ParseRecoveryPoint(path, out _))
                .OfType<ProfileRecoveryPoint>()
                .OrderByDescending(point => point.CreatedAt);
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public List<ConnectionProfile> ReadRecoveryPoint(ProfileRecoveryPoint point)
    {
        var path = Path.GetFullPath(point.FilePath);
        var directory = Path.GetDirectoryName(path);
        if ((!string.Equals(directory, RecoveryDirectory, StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(WakeOnLanCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(GatewayCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(AdminSessionCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(EnvironmentCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(DisplayCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(TagsCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(PreviousCheckpointVersion), StringComparison.OrdinalIgnoreCase)) ||
            ParseRecoveryPoint(path, out var expectedRevision) is null)
        {
            throw new InvalidDataException("Choose a recovery point created by this RDPlex connection store.");
        }
        var data = File.ReadAllBytes(path);
        if (Revision(data) != expectedRevision)
        {
            throw new InvalidDataException("The recovery point failed its integrity check.");
        }
        return DeserializeInventory(data);
    }

    /// <summary>Applies a reviewed plan only after a verified recovery point has been written.</summary>
    public ProfileRecoveryPoint Apply(ProfileChangePlan plan) => WorkspaceFileWrite.Locked(FilePath, () =>
    {
        if (!plan.CanApply)
        {
            throw new InvalidOperationException("This plan has no applicable changes.");
        }
        if (!ReferenceEquals(plan.SourceStore, this) || plan.SourceRevision != (_primaryRevision, _backupRevision))
        {
            throw new ProfileSourceChangedException();
        }
        EnsureCurrentSource();
        if (_newerFormat)
            throw new NotSupportedException(NewerFormatMessage);
        if (_primaryUnusable && !RecoveredFromBackup && !plan.IsRestore)
            throw new InvalidDataException("Restore a verified recovery point before saving over the damaged connections.");
        PreservedNewerDataPath = null;
        PreservedBackupHadDroppedDetails = false;
        PreserveUpgradeCheckpoint(allowInvalidSource: plan.IsRestore);
        var point = CreateRecoveryPoint(plan.Before);
        try
        {
            SaveCore(plan.After, reviewed: true);
        }
        finally
        {
            RetainRecoveryPoints(point);
        }
        return point;
    });

    // Keep the verified point even if replacing the profile file fails.
    private void RetainRecoveryPoints(ProfileRecoveryPoint point)
    {
        try
        {
            foreach (var expired in EnumerateRecoveryPoints(RecoveryDirectory)
                         .Where(item => item.FilePath != point.FilePath).Skip(MaxRecoveryPoints - 1))
            {
                TransientFileRetry.TryDelete(expired.FilePath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("Old profile recovery points could not be cleaned up.", exception);
        }
    }

    private void PreserveUpgradeCheckpoint(bool allowInvalidSource = false)
    {
        if (!_preserveUpgradeCheckpoint || _upgradeCheckpointChecked)
        {
            return;
        }
        var directory = UpgradeDirectory(TagsCheckpointVersion);
        if (EnumerateRecoveryPoints(directory).FirstOrDefault() is { } existing)
        {
            _ = ReadRecoveryPoint(existing);
        }
        else if (ReadIfPresent(RecoveredFromBackup ? BackupPath : FilePath) is { } bytes)
        {
            if (_sourceKnown)
            {
                EnsureCurrentSource();
            }
            try
            {
                var profiles = DeserializeInventory(Decode(bytes), out var unrecognised);
                // Details this version doesn't recognise stay only in the file kept aside; the checkpoint holds recognised data.
                CreateRecoveryPoint(unrecognised is null ? bytes : JsonSerializer.SerializeToUtf8Bytes(profiles, JsonOptions), directory);
            }
            catch (JsonException) when (allowInvalidSource && _primaryUnusable)
            {
                // An explicit restore will keep the unreadable source as a separate corrupt copy.
            }
        }
        _upgradeCheckpointChecked = true;
    }

    /// <summary>
    /// TD-01 rule 3 for B2: before the first save that writes a Display member, keep the file as it was (recognised data
    /// only, like the 1.3.0 checkpoint) under before-1.7.0, once. Data that already has display preferences gets none, so
    /// the checkpoint is always from before them. Runs inside the save, after its source check. A14's MultilineNotes
    /// member is written first by the same release, so the first save with it keeps the same checkpoint.
    /// </summary>
    private void PreserveDisplayCheckpoint(IReadOnlyCollection<ConnectionProfile> inventory)
    {
        PreserveMemberCheckpoint(inventory, DisplayCheckpointVersion, WritesNoNewerMember, ref _displayCheckpointChecked);
        // A8/A15: the same rule for the Environment member 1.9.0 adds, under before-1.9.0. A file that already has display
        // preferences but no environment is kept there, so a 1.7 or 1.8 build can restore it.
        PreserveMemberCheckpoint(inventory, EnvironmentCheckpointVersion, profile => profile.Environment is null,
            ref _environmentCheckpointChecked);
        // B7: the same rule for the AdminSession member 2.1.0 adds, under before-2.1.0.
        PreserveMemberCheckpoint(inventory, AdminSessionCheckpointVersion, profile => !profile.AdminSession,
            ref _adminSessionCheckpointChecked);
        // B13: the same rule for the Gateway member, under before-2.4.0; B10's ReconnectAttempts is new in the same release.
        PreserveMemberCheckpoint(inventory, GatewayCheckpointVersion, profile => profile.Gateway is null && profile.ReconnectAttempts is null,
            ref _gatewayCheckpointChecked);
        // A13: the same rule for the WakeOnLan member, under before-2.5.0.
        PreserveMemberCheckpoint(inventory, WakeOnLanCheckpointVersion, profile => profile.WakeOnLan is null,
            ref _wakeOnLanCheckpointChecked);
    }

    private void PreserveMemberCheckpoint(IReadOnlyCollection<ConnectionProfile> inventory, string version,
        Func<ConnectionProfile, bool> writesNoNewerMember, ref bool checkedOnce)
    {
        if (!_preserveUpgradeCheckpoint || checkedOnce || inventory.All(writesNoNewerMember))
        {
            return;
        }
        var directory = UpgradeDirectory(version);
        if (EnumerateRecoveryPoints(directory).FirstOrDefault() is { } existing)
        {
            _ = ReadRecoveryPoint(existing);
        }
        else if (ReadIfPresent(RecoveredFromBackup ? BackupPath : FilePath) is { } bytes)
        {
            List<ConnectionProfile> profiles;
            string? unrecognised;
            try
            {
                profiles = DeserializeInventory(Decode(bytes), out unrecognised);
            }
            catch (JsonException) when (_primaryUnusable)
            {
                // A restore over damaged profiles keeps the damaged file as its own copy; there is nothing recognised to keep.
                return;
            }
            // Null entries are invalid rows the window skips; they hold no member.
            if (profiles.OfType<ConnectionProfile>().All(writesNoNewerMember))
            {
                CreateRecoveryPoint(unrecognised is null ? bytes : JsonSerializer.SerializeToUtf8Bytes(profiles, JsonOptions), directory);
            }
        }
        checkedOnce = true;
    }

    private static bool WritesNoNewerMember(ConnectionProfile profile) => profile.Display is null && !profile.HasMultilineNotes;

    private ProfileRecoveryPoint CreateRecoveryPoint(IReadOnlyList<ConnectionProfile> profiles) =>
        CreateRecoveryPoint(JsonSerializer.SerializeToUtf8Bytes(profiles, JsonOptions), RecoveryDirectory);

    private static ProfileRecoveryPoint CreateRecoveryPoint(byte[] data, string directory)
    {
        Directory.CreateDirectory(directory);
        var createdAt = DateTimeOffset.UtcNow;
        var timestamp = createdAt.ToString(RecoveryTimestamp, CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, $"{timestamp}-{Guid.NewGuid():N}-{Revision(data)}.json");
        var temporaryPath = path + ".tmp";
        try
        {
            WorkspaceFileWrite.WriteDurably(temporaryPath, data);
            if (!File.ReadAllBytes(temporaryPath).AsSpan().SequenceEqual(data))
            {
                throw new IOException("The recovery point could not be verified.");
            }
            File.Move(temporaryPath, path);
            return new(path, createdAt);
        }
        finally
        {
            TransientFileRetry.TryDelete(temporaryPath);
        }
    }

    private static ProfileRecoveryPoint? ParseRecoveryPoint(string path, out string revision)
    {
        revision = "";
        var parts = Path.GetFileNameWithoutExtension(path).Split('-');
        if (parts.Length != 3 || !Guid.TryParseExact(parts[1], "N", out _) ||
            parts[2].Length != 64 || !parts[2].All(char.IsAsciiHexDigit) ||
            !DateTimeOffset.TryParseExact(parts[0], RecoveryTimestamp, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var createdAt))
        {
            return null;
        }
        revision = parts[2].ToUpperInvariant();
        return new(path, createdAt);
    }

}
