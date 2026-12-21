using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using RDCM;

internal static partial class WorkspaceBackupChecks
{
    private static void AdversarialArchives() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var original = Path.Combine(folder, "source.rdcmbackup");
        WorkspaceBackupArchive.Export(original, fixture.Capture(), false, CancellationToken.None);
        var good = ReadEntries(original);
        var data = File.ReadAllBytes(original);
        var candidate = Path.Combine(folder, "candidate.rdcmbackup");
        var staged = Path.Combine(folder, "clean-staging");

        CheckZip("extra entry", [.. good, ("extra.json", "{}"u8.ToArray())]);
        CheckZip("duplicate manifest", [.. good[..^1], ("manifest.json", good[0].Data)]);
        foreach (var name in new[] { "MANIFEST.JSON", "../manifest.json",
                     "/manifest.json", "x/profiles.json", @"x\profiles.json", "manifeſt.json", "C:/manifest.json" })
            CheckZip(name, [(name, good[0].Data), .. good[1..]]);
        CheckZip("missing preferences", good[..^1]);
        CheckZip("symlink", good, attributes: 0xa1ff0000);
        CheckZip("compression", good, level: CompressionLevel.Fastest);
        CheckZip("oversized manifest", [.. good.Select(pair => pair.Name == "manifest.json" ?
            (pair.Name, new byte[64 * 1024 + 1]) : pair)]);

