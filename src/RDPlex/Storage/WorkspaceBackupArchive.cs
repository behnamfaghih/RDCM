using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32.SafeHandles;

namespace RDCM;

internal enum BackupProgress { Writing, Verifying, Publishing }

internal enum BackupStep
{
    Validate, SerializeProfiles, SerializeTemplates, SerializeViews, SerializePreferences, CreateArchive,
    WriteManifest, WriteProfiles, WriteTemplates, WriteViews, WritePreferences, CloseArchive, Flush,
    Reopen, ParseManifest, VerifyChecksums, Publish, Rename, Completed, Cleanup
}

internal sealed record BackupPayload(string Name, string Schema, int SchemaVersion, int Bytes, int Count, string Sha256);

internal sealed record BackupManifest(string Format, int FormatVersion, DateTimeOffset CreatedUtc,
    string CreatedByVersion, bool NotesIncluded, ImmutableArray<BackupPayload> Payloads);

internal static class WorkspaceBackupArchive
{
    public const int MaxArchiveBytes = 48 * 1024 * 1024;
    public const string Extension = ".rdcmbackup";
    private const string Format = "RDCM.WorkspaceBackup";
    private const string ManifestName = "manifest.json";
    private const int ManifestLimit = 64 * 1024;

    private sealed record PayloadSpec(string Name, string Schema, int Limit, int MaxCount, BackupStep Serialize, BackupStep Write, int MaxSchema);
    private static readonly PayloadSpec Profiles = new("profiles.json", "RDCM.Profiles", (int)ProfileStore.MaxImportBytes,
        WorkspaceBackupSnapshot.MaxProfiles, BackupStep.SerializeProfiles, BackupStep.WriteProfiles, WorkspaceBackupSnapshot.ProfilesSchemaVersion);
    private static readonly PayloadSpec Templates = new("templates.json", "RDCM.Templates", 1024 * 1024,
        TemplateStore.MaxTemplates, BackupStep.SerializeTemplates, BackupStep.WriteTemplates, WorkspaceBackupSnapshot.TemplatesSchemaVersion);
    private static readonly PayloadSpec Views = new("savedviews.json", "RDCM.SavedViews", 8 * 1024 * 1024,
        SavedViewStore.MaxViews, BackupStep.SerializeViews, BackupStep.WriteViews, 1);
    private static readonly PayloadSpec Preferences = new("preferences.json", "RDCM.PortablePreferences", 2 * 1024 * 1024,
        1, BackupStep.SerializePreferences, BackupStep.WritePreferences, WorkspaceBackupSnapshot.PreferencesSchemaVersion);
    private static readonly PayloadSpec[] Specs = [Profiles, Templates, Views, Preferences];
    private static readonly Dictionary<string, int> ZipLimits = Specs.ToDictionary(spec => spec.Name, spec => spec.Limit,
        StringComparer.Ordinal).Append(new(ManifestName, ManifestLimit)).ToDictionary();
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        MaxDepth = 10,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private static readonly JsonSerializerOptions ManifestJson = new(PayloadJson) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonSerializerOptions WithoutNotesJson = new(PayloadJson)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (type.Type == typeof(BackupProfile))
                        foreach (var property in type.Properties.Where(property =>
                                     property.Name is nameof(BackupProfile.Notes) or nameof(BackupProfile.MultilineNotes)))
                            property.ShouldSerialize = static (_, _) => false;
                }
            }
        }
    };

    public static void Export(string destination, WorkspaceBackupSnapshot snapshot, bool includeNotes,
        CancellationToken cancellation, IProgress<BackupProgress>? progress = null,
        Action<BackupStep, string?>? checkpoint = null, Func<bool>? beginPublication = null, BackupPassphrase? passphrase = null)
    {
        if (passphrase is { Length: 0 } or { IsWellFormed: false })
            throw new ArgumentException("A backup passphrase can't be empty or have a lone surrogate.", nameof(passphrase));
        string? temporary = null;
        void Reach(BackupStep step)
        {
            checkpoint?.Invoke(step, temporary);
            cancellation.ThrowIfCancellationRequested();
        }

        Reach(BackupStep.Validate);
        snapshot.Validate(includeNotes, readingArchive: false, cancellation);
        var stage = BackupProblem.Write;
        try
        {
            using var directory = new WorkspaceBackupDirectory(destination);
            destination = directory.FilePath;
            if (!Path.GetExtension(destination).Equals(Extension, StringComparison.OrdinalIgnoreCase))
                throw new WorkspaceBackupException(BackupProblem.LocalPath, "Choose a filename ending in .rdcmbackup.");
            if (Path.Exists(destination)) throw WorkspaceBackupDirectory.DestinationExists();

            progress?.Report(BackupProgress.Writing);
            var payloads = new[]
            {
                Encode(Profiles, snapshot.Profiles, snapshot.Profiles.Length, includeNotes ? PayloadJson : WithoutNotesJson,
                    snapshot.ProfilesSchema(includeNotes)),
                Encode(Templates, snapshot.Templates, snapshot.Templates.Templates.Length, PayloadJson, snapshot.TemplatesSchema),
                Encode(Views, snapshot.SavedViews, snapshot.SavedViews.Views.Length, PayloadJson, schemaVersion: 1),
                Encode(Preferences, snapshot.Preferences, 1, PayloadJson, snapshot.PreferencesSchema)
            };
            var productVersion = typeof(WorkspaceBackupArchive).Assembly.GetName().Version!.ToString(3);
            var manifest = new BackupManifest(Format, 1, DateTimeOffset.UtcNow, productVersion, includeNotes,
                [.. payloads.Select(payload => payload.Descriptor)]);
            var manifestBytes = Serialize(manifest, ManifestJson, ManifestLimit, cancellation);
            if (payloads.Sum(payload => (long)payload.Bytes.Length) + manifestBytes.Length > MaxArchiveBytes)
                throw SizeLimit();

            temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".rdcm-backup-{Guid.NewGuid():N}.tmp");
            Reach(BackupStep.CreateArchive);
            using var lease = WorkspaceBackupDirectory.CreateTemporary(temporary);
            var published = false;
            try
            {
                // The writer closes before validation. The separate owning lease denies competing writes,
                // replacement or deletion until the verified file is renamed or discarded.
                using (var writer = new FileStream(new SafeFileHandle(lease.DangerousGetHandle(), ownsHandle: false), FileAccess.Write))
                // Sized for the uncompressed entries so the archive is never copied to a larger buffer, and the one buffer
                // that held it in plain form is cleared once it is sealed (security review of D4).
                using (var sealing = passphrase is null ? null
                    : new MemoryStream(manifestBytes.Length + payloads.Sum(payload => payload.Bytes.Length) + 64 * 1024))
                {
                    using (var zip = new ZipArchive((Stream?)sealing ?? writer, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        WriteEntry(zip, ManifestName, manifestBytes, BackupStep.WriteManifest);
                        foreach (var payload in payloads)
                            WriteEntry(zip, payload.Descriptor.Name, payload.Bytes, payload.Spec.Write);
                        Reach(BackupStep.CloseArchive);
                    }
                    // D4: with a passphrase, only the sealed envelope of the finished archive reaches the disk.
                    if (sealing is not null)
                    {
                        try { WorkspaceBackupEnvelope.Seal(sealing.GetBuffer().AsSpan(0, (int)sealing.Length), passphrase!, writer); }
                        finally { CryptographicOperations.ZeroMemory(sealing.GetBuffer()); }
                    }
                    Reach(BackupStep.Flush);
                    writer.Flush(flushToDisk: true);
                }

                stage = BackupProblem.Verification;
                progress?.Report(BackupProgress.Verifying);
                Reach(BackupStep.Reopen);
                using (var reader = new FileStream(temporary, FileMode.Open, FileAccess.Read,
                           FileShare.ReadWrite | FileShare.Delete))
                {
                    BackupManifest verified;
                    try
                    {
                        verified = passphrase is null ? Read(reader, cancellation, Reach) :
                            ReadSealed(reader, passphrase, cancellation, Reach);
                    }
                    catch (WorkspaceBackupException) { throw VerificationError(); }
                    if (verified.CreatedUtc != manifest.CreatedUtc || verified.CreatedByVersion != productVersion ||
                        verified.NotesIncluded != includeNotes || !verified.Payloads.SequenceEqual(manifest.Payloads))
                        throw VerificationError();
                }

                stage = BackupProblem.Publication;
                Reach(BackupStep.Publish);
                directory.Publish(lease, () =>
                {
                    Reach(BackupStep.Rename);
                    if (beginPublication?.Invoke() == false)
                        throw new OperationCanceledException(cancellation);
                    progress?.Report(BackupProgress.Publishing);
                });
                published = true;
                checkpoint?.Invoke(BackupStep.Completed, temporary);
            }
            finally
            {
                if (!published)
                {
                    try { checkpoint?.Invoke(BackupStep.Cleanup, temporary); }
                    finally
                    {
                        if (!WorkspaceBackupDirectory.DeleteOnClose(lease))
                            throw new WorkspaceBackupException(BackupProblem.Write, "RDPlex could not remove its unfinished temporary backup. Check the selected folder for a .rdcm-backup temporary file.");
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
                                              or JsonException or ArgumentException or NotSupportedException or CryptographicException)
        {
            throw stage switch
            {
                BackupProblem.Verification => VerificationError(),
                BackupProblem.Publication => new WorkspaceBackupException(stage, "RDPlex could not publish the verified backup in the selected folder. Choose another location and try again."),
                _ => new WorkspaceBackupException(stage, "RDPlex could not write the backup. Check the selected folder and available disk space.")
            };
        }

        (PayloadSpec Spec, BackupPayload Descriptor, ReadOnlyMemory<byte> Bytes) Encode<T>(
            PayloadSpec spec, T value, int count, JsonSerializerOptions options, int schemaVersion)
        {
            Reach(spec.Serialize);
            var data = Serialize(value, options, spec.Limit, cancellation);
            var descriptor = new BackupPayload(spec.Name, spec.Schema, schemaVersion, data.Length, count, Sha(data.Span));
            return (spec, descriptor, data);
        }

        void WriteEntry(ZipArchive zip, string name, ReadOnlyMemory<byte> bytes, BackupStep step)
        {
            Reach(step);
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.ExternalAttributes = 0;
            using var output = entry.Open();
            for (var offset = 0; offset < bytes.Length;)
            {
                cancellation.ThrowIfCancellationRequested();
                var block = bytes.Span.Slice(offset, Math.Min(64 * 1024, bytes.Length - offset));
                output.Write(block);
                offset += block.Length;
            }
        }
    }

    /// <summary>D4: a passphrase backup needs <paramref name="passphrase"/>; without it the problem is PassphraseRequired.</summary>
    public static BackupManifest Verify(string path, CancellationToken cancellation, BackupPassphrase? passphrase = null)
    {
        try
        {
            using var directory = new WorkspaceBackupDirectory(path);
            using var file = directory.OpenWorkspaceSource() ?? throw new FileNotFoundException();
            return ReadAny(file, passphrase, cancellation);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or ArgumentException or NotSupportedException or
            WorkspaceBackupException { Problem: not (BackupProblem.PassphraseRequired or BackupProblem.WrongPassphrase) })
        {
            throw VerificationError();
        }
    }

    // Used by the exporter's read-back check and the clean-destination verification tooling.
    internal static BackupManifest Verify(Stream file, CancellationToken cancellation, BackupPassphrase? passphrase = null)
    {
        try { return ReadAny(file, passphrase, cancellation); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or
            ArgumentException or NotSupportedException or
            WorkspaceBackupException { Problem: not (BackupProblem.PassphraseRequired or BackupProblem.WrongPassphrase) })
        {
            throw VerificationError();
        }
    }

    private static BackupManifest ReadAny(Stream file, BackupPassphrase? passphrase, CancellationToken cancellation)
    {
        if (!WorkspaceBackupEnvelope.IsSealed(file)) return Read(file, cancellation, null);
        return passphrase is null ? throw WorkspaceBackupEnvelope.PassphraseRequired() : ReadSealed(file, passphrase, cancellation, null);
    }

    // D4: the decrypted archive passes the same reader and limits as a backup without a passphrase.
    private static BackupManifest ReadSealed(Stream file, BackupPassphrase passphrase, CancellationToken cancellation,
        Action<BackupStep>? checkpoint)
    {
        var archive = WorkspaceBackupEnvelope.Open(file, passphrase, cancellation);
        try
        {
            using var content = new MemoryStream(archive, writable: false);
            return Read(content, cancellation, checkpoint);
        }
        finally { CryptographicOperations.ZeroMemory(archive); }
    }

    private static BackupManifest Read(Stream file, CancellationToken cancellation, Action<BackupStep>? checkpoint)
    {
        cancellation.ThrowIfCancellationRequested();
        if (file.Length > MaxArchiveBytes) throw VerificationError();
        var zip = new StoredBackupZip(file, ZipLimits);
        checkpoint?.Invoke(BackupStep.ParseManifest);
        var manifest = Parse<BackupManifest>(zip.Read(ManifestName, cancellation), ManifestJson);
        if (manifest.Format != Format || manifest.FormatVersion != 1 ||
            manifest.CreatedUtc == default || manifest.CreatedUtc.Offset != TimeSpan.Zero ||
            !Version.TryParse(manifest.CreatedByVersion, out var creator) || creator.Build < 0 || creator.Revision != -1 ||
            manifest.Payloads.IsDefault || manifest.Payloads.Length != Specs.Length)
            throw VerificationError();
        var byName = new Dictionary<string, BackupPayload>(StringComparer.Ordinal);
        foreach (var payload in manifest.Payloads)
        {
            if (payload?.Name is null || !byName.TryAdd(payload.Name, payload)) throw VerificationError();
        }
        foreach (var spec in Specs)
        {
            if (!byName.TryGetValue(spec.Name, out var payload) ||
                payload.Schema != spec.Schema || payload.Bytes != zip.Length(spec.Name) ||
                payload.SchemaVersion < 1 || payload.SchemaVersion > spec.MaxSchema ||
                payload.Count < 0 || payload.Count > spec.MaxCount || payload.Sha256?.Length != 64)
                throw VerificationError();
        }
        checkpoint?.Invoke(BackupStep.VerifyChecksums);
        var snapshot = new WorkspaceBackupSnapshot(
            ReadPayload<ImmutableArray<BackupProfile>>(Profiles),
            ReadPayload<BackupTemplates>(Templates),
            ReadPayload<BackupSavedViews>(Views),
            ReadPayload<BackupPreferences>(Preferences));
        snapshot.Validate(manifest.NotesIncluded, readingArchive: true, cancellation);
        // D11/D12, I8: a payload never carries members of a later schema than it says, and needs at least one of the schema it says.
        if (snapshot.ProfilesSchema(manifest.NotesIncluded) != byName[Profiles.Name].SchemaVersion ||
            snapshot.TemplatesSchema != byName[Templates.Name].SchemaVersion ||
            snapshot.PreferencesSchema != byName[Preferences.Name].SchemaVersion) throw VerificationError();
        if (snapshot.Profiles.Length != byName[Profiles.Name].Count ||
            snapshot.Templates.Templates.Length != byName[Templates.Name].Count ||
            snapshot.SavedViews.Views.Length != byName[Views.Name].Count || byName[Preferences.Name].Count != 1)
            throw VerificationError();
        return manifest;

        T ReadPayload<T>(PayloadSpec spec)
        {
            var data = zip.Read(spec.Name, cancellation);
            if (!StringComparer.Ordinal.Equals(Sha(data), byName[spec.Name].Sha256)) throw VerificationError();
            cancellation.ThrowIfCancellationRequested();
            PreflightPayload(data, spec, cancellation);
            return Parse<T>(data, PayloadJson);
        }
    }

    // Bound collection construction before the typed materializer runs, including inside a single profile.
    private static void PreflightPayload(byte[] data, PayloadSpec spec, CancellationToken cancellation)
    {
        Span<int> remaining = stackalloc int[11];
        remaining.Fill(-1);
        var reader = new Utf8JsonReader(data, new JsonReaderOptions { MaxDepth = PayloadJson.MaxDepth });
        var propertyLimit = -1;
        var nextCancellation = 0L;
        while (reader.Read())
        {
            if (reader.BytesConsumed >= nextCancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                nextCancellation = reader.BytesConsumed + 64 * 1024;
            }
            var depth = reader.CurrentDepth;
            var token = reader.TokenType;
            if (depth > 0 && token is not (JsonTokenType.EndArray or JsonTokenType.EndObject) &&
                remaining[depth - 1] >= 0 && remaining[depth - 1]-- == 0)
                throw VerificationError();
            if (token == JsonTokenType.StartArray)
            {
                var limit = depth == 0 && spec == Profiles ? spec.MaxCount : propertyLimit;
                if (limit < 0) throw VerificationError();
                remaining[depth] = limit;
            }
            else if (token == JsonTokenType.EndArray)
            {
                remaining[depth] = -1;
            }
            else if (token == JsonTokenType.String &&
                reader.ValueSpan.Length > (spec == Profiles ? WorkspaceBackupSnapshot.MaxNotesBytes : WorkspaceBackupSnapshot.MaxTextBytes) * 6)
            {
                throw VerificationError();
            }
            // Matching a member name unescapes it. An escape the reader can't unescape, such as an unpaired surrogate, throws
            // InvalidOperationException, which fails like any other malformed payload.
            try { propertyLimit = token != JsonTokenType.PropertyName ? -1 : ArrayLimit(ref reader, spec); }
            catch (InvalidOperationException) { throw VerificationError(); }
        }
    }

    private static int ArrayLimit(ref Utf8JsonReader reader, PayloadSpec spec)
    {
        if (reader.CurrentDepth == 2 && spec == Profiles && reader.ValueTextEquals("Tags"u8))
            return ProfileTags.MaxCount;
        if (reader.CurrentDepth == 3 && spec == Templates && reader.ValueTextEquals("Tags"u8))
            return ProfileTags.MaxCount;
        if (reader.CurrentDepth != 1) return -1;
        if (spec == Templates && reader.ValueTextEquals("Templates"u8)) return spec.MaxCount;
        if (spec == Views && reader.ValueTextEquals("Views"u8)) return spec.MaxCount;
        if (spec == Preferences && reader.ValueTextEquals("CollapsedGroups"u8)) return AppSettings.MaxCollapsedGroups;
        if (spec == Preferences && reader.ValueTextEquals("FavoriteProfileIds"u8)) return WorkspaceBackupSnapshot.MaxProfiles;
        if (spec == Preferences && reader.ValueTextEquals("PinnedViews"u8)) return AppSettings.MaxPinnedViews;
        return -1;
    }

    private static T Parse<T>(byte[] bytes, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<T>(bytes, options) ?? throw VerificationError();

    private static ReadOnlyMemory<byte> Serialize<T>(T value, JsonSerializerOptions options, int limit,
        CancellationToken cancellation)
    {
        using var buffer = new BoundedJsonBuffer(limit, cancellation);
        JsonSerializer.Serialize(buffer, value, options);
        return buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
    }

    private static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static WorkspaceBackupException SizeLimit() => new(BackupProblem.Limit,
        "The workspace exceeds RDPlex’s supported backup size. Try excluding Notes if they are selected.");

    private static WorkspaceBackupException VerificationError() => new(BackupProblem.Verification,
        "RDPlex could not verify the workspace backup.");

    private sealed class BoundedJsonBuffer(int limit, CancellationToken cancellation) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Position + buffer.Length > limit) throw SizeLimit();
            // MemoryStream's span overload dispatches through the array overload on derived types.
            EnsureSpace(buffer.Length);
            buffer.CopyTo(GetBuffer().AsSpan((int)Position));
            Position += buffer.Length;
        }

        private void EnsureSpace(int count)
        {
            var end = Position + count;
            if (end > Length) SetLength(end);
        }
    }
}
