using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using RDCM;

/// <summary>
/// D4: the optional workspace backup passphrase (AES-256-GCM with a PBKDF2-HMAC-SHA256 key, in-box cryptography only).
/// Fictional data and passphrases in a temporary folder only.
/// </summary>
internal static partial class WorkspaceBackupChecks
{
    private const string FictionalPassphrase = "Fictional harbour lantern 42 ünïcödé";
    private static readonly string[] BackupEntries = ["manifest.json", "profiles.json", "templates.json", "savedviews.json", "preferences.json"];

    public static void RunPassphrase(Action<string, Action> run)
    {
        run("workspace backup D4: a passphrase backup is one versioned, authenticated envelope that opens to the verified archive and its recovery; a backup without one stays today's plain ZIP",
            PassphraseRoundTrip);
        run("workspace backup D4: a wrong passphrase or a changed salt, nonce, iteration count, tag or ciphertext gets the one passphrase message; a truncated, unrecognised or unprotected file is refused; nothing changes",
            PassphraseRefusals);
        run("workspace backup D4: absurd iteration counts, unknown envelope fields and an oversized envelope are refused before key derivation; decrypted content keeps the archive limits",
            PassphraseLimits);
        run("workspace backup D4: the ZIP readers before D4 refuse an encrypted backup's bytes, and today's reader asks for its passphrase",
            PassphraseOlderReaders);
        run("workspace backup D4: an empty passphrase, a mismatched confirmation or a lone surrogate is refused, a passphrase copy is cleared on Dispose and has no text form",
            PassphraseConfirmation);
        run("workspace backup D4: the passphrase reaches no backup, workspace file, diagnostic log, trace or message", PassphraseNowhere);
        run("workspace backup D4 recovery: the verifier asks for the passphrase only for an encrypted backup, and the plaintext copy is written only after verification and only to a new file",
            PassphraseRecovery);
    }

    private static void PassphraseRoundTrip() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var snapshot = fixture.Capture();
        var plain = Path.Combine(folder, "plain.rdcmbackup");
        WorkspaceBackupArchive.Export(plain, snapshot, true, CancellationToken.None);
        var plainBytes = File.ReadAllBytes(plain);
        Require(plainBytes is [0x50, 0x4b, 3, 4, ..] && ReadEntries(plain).Select(entry => entry.Name).SequenceEqual(BackupEntries),
            "A backup without a passphrase is still the plain stored ZIP.");
        using (var stream = File.OpenRead(plain)) Require(!WorkspaceBackupEnvelope.IsSealed(stream));
        var plainManifest = WorkspaceBackupArchive.Verify(plain, CancellationToken.None);