        var central = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(data.Length - 6, sizeof(uint)));
        Corrupt("central signature", bytes => bytes[central] = 0);
        Corrupt("encrypted flags", bytes => bytes[central + 8] |= 1);
        Corrupt("unsupported method", bytes => bytes[central + 10] = 99);
        Corrupt("local entry name differs", bytes => bytes[30] = (byte)'X');
        Corrupt("declared length overflows", bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 24), uint.MaxValue));
        Corrupt("local entry overlaps", bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 42), 1u));
        Corrupt("ZIP64 field", bytes => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(central + 30), 16));
        Corrupt("entry CRC", bytes => bytes[43] ^= 1);
        File.WriteAllBytes(candidate, data[..^1]);
        Reject("truncated");
        using (var oversized = File.Create(candidate)) oversized.SetLength(WorkspaceBackupArchive.MaxArchiveBytes + 1L);
        Reject("oversized archive");

        TestManifest("unknown version", manifest => manifest["formatVersion"] = 2);
        TestManifest("impossible count", manifest => manifest["payloads"]![0]!["count"] = 50_001);
        TestManifest("legal but incorrect count", manifest => manifest["payloads"]![0]!["count"] = 0);
        TestManifest("checksum mismatch", manifest => manifest["payloads"]![0]!["sha256"] = new string('A', 64));
        TestManifest("byte count mismatch", manifest => manifest["payloads"]![0]!["bytes"] = -1);
        TestManifest("swapped descriptor", manifest => manifest["payloads"]![0]!["name"] = "preferences.json");
        TestManifest("unknown payload schema", manifest => manifest["payloads"]![0]!["schemaVersion"] = 2);
        TestManifest("notes mismatch in manifest", manifest => manifest["notesIncluded"] = true);
        TestManifest("local timestamp", manifest => manifest["createdUtc"] = "2026-12-07T10:00:00+11:00");
        TestManifest("unknown manifest field", manifest => manifest["user"] = "synthetic");
        TestRaw("malformed manifest", "manifest.json", "["u8.ToArray());
        TestRaw("duplicate manifest property", "manifest.json", Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(good[0].Data).Insert(1, "\"formatVersion\":1,")));
        TestRaw("malformed payload", "profiles.json", "["u8.ToArray());
        TestRaw("invalid UTF-8", "profiles.json", [0x5b, 0x22, 0xff, 0x22, 0x5d]);
        TestRaw("excessive depth", "profiles.json", Encoding.UTF8.GetBytes(new string('[', 28) + new string(']', 28)));
        TestPayload("notes present when disabled", "profiles.json", profiles => profiles[0]!["Notes"] = "");
        TestPayload("explicit null Notes", "profiles.json", profiles => profiles[0]!["Notes"] = null);
        TestPayload("missing stable ID", "profiles.json", profiles => profiles[0]!.AsObject().Remove("Id"));
        TestPayload("invalid ID", "profiles.json", profiles => profiles[0]!["Id"] = "not-a-guid");
        TestPayload("malformed port", "profiles.json", profiles => profiles[0]!["Port"] = "3389");
        TestPayload("unsupported local resource value", "profiles.json", profiles => profiles[0]!["LocalResources"]!["Clipboard"] = 3);
        TestPayload("derived property", "profiles.json", profiles => profiles[0]!["Address"] = "example.test");
        TestPayload("too many tags", "profiles.json", profiles =>
            profiles[0]!["Tags"] = new JsonArray([.. Enumerable.Range(1, 21).Select(i => (JsonNode?)JsonValue.Create($"Tag {i:d2}"))]));
        TestPayload("duplicate ID", "profiles.json", profiles =>
        {
            var second = profiles[0]!.DeepClone();
            second["Name"] = "A different profile";
            profiles.AsArray().Add(second);
        }, count: 2);
        TestPayload("duplicate name", "profiles.json", profiles =>
        {
            var second = profiles[0]!.DeepClone();
            second["Id"] = Guid.NewGuid();
            profiles.AsArray().Add(second);
        }, count: 2);
        TestPayload("dangling Favourite", "preferences.json", settings =>
            settings["FavoriteProfileIds"] = new JsonArray(JsonValue.Create(Guid.NewGuid())));
        TestPayload("machine-specific preference", "preferences.json", settings => settings["SidebarWidth"] = 400);
        TestPayload("unrecognized appearance", "preferences.json", settings => settings["Appearance"] = "High Contrast");
        TestPayload("new Saved View schema", "savedviews.json", views => views["Version"] = 2);
        TestPayload("unknown template field", "templates.json", templates => templates["Templates"]![0]!["Credential"] = "canary");

        void CheckZip(string label, (string Name, byte[] Data)[] entries, uint attributes = 0,
            CompressionLevel level = CompressionLevel.NoCompression)
        {
            using (var zip = new ZipArchive(File.Create(candidate), ZipArchiveMode.Create))
                foreach (var (name, entryBytes) in entries)
                {
                    var entry = zip.CreateEntry(name, level);
                    entry.ExternalAttributes = unchecked((int)attributes);
                    using var stream = entry.Open();
                    stream.Write(entryBytes);
                }
            Reject(label);
        }

        void Corrupt(string label, Action<byte[]> change)
        {
            var bytes = data.ToArray();
            change(bytes);
            File.WriteAllBytes(candidate, bytes);
            Reject(label);
        }

        void TestManifest(string label, Action<JsonNode> change)
        {
            var manifest = JsonNode.Parse(good[0].Data)!;
            change(manifest);
            TestRaw(label, "manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
        }

        void TestPayload(string label, string name, Action<JsonNode> change, int? count = null)
        {
            var payload = JsonNode.Parse(good.Single(pair => pair.Name == name).Data)!;
            change(payload);
            TestRaw(label, name, Encoding.UTF8.GetBytes(payload.ToJsonString()), count);
        }

        void TestRaw(string label, string name, byte[] bytes, int? count = null)
        {
            var revised = good.Select(entry => entry.Name == name ? (name, bytes) : entry).ToArray();
            if (name != "manifest.json")
            {
                var manifest = JsonNode.Parse(good[0].Data)!;
                var descriptor = manifest["payloads"]!.AsArray().Single(item => (string?)item!["name"] == name)!;
                descriptor["sha256"] = Convert.ToHexString(SHA256.HashData(bytes));
                descriptor["bytes"] = bytes.Length;
                if (count is { } actualCount) descriptor["count"] = actualCount;
                revised[0] = ("manifest.json", Encoding.UTF8.GetBytes(manifest.ToJsonString()));
            }
            CheckZip(label, revised);
        }

        void Reject(string label)
        {
            try
            {
                WorkspaceBackupArchive.Verify(candidate, CancellationToken.None);
                Directory.CreateDirectory(staged);
            }
            catch (WorkspaceBackupException exception) when (exception.Problem == BackupProblem.Verification)
            {
                Require(!Directory.Exists(staged), $"A corrupt bundle staged files: {label}");
                return;
            }
            throw new InvalidOperationException($"Validator accepted {label}.");
        }
    });

    private static (string Name, byte[] Data)[] ReadEntries(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Select(entry =>
        {
            using var stream = entry.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return (entry.FullName, bytes.ToArray());
        }).ToArray();
    }

    private static void Limits() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        fixture.Profile.Notes = new string('n', WorkspaceBackupSnapshot.MaxNotesBytes);
        var snapshot = fixture.Capture();
        var accepted = Path.Combine(folder, "bounded.rdcmbackup");
        WorkspaceBackupArchive.Export(accepted, snapshot, true, CancellationToken.None);
        Require(WorkspaceBackupArchive.Verify(accepted, CancellationToken.None).NotesIncluded);

        var target = Path.Combine(folder, "limit.rdcmbackup");
        fixture.Profile.Notes += "é";
        var tooLong = fixture.Capture();
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(target, tooLong, true, CancellationToken.None));
        Require(!File.Exists(target));
        WorkspaceBackupArchive.Export(target, tooLong, false, CancellationToken.None);

        var blank = Path.Combine(folder, "blank.rdcmbackup");
        fixture.Profile.Notes = "";
        WorkspaceBackupArchive.Export(blank, fixture.Capture(), true, CancellationToken.None);
        Require(Encoding.UTF8.GetString(ReadEntries(blank)[1].Data).Contains("\"Notes\":\"\"", StringComparison.Ordinal));

        var huge = Path.Combine(folder, "aggregate.rdcmbackup");
        var oversizedProfiles = snapshot with
        {
            Profiles = [.. Enumerable.Range(0, 135).Select(i => snapshot.Profiles[0] with
            {
                Id = i == 0 ? fixture.Profile.Id : Guid.NewGuid(),
                Name = $"Inventory item {i}",
                Notes = snapshot.Profiles[0].Notes
            })]
        };
        Expect<WorkspaceBackupException>(() => WorkspaceBackupArchive.Export(huge, oversizedProfiles, true, CancellationToken.None));
        Require(!File.Exists(huge) && !Directory.EnumerateFiles(folder, "*.tmp").Any());
    });

    public static int VerifyForRecovery(string path, Func<BackupPassphrase>? askPassphrase = null)
    {
        try
        {
            using var directory = new WorkspaceBackupDirectory(Path.GetFullPath(path));
            using var file = directory.OpenWorkspaceSource() ?? throw new FileNotFoundException();
            // D4: only an encrypted backup asks for its passphrase.
            var encrypted = WorkspaceBackupEnvelope.IsSealed(file);
            using var passphrase = encrypted ? (askPassphrase ?? AskPassphrase)() : null;
            var manifest = WorkspaceBackupArchive.Verify(file, CancellationToken.None, passphrase);
            file.Position = 0;
            var digest = Convert.ToHexString(SHA256.HashData(file));
            Console.WriteLine($"Verified workspace backup format {manifest.FormatVersion}{(encrypted ? ", encrypted with a passphrase" : "")}. Notes included: {manifest.NotesIncluded}.");
            Console.WriteLine($"Archive SHA-256: {digest}");
            if (!encrypted) return 0;
            // Exit code 2 stops the documented recovery script, which can only copy from a plaintext backup.
            Console.Error.WriteLine("To recover from it, first write a plaintext copy with --decrypt-workspace-backup.");
            return 2;
        }
        catch (Exception exception) when (exception is WorkspaceBackupException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (exception is WorkspaceBackupException { Problem: BackupProblem.WrongPassphrase } wrong) Console.Error.WriteLine(wrong.Message);
            Console.Error.WriteLine("Verification failed. Do not copy any workspace files from this archive.");
            return 1;
        }
    }

    /// <summary>D4 recovery: writes the verified plaintext archive of an encrypted backup to a new file, never over one.</summary>
    public static int DecryptForRecovery(string path, string copy, Func<BackupPassphrase>? askPassphrase = null)
    {
        try
        {
            using var directory = new WorkspaceBackupDirectory(Path.GetFullPath(path));
            using var file = directory.OpenWorkspaceSource() ?? throw new FileNotFoundException();
            if (!WorkspaceBackupEnvelope.IsSealed(file))
            {
                Console.Error.WriteLine("This backup has no passphrase. Use it as it is; no copy was written.");
                return 1;
            }
            using var passphrase = (askPassphrase ?? AskPassphrase)();
            var archive = WorkspaceBackupEnvelope.Open(file, passphrase, CancellationToken.None);
            try
            {
                var manifest = WorkspaceBackupArchive.Verify(new MemoryStream(archive, writable: false), CancellationToken.None);
                var output = new FileStream(Path.GetFullPath(copy), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                try
                {
                    using (output)
                    {
                        output.Write(archive);
                        output.Flush(flushToDisk: true);
                    }
                }
                catch
                {
                    // A partly written copy holds plaintext and would read as a finished one.
                    File.Delete(output.Name);
                    throw;
                }
                Console.WriteLine($"Verified workspace backup format {manifest.FormatVersion}. Notes included: {manifest.NotesIncluded}.");
                Console.WriteLine($"Wrote a plaintext copy to {Path.GetFullPath(copy)}. Recover from the copy, then delete it.");
                return 0;
            }
            finally { CryptographicOperations.ZeroMemory(archive); }
        }
        catch (Exception exception) when (exception is WorkspaceBackupException or IOException or UnauthorizedAccessException or
                                              ArgumentException or InvalidDataException)
        {
            if (exception is WorkspaceBackupException { Problem: BackupProblem.WrongPassphrase } wrong) Console.Error.WriteLine(wrong.Message);
            Console.Error.WriteLine("No copy was written. Do not copy any workspace files from this archive.");
            return 1;
        }
    }

    // Typed at the console without echo; piped input is read up to the end of its first line. Longer than the dialog's
    // fields allow is refused rather than cut, as a cut passphrase could never open the backup.
    private static BackupPassphrase AskPassphrase()
    {
        Console.Error.Write("Backup passphrase (not shown): ");
        var typed = GC.AllocateArray<char>(BackupPassphrase.MaxLength + 1, pinned: true);
        var length = 0;
        try
        {
            while (true)
            {
                char next;
                if (Console.IsInputRedirected)
                {
                    var read = Console.In.Read();
                    if (read is -1 or '\n') break;
                    next = (char)read;
                }
                else
                {
                    var key = Console.ReadKey(intercept: true);
                    if (key.Key == ConsoleKey.Enter) break;
                    if (key.Key == ConsoleKey.Backspace)
                    {
                        if (length > 0) typed[--length] = '\0';
                        continue;
                    }
                    next = key.KeyChar;
                }
                if (!char.IsControl(next) && length < typed.Length) typed[length++] = next;
            }
            Console.Error.WriteLine();
            if (length > BackupPassphrase.MaxLength)
            {
                Console.Error.WriteLine($"A backup passphrase has at most {BackupPassphrase.MaxLength:N0} characters.");
                throw new ArgumentException("The passphrase is too long.");
            }
            return BackupPassphrase.From(typed.AsSpan(0, length));
        }
        finally { Array.Clear(typed); }
    }
}
