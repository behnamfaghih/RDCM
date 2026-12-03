using System.Globalization;
using System.IO;
using System.Text.Json;

namespace RDCM;

public sealed class ProfileSourceChangedException : InvalidOperationException
{
    public ProfileSourceChangedException()
        : base("The saved connections changed outside RDCM. Reopen RDCM before applying this change.")
    {
    }
}

public sealed record ProfileRecoveryPoint(string FilePath, DateTimeOffset CreatedAt)
{
    public string? UpgradeVersion { get; init; }
    public bool IsUpgradeCheckpoint => UpgradeVersion is not null;
    public string DisplayName => (UpgradeVersion is { } version ? $"Before {version} profile changes · " : "") +
        CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.CurrentCulture);
}

public sealed partial class ProfileStore
{
    public const int MaxRecoveryPoints = 5;
    private const string RecoveryTimestamp = "yyyyMMdd'T'HHmmssfffffff'Z'";
    private const string TagsCheckpointVersion = "1.3.0";
    private const string PreviousCheckpointVersion = "1.2.0";
    private string RecoveryDirectory => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FilePath))!, "profile-recovery");
    private string UpgradeDirectory(string version) => Path.Combine(RecoveryDirectory, $"before-{version}");

    public static List<ConnectionProfile> ReadImport(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxImportBytes)
        {
            throw new InvalidDataException($"Choose a profile export no larger than {MaxImportBytes / (1024 * 1024)} MiB.");
        }
        using var reader = new StreamReader(file);
        return Deserialize(reader.ReadToEnd());
    }

    public IReadOnlyList<ProfileRecoveryPoint> GetRecoveryPoints() =>
        EnumerateRecoveryPoints(RecoveryDirectory).Take(MaxRecoveryPoints)
            .Concat(UpgradePoints(TagsCheckpointVersion)).Concat(UpgradePoints(PreviousCheckpointVersion)).ToArray();

    private IEnumerable<ProfileRecoveryPoint> UpgradePoints(string version) =>
        EnumerateRecoveryPoints(UpgradeDirectory(version)).Take(1).Select(point => point with { UpgradeVersion = version });

    public ProfileChangePlan PreviewImport(IReadOnlyList<ConnectionProfile> current, string path) =>
        BindToSource(ProfileChangePlan.Import(current, ReadImport(path)));

    public ProfileChangePlan PreviewRestore(IReadOnlyList<ConnectionProfile> current, ProfileRecoveryPoint point) =>
        BindToSource(ProfileChangePlan.Restore(current, ReadRecoveryPoint(point)));

    public ProfileChangePlan PreviewTagChange(IReadOnlyList<ConnectionProfile> current, string tag, string? replacement) =>
        BindToSource(ProfileChangePlan.ChangeTags(current, tag, replacement));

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
             !string.Equals(directory, UpgradeDirectory(TagsCheckpointVersion), StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(directory, UpgradeDirectory(PreviousCheckpointVersion), StringComparison.OrdinalIgnoreCase)) ||
            ParseRecoveryPoint(path, out var expectedRevision) is null)
        {
            throw new InvalidDataException("Choose a recovery point created by this RDCM profile store.");
        }
        var data = File.ReadAllBytes(path);
        if (Revision(data) != expectedRevision)
        {
            throw new InvalidDataException("The recovery point failed its integrity check.");
        }
        return DeserializeInventory(data);
    }

    /// <summary>Applies a reviewed plan only after a verified recovery point has been written.</summary>
    public ProfileRecoveryPoint Apply(ProfileChangePlan plan)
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
        if (_primaryUnusable && !RecoveredFromBackup && !plan.IsRestore)
            throw new InvalidDataException("Restore a verified recovery point before saving over the damaged profiles.");
        PreserveUpgradeCheckpoint(allowInvalidSource: plan.IsRestore);
        var point = CreateRecoveryPoint(plan.Before);
        try
        {
            Save(plan.After, requireCurrentSource: true);
        }
        finally
        {
            RetainRecoveryPoints(point);
        }
        return point;
    }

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
                _ = DeserializeInventory(bytes);
                CreateRecoveryPoint(bytes, directory);
            }
            catch (JsonException) when (allowInvalidSource && _primaryUnusable)
            {
                // An explicit restore will keep the unreadable source as a separate corrupt copy.
            }
        }
        _upgradeCheckpointChecked = true;
    }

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
            WriteDurably(temporaryPath, data);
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

    private static void WriteDurably(string path, byte[] data)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(data);
        file.Flush(flushToDisk: true);
    }
}