        using var passphrase = BackupPassphrase.From(FictionalPassphrase);
        var sealedPath = Path.Combine(folder, "sealed.rdcmbackup");
        var again = Path.Combine(folder, "sealed-again.rdcmbackup");
        WorkspaceBackupArchive.Export(sealedPath, snapshot, true, CancellationToken.None, passphrase: passphrase);
        WorkspaceBackupArchive.Export(again, snapshot, true, CancellationToken.None, passphrase: passphrase);
        var sealedBytes = File.ReadAllBytes(sealedPath);
        Require(sealedBytes is [0x89, (byte)'R', (byte)'D', (byte)'C', (byte)'M', (byte)'E', (byte)'N', (byte)'C', 1, 1, 1, 0, ..],
            "The envelope starts with its magic, version 1, PBKDF2-HMAC-SHA256, AES-256-GCM and a zero reserved byte.");
        Require(BinaryPrimitives.ReadUInt32LittleEndian(sealedBytes.AsSpan(12)) == 600_000, "The envelope records 600,000 iterations.");
        Require(!File.ReadAllBytes(again).AsSpan(16, 28).SequenceEqual(sealedBytes.AsSpan(16, 28)), "Each backup has its own salt and nonce.");
        foreach (var visible in new[] { "manifest.json", "Fictional workstation", "workstation.example.test", "RDCM.WorkspaceBackup" })
            Require(sealedBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(visible)) < 0, $"The encrypted backup shows '{visible}'.");

        var manifest = WorkspaceBackupArchive.Verify(sealedPath, CancellationToken.None, passphrase);
        Require(manifest.NotesIncluded && manifest.Payloads.SequenceEqual(plainManifest.Payloads),
            "The encrypted backup holds the same verified payloads as the plain one.");
        byte[] archive;
        using (var stream = File.OpenRead(sealedPath)) archive = WorkspaceBackupEnvelope.Open(stream, passphrase, CancellationToken.None);
        Require(archive.Length == sealedBytes.Length - WorkspaceBackupEnvelope.Overhead && archive is [0x50, 0x4b, 3, 4, ..] &&
                WorkspaceBackupArchive.Verify(new MemoryStream(archive), CancellationToken.None).Payloads.SequenceEqual(plainManifest.Payloads),
            "The envelope opens to a plain backup archive that verifies.");
        // The documented layout, opened independently: PBKDF2 over the passphrase's UTF-8, the 44-byte header as associated data.
        var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(FictionalPassphrase), sealedBytes[16..32], 600_000, HashAlgorithmName.SHA256, 32);
        using (var aes = new AesGcm(key, 16))
        {
            var independent = new byte[archive.Length];
            aes.Decrypt(sealedBytes.AsSpan(32, 12), sealedBytes.AsSpan(60), sealedBytes.AsSpan(44, 16), independent, sealedBytes.AsSpan(0, 44));
            Require(independent.SequenceEqual(archive), "The documented layout doesn't open to the same archive.");
            Expect<AuthenticationTagMismatchException>(() =>
                aes.Decrypt(sealedBytes.AsSpan(32, 12), sealedBytes.AsSpan(60), sealedBytes.AsSpan(44, 16), independent, default));
        }
        var clean = Directory.CreateDirectory(Path.Combine(folder, "clean")).FullName;
        using (var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read))
        {
            Require(zip.Entries.Select(entry => entry.FullName).SequenceEqual(BackupEntries));
            zip.GetEntry("profiles.json")!.ExtractToFile(Path.Combine(clean, "connections.json"));
        }
        var recovered = new ProfileStore(Path.Combine(clean, "connections.json")).Load().Single();
        Require(recovered.Id == fixture.Profile.Id && recovered.Notes == "Fictional note", "The decrypted archive recovers through the stock loader.");
    });

    private static void PassphraseRefusals() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var source = Path.Combine(folder, "source.rdcmbackup");
        using var passphrase = BackupPassphrase.From(FictionalPassphrase);
        WorkspaceBackupArchive.Export(source, fixture.Capture(), false, CancellationToken.None, passphrase: passphrase);
        var data = File.ReadAllBytes(source);
        var before = Directory.GetFiles(folder).ToDictionary(path => path, File.ReadAllBytes);
        var candidate = Path.Combine(folder, "candidate.rdcmbackup");
        var expected = WorkspaceBackupEnvelope.WrongPassphrase().Message;
        Require(expected.Contains("passphrase is wrong") && expected.Contains("changed or damaged") && expected.Contains("can't be told apart"));

        using (var wrong = BackupPassphrase.From(FictionalPassphrase + "!")) Refuse("a wrong passphrase", data, wrong, BackupProblem.WrongPassphrase);
        using (var capitals = BackupPassphrase.From(FictionalPassphrase.ToUpperInvariant()))
            Refuse("the passphrase in capitals", data, capitals, BackupProblem.WrongPassphrase);
        using (var empty = BackupPassphrase.From("")) Refuse("an empty passphrase", data, empty, BackupProblem.WrongPassphrase);
        foreach (var (label, offset) in new[] { ("salt", 16), ("nonce", 32), ("iteration count", 12), ("tag", 44),
                     ("first ciphertext byte", WorkspaceBackupEnvelope.Overhead), ("last ciphertext byte", data.Length - 1) })
            Refuse($"a changed {label}", Changed(offset), passphrase, BackupProblem.WrongPassphrase);
        Refuse("a file without its last byte", data[..^1], passphrase, BackupProblem.WrongPassphrase);
        Refuse("a file with an extra byte", [.. data, 0], passphrase, BackupProblem.WrongPassphrase);
        Refuse("a header without ciphertext", data[..WorkspaceBackupEnvelope.Overhead], passphrase, BackupProblem.Verification);
        Refuse("half a header", data[..30], passphrase, BackupProblem.Verification);
        Refuse("part of the magic", data[..5], passphrase, BackupProblem.Verification);
        Refuse("an empty file", [], passphrase, BackupProblem.Verification);
        Refuse("a changed magic", Changed(1), passphrase, BackupProblem.Verification);
        Refuse("no passphrase", data, null, BackupProblem.PassphraseRequired);
        Require(Directory.GetFiles(folder).ToHashSet().SetEquals(before.Keys.Append(candidate)) &&
                before.All(pair => File.ReadAllBytes(pair.Key).SequenceEqual(pair.Value)), "A refused backup changed or added a file.");

        byte[] Changed(int offset)
        {
            var bytes = data.ToArray();
            bytes[offset] ^= 1;
            return bytes;
        }

        void Refuse(string label, byte[] bytes, BackupPassphrase? key, BackupProblem problem)
        {
            File.WriteAllBytes(candidate, bytes);
            try { WorkspaceBackupArchive.Verify(candidate, CancellationToken.None, key); }
            catch (WorkspaceBackupException exception) when (exception.Problem == problem)
            {
                Require(problem != BackupProblem.WrongPassphrase || exception.Message == expected, $"{label} has another message.");
                return;
            }
            throw new InvalidOperationException($"The reader accepted {label}.");
        }
    });

    private static void PassphraseLimits() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var plain = Path.Combine(folder, "plain.rdcmbackup");
        WorkspaceBackupArchive.Export(plain, fixture.Capture(), false, CancellationToken.None);
        var source = Path.Combine(folder, "source.rdcmbackup");
        using var passphrase = BackupPassphrase.From(FictionalPassphrase);
        WorkspaceBackupArchive.Export(source, fixture.Capture(), false, CancellationToken.None, passphrase: passphrase);
        var header = File.ReadAllBytes(source)[..WorkspaceBackupEnvelope.Overhead];
        var candidate = Path.Combine(folder, "candidate.rdcmbackup");

        foreach (var iterations in new uint[] { 0, 1, 599_999, 6_000_001, int.MaxValue, uint.MaxValue })
            Quick($"{iterations:N0} iterations", bytes => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), iterations));
        Quick("envelope version 2", bytes => bytes[8] = 2);
        Quick("envelope version 0", bytes => bytes[8] = 0);
        Quick("another key derivation", bytes => bytes[9] = 2);
        Quick("another cipher", bytes => bytes[10] = 2);
        Quick("a reserved byte set", bytes => bytes[11] = 1);
        Quick("an envelope above the archive limit", bytes => { }, WorkspaceBackupArchive.MaxArchiveBytes + 1L);

        // At the limit the envelope is read and authenticated (and fails, as its ciphertext is zeros).
        WriteEnvelope(header, WorkspaceBackupArchive.MaxArchiveBytes);
        Refused(BackupProblem.WrongPassphrase, "an envelope at the archive limit");

        // Decrypted content passes the same validator and limits as a backup without a passphrase.
        var good = ReadEntries(plain);
        foreach (var (label, archive) in new[]
                 {
                     ("bytes that aren't a ZIP", "PK not really"u8.ToArray()),
                     ("an archive with an extra entry", Zip([.. good, ("extra.json", "{}"u8.ToArray())])),
                     ("an oversized manifest", Zip([.. good.Select(pair => pair.Name == "manifest.json" ? (pair.Name, new byte[64 * 1024 + 1]) : pair)])),
                     ("a compressed archive", Zip(good, CompressionLevel.Fastest))
                 })
        {
            using (var output = File.Create(candidate)) WorkspaceBackupEnvelope.Seal(archive, passphrase, output);
            Refused(BackupProblem.Verification, label);
        }
        Expect<ArgumentException>(() =>
        {
            using var empty = BackupPassphrase.From("");
            WorkspaceBackupEnvelope.Seal(File.ReadAllBytes(plain), empty, Stream.Null);
        });

        void Quick(string label, Action<byte[]> change, long ciphertextLength = 64)
        {
            var bytes = header.ToArray();
            change(bytes);
            WriteEnvelope(bytes, ciphertextLength);
            var timer = Stopwatch.StartNew();
            Refused(BackupProblem.Verification, label);
            Require(timer.ElapsedMilliseconds < 1000, $"{label} took {timer.ElapsedMilliseconds} ms to refuse.");
        }

        void WriteEnvelope(byte[] bytes, long ciphertextLength)
        {
            using var output = File.Create(candidate);
            output.Write(bytes);
            output.SetLength(bytes.Length + ciphertextLength);
        }

        void Refused(BackupProblem problem, string label)
        {
            try { WorkspaceBackupArchive.Verify(candidate, CancellationToken.None, passphrase); }
            catch (WorkspaceBackupException exception) when (exception.Problem == problem) { return; }
            throw new InvalidOperationException($"The reader accepted {label}.");
        }
    });

    private static byte[] Zip((string Name, byte[] Data)[] entries, CompressionLevel level = CompressionLevel.NoCompression)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                using var stream = zip.CreateEntry(name, level).Open();
                stream.Write(data);
            }
        return buffer.ToArray();
    }

    private static void PassphraseOlderReaders() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var sealedPath = Path.Combine(folder, "sealed.rdcmbackup");
        using var passphrase = BackupPassphrase.From(FictionalPassphrase);
        WorkspaceBackupArchive.Export(sealedPath, fixture.Capture(), true, CancellationToken.None, passphrase: passphrase);

        // RDCM 2.4.0's reader is the unchanged StoredBackupZip behind its size check; the recovery script uses .NET's own reader.
        using (var stream = File.OpenRead(sealedPath))
        {
            Require(stream.Length <= WorkspaceBackupArchive.MaxArchiveBytes);
            Expect<InvalidDataException>(() => _ = new StoredBackupZip(stream, BackupEntries.ToDictionary(name => name, _ => 64 * 1024 * 1024)));
        }
        Expect<InvalidDataException>(() => ZipFile.OpenRead(sealedPath).Dispose());
        try
        {
            WorkspaceBackupArchive.Verify(sealedPath, CancellationToken.None);
            throw new InvalidOperationException("Today's reader accepted an encrypted backup without its passphrase.");
        }
        catch (WorkspaceBackupException exception) when (exception.Problem == BackupProblem.PassphraseRequired)
        {
            Require(exception.Message.Contains("protected by a passphrase"));
        }
    });

    private static void PassphraseConfirmation() => WithFolder(folder =>
    {
        using var empty = BackupPassphrase.From("");
        using var typed = BackupPassphrase.From("Fictional lantern");
        using var same = BackupPassphrase.From("Fictional lantern");
        using var capital = BackupPassphrase.From("Fictional lanterN");
        using var shorter = BackupPassphrase.From("Fictional lanter");
        var emptyProblem = WorkspaceBackupDialog.PassphraseProblem(empty, empty);
        Require(emptyProblem is not null && emptyProblem.Contains("Enter a passphrase") && WorkspaceBackupDialog.PassphraseProblem(empty, typed) == emptyProblem,
            "An empty passphrase is refused.");
        var mismatch = WorkspaceBackupDialog.PassphraseProblem(typed, empty);
        Require(mismatch is not null && mismatch.Contains("don't match") && WorkspaceBackupDialog.PassphraseProblem(typed, capital) == mismatch &&
                WorkspaceBackupDialog.PassphraseProblem(typed, shorter) == mismatch, "A mismatched confirmation is refused.");
        Require(WorkspaceBackupDialog.PassphraseProblem(typed, same) is null, "A matching confirmation is accepted.");
        using var lone = BackupPassphrase.From("Fictional \uD800 lantern");
        using var paired = BackupPassphrase.From("Fictional \uD83D\uDD11 lantern");
        Require(!lone.IsWellFormed && WorkspaceBackupDialog.PassphraseProblem(lone, lone) is { } unusable && unusable.Contains("can't be used") &&
                paired.IsWellFormed && WorkspaceBackupDialog.PassphraseProblem(paired, paired) is null,
            "A lone surrogate, which has no UTF-8 form, is refused; a surrogate pair is accepted.");

        using var secure = new SecureString();
        foreach (var character in "Fictional lantern") secure.AppendChar(character);
        using (var fromField = BackupPassphrase.From(secure)) Require(fromField.Matches(typed), "A password field's text is copied exactly.");
        var cleared = BackupPassphrase.From("Fictional lantern");
        Require(!cleared.ToString().Contains("lantern"));
        cleared.Dispose();
        Require(cleared.Length == 17 && cleared.Characters.ToArray().All(character => character == '\0'), "Dispose clears the passphrase.");

        var fixture = new WorkspaceFixture(folder);
        var target = Path.Combine(folder, "empty-passphrase.rdcmbackup");
        Expect<ArgumentException>(() => WorkspaceBackupArchive.Export(target, fixture.Capture(), false, CancellationToken.None, passphrase: empty));
        Expect<ArgumentException>(() => WorkspaceBackupArchive.Export(target, fixture.Capture(), false, CancellationToken.None, passphrase: lone));
        Require(!File.Exists(target) && !Directory.EnumerateFiles(folder, "*.tmp").Any());
    });

    private static void PassphraseNowhere() => WithFolder(folder =>
    {
        const string canary = "Fictional-canary-passphrase-7Q";
        var log = new DiagnosticLog(Path.Combine(folder, "diagnostics"));
        using var trace = new StringWriter();
        using var listener = new TextWriterTraceListener(trace);
        AppLog.Attach(log);
        Trace.Listeners.Add(listener);
        try
        {
            var fixture = new WorkspaceFixture(folder);
            AppLog.Information("D4 check: the diagnostic log is on.");
            var target = Path.Combine(folder, "protected.rdcmbackup");
            using var passphrase = BackupPassphrase.From(canary);
            WorkspaceBackupArchive.Export(target, fixture.Capture(), true, CancellationToken.None, passphrase: passphrase);
            WorkspaceBackupArchive.Verify(target, CancellationToken.None, passphrase);
            using var wrong = BackupPassphrase.From(canary + "x");
            try { WorkspaceBackupArchive.Verify(target, CancellationToken.None, wrong); }
            catch (WorkspaceBackupException exception)
            {
                Require(!exception.ToString().Contains(canary), "The refusal quotes the passphrase.");
                AppLog.Warning("D4 check: a refused passphrase.", exception);
            }
            fixture.SettingsStore.Save(fixture.Settings);
            Trace.Flush();
            Require(File.Exists(log.FilePath) && !trace.ToString().Contains(canary), "The passphrase reached the trace.");
            RequireNowhere(folder, canary);
        }
        finally
        {
            AppLog.Detach(log);
            Trace.Listeners.Remove(listener);
        }
    });

    private static void RequireNowhere(string folder, string secret)
    {
        byte[][] forms = [Encoding.UTF8.GetBytes(secret), Encoding.Unicode.GetBytes(secret)];
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            Require(forms.All(form => bytes.AsSpan().IndexOf(form) < 0), $"The passphrase reached {Path.GetFileName(file)}.");
        }
    }

    private static void PassphraseRecovery() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var plain = Path.Combine(folder, "plain.rdcmbackup");
        var sealedPath = Path.Combine(folder, "sealed.rdcmbackup");
        WorkspaceBackupArchive.Export(plain, fixture.Capture(), false, CancellationToken.None);
        using (var passphrase = BackupPassphrase.From(FictionalPassphrase))
            WorkspaceBackupArchive.Export(sealedPath, fixture.Capture(), true, CancellationToken.None, passphrase: passphrase);
        var asked = 0;
        BackupPassphrase Right() { asked++; return BackupPassphrase.From(FictionalPassphrase); }
        BackupPassphrase Wrong() { asked++; return BackupPassphrase.From("Not the fictional passphrase"); }
        var output = new StringWriter();
        var errors = new StringWriter();
        var (originalOutput, originalErrors) = (Console.Out, Console.Error);
        Console.SetOut(output);
        Console.SetError(errors);
        try
        {
            Require(VerifyForRecovery(plain, Right) == 0 && asked == 0, "A plain backup asks for no passphrase.");
            Require(VerifyForRecovery(sealedPath, Right) == 2 && asked == 1 &&
                    output.ToString().Contains($"Archive SHA-256: {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sealedPath)))}"),
                "An encrypted backup verifies with its passphrase, reports its digest and exits 2, which stops the recovery script.");
            Require(VerifyForRecovery(sealedPath, Wrong) == 1 && errors.ToString().Contains(WorkspaceBackupEnvelope.WrongPassphrase().Message),
                "A wrong passphrase gets the passphrase message.");

            var copy = Path.Combine(folder, "recovery-copy.rdcmbackup");
            Require(DecryptForRecovery(sealedPath, copy, Wrong) == 1 && !File.Exists(copy), "A wrong passphrase writes no copy.");
            Require(DecryptForRecovery(plain, copy, Right) == 1 && !File.Exists(copy), "A plain backup needs no copy.");
            Require(DecryptForRecovery(sealedPath, copy, Right) == 0 && File.ReadAllBytes(copy) is [0x50, 0x4b, 3, 4, ..] &&
                    WorkspaceBackupArchive.Verify(copy, CancellationToken.None).NotesIncluded, "The copy is the verified plain archive.");
            var written = File.ReadAllBytes(copy);
            Require(DecryptForRecovery(sealedPath, copy, Right) == 1 && File.ReadAllBytes(copy).SequenceEqual(written),
                "An existing file is never replaced.");
            Require(VerifyForRecovery(copy, Right) == 0, "The copy verifies for the recovery procedure.");
        }
        finally
        {
            Console.SetOut(originalOutput);
            Console.SetError(originalErrors);
        }
    });
}
