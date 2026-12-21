using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

// F4 readiness (TD-07): the contract a future no-install ZIP must meet, proven on synthetic files only.
// Nothing here builds, publishes or reads a real release.
internal static class NoInstallZipChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("F4 no-install ZIP: an archive of exactly the shipped files with matching bytes and SHA-256 is accepted", Accepted);
        run("F4 no-install ZIP: missing, extra, duplicate, folder and altered entries are rejected", MembershipRejected);
        run("F4 no-install ZIP: a changed archive, wrong file name or malformed checksum fails SHA-256 validation", ChecksumRejected);
        run("F4 no-install ZIP: the publish folder must hold exactly the reviewed shipped-file list", PublishFolderRejected);
        run("F4 no-install ZIP: folder containment respects directory boundaries, not raw string prefixes", DirectoryBoundaries);
        run("F4 no-install ZIP: the shipped-file list matches the installer's RdcmShippedFile list and Package.wxs files", MatchesInstallerList);
    }

    // The four files the MSI installs. The icon is not one of them: it is embedded in RDPlex.exe (ApplicationIcon and a WPF
    // resource) and the MSI uses it only for its Add/Remove Programs entry. MatchesInstallerList keeps this list in step.
    private static readonly string[] Shipped = ["RDPlex.exe", "RDPlex.dll", "RDPlex.deps.json", "RDPlex.runtimeconfig.json"];

    /// <summary>Returns every way the archive breaks the contract; an empty list means it is acceptable.</summary>
    internal static List<string> Verify(string zipPath, string publishFolder, IReadOnlyCollection<string> shippedFiles, string checksumText)
    {
        var problems = new List<string>();
        var expected = new HashSet<string>(shippedFiles, StringComparer.Ordinal);

        var published = Directory.EnumerateFiles(publishFolder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(publishFolder, file).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        problems.AddRange(expected.Except(published).Select(name => $"publish output lacks {name}"));
        problems.AddRange(published.Except(expected).Select(name => $"publish output has unreviewed {name}"));

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                if (!seen.Add(entry.FullName))
                    problems.Add($"duplicate entry {entry.FullName}");
                else if (!expected.Contains(entry.FullName))
                    problems.Add($"extra entry {entry.FullName}");
                else if (published.Contains(entry.FullName))
                {
                    using var stream = entry.Open();
                    using var copy = new MemoryStream();
                    stream.CopyTo(copy);
                    if (!copy.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(publishFolder, entry.FullName))))
                        problems.Add($"entry {entry.FullName} differs from the published file");
                }
            }
            problems.AddRange(expected.Where(name => !seen.Contains(name)).Select(name => $"missing entry {name}"));
        }

        // sha256sum layout: 64 hex digits, whitespace, then the archive's file name.
        var parts = checksumText.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit))
            problems.Add("checksum is malformed");
        else
        {
            if (!string.Equals(parts[1].Trim().TrimStart('*'), Path.GetFileName(zipPath), StringComparison.Ordinal))
                problems.Add("checksum names a different file");
            if (!string.Equals(parts[0], Sha256(zipPath), StringComparison.OrdinalIgnoreCase))
                problems.Add("SHA-256 does not match");
        }
        return problems;
    }

    /// <summary>True when <paramref name="path"/> is the folder itself or lies beneath it.</summary>
    internal static bool IsWithinFolder(string path, string folder)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var fullFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(fullPath, fullFolder, StringComparison.OrdinalIgnoreCase))
            return true;
        // A drive root keeps its separator after trimming ("C:\"), so add one only when it's missing:
        // the prefix then ends with exactly one separator for both "C:\" and "C:\Folder".
        var prefix = Path.EndsInDirectorySeparator(fullFolder) ? fullFolder : fullFolder + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void Accepted() => WithFixture((publish, zip, checksum) =>
    {
        Require(Verify(zip, publish, Shipped, checksum).Count == 0);
        // Upper-case hex and the binary-mode marker are accepted too.
        var parts = checksum.Split("  ");
        Require(Verify(zip, publish, Shipped, $"{parts[0].ToUpperInvariant()} *{parts[1]}").Count == 0);
    });

    private static void MembershipRejected() => WithFixture((publish, zip, _) =>
    {
        Expect(publish, zip, entries => entries.Remove("RDPlex.dll"), "missing entry RDPlex.dll");
        Expect(publish, zip, entries => entries["connections.json"] = "[]"u8.ToArray(), "extra entry connections.json");
        Expect(publish, zip, entries => entries["settings.json"] = "{}"u8.ToArray(), "extra entry settings.json");
        Expect(publish, zip, entries => entries["Assets/"] = [], "extra entry Assets/");
        Expect(publish, zip, entries => entries["Assets/RDCM.ico"] = "icon"u8.ToArray(), "extra entry Assets/RDCM.ico");
        Expect(publish, zip, entries => entries["RDPlex.dll"] = "tampered"u8.ToArray(), "entry RDPlex.dll differs from the published file");
        // A shipped file under a different name or path separator is not the shipped file.
        Expect(publish, zip, entries => { entries[".\\RDPlex.dll"] = entries["RDPlex.dll"]; entries.Remove("RDPlex.dll"); },
            "extra entry .\\RDPlex.dll", "missing entry RDPlex.dll");
        Expect(publish, zip, entries => { entries["bin/RDPlex.dll"] = entries["RDPlex.dll"]; entries.Remove("RDPlex.dll"); },
            "extra entry bin/RDPlex.dll", "missing entry RDPlex.dll");

        // A second entry with the same name (or differing only by case) is rejected.
        WriteZip(zip, ReadPublish(publish), duplicate: "rdplex.exe");
        Require(Verify(zip, publish, Shipped, ChecksumLine(zip)).Contains("duplicate entry rdplex.exe"));
    });

    private static void ChecksumRejected() => WithFixture((publish, zip, checksum) =>
    {
        // Same files in a different order: a valid archive whose bytes, and so its hash, changed after the checksum was taken.
        WriteZip(zip, ReadPublish(publish).Reverse().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        Require(Verify(zip, publish, Shipped, checksum).SequenceEqual(["SHA-256 does not match"]));

        WriteZip(zip, ReadPublish(publish));
        var good = ChecksumLine(zip);
        Require(Verify(zip, publish, Shipped, good).Count == 0);
        var hash = good[..64];
        Require(Verify(zip, publish, Shipped, $"{hash}  RDPlex-0.0.0-win-x64.msi").SequenceEqual(["checksum names a different file"]));
        Require(Verify(zip, publish, Shipped, hash).SequenceEqual(["checksum is malformed"]));
        Require(Verify(zip, publish, Shipped, $"{hash[..63]}  {Path.GetFileName(zip)}").SequenceEqual(["checksum is malformed"]));
        Require(Verify(zip, publish, Shipped, $"{hash[..63]}g  {Path.GetFileName(zip)}").SequenceEqual(["checksum is malformed"]));
        Require(Verify(zip, publish, Shipped, "").SequenceEqual(["checksum is malformed"]));
        var flipped = (hash[0] == '0' ? '1' : '0') + hash[1..];
        Require(Verify(zip, publish, Shipped, $"{flipped}  {Path.GetFileName(zip)}").SequenceEqual(["SHA-256 does not match"]));
    });

    private static void PublishFolderRejected() => WithFixture((publish, zip, checksum) =>
    {
        File.WriteAllText(Path.Combine(publish, "RDPlex.pdb"), "symbols");
        Require(Verify(zip, publish, Shipped, checksum).SequenceEqual(["publish output has unreviewed RDPlex.pdb"]));
        File.Delete(Path.Combine(publish, "RDPlex.pdb"));
        File.Delete(Path.Combine(publish, "RDPlex.deps.json"));
        Require(Verify(zip, publish, Shipped, checksum).SequenceEqual(["publish output lacks RDPlex.deps.json"]));
        WriteFile(publish, "RDPlex.deps.json");
        WriteFile(publish, "Assets/RDCM.ico");
        Require(Verify(zip, publish, Shipped, checksum).SequenceEqual(["publish output has unreviewed Assets/RDCM.ico", "entry RDPlex.deps.json differs from the published file"]));
    });

    private static void MatchesInstallerList()
    {
        var root = RepositoryRoot();
        var project = XDocument.Load(Path.Combine(root, "installer", "RDCM.Installer.wixproj"));
        var reviewed = project.Descendants("RdcmShippedFile")
            .SelectMany(item => ((string?)item.Attribute("Include") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToList();

        XNamespace wix = "http://wixtoolset.org/schemas/v4/wxs";
        const string publishPrefix = "$(var.PublishDir)";
        var installed = XDocument.Load(Path.Combine(root, "installer", "Package.wxs")).Descendants(wix + "File")
            .Select(file => (string?)file.Attribute("Source") ?? "").ToList();
        if (installed.Count == 0 || installed.Any(source => !source.StartsWith(publishPrefix, StringComparison.Ordinal)))
            throw new InvalidOperationException($"Package.wxs must install only files from the publish folder: {string.Join(", ", installed)}");
        var installedNames = installed.Select(source => source[publishPrefix.Length..].Replace('\\', '/')).ToList();

        if (!SameMembers(reviewed, Shipped))
            throw new InvalidOperationException($"RdcmShippedFile lists [{Describe(reviewed)}] but the ZIP contract expects [{Describe(Shipped)}].");
        if (!SameMembers(installedNames, Shipped))
            throw new InvalidOperationException($"Package.wxs installs [{Describe(installedNames)}] but the ZIP contract expects [{Describe(Shipped)}].");

        // The comparison is element by element, never on rendered text: one name containing ", " must not pass for two.
        Require(SameMembers(["RDPlex.runtimeconfig.json", "RDPlex.exe", "RDPlex.deps.json", "RDPlex.dll"], Shipped));
        Require(!SameMembers(["RDPlex.deps.json, RDPlex.dll", "RDPlex.exe", "RDPlex.runtimeconfig.json"], Shipped));
        Require(!SameMembers(["RDPlex.exe", "RDPlex.dll", "RDPlex.deps.json", "RDPlex.deps.json", "RDPlex.runtimeconfig.json"], Shipped));
        Require(!SameMembers(["RDPlex.exe", "rdplex.exe", "RDPlex.dll", "RDPlex.deps.json", "RDPlex.runtimeconfig.json"], [.. Shipped, "rdplex.exe"]));
        Require(!SameMembers(["rdplex.exe", "RDPlex.dll", "RDPlex.deps.json", "RDPlex.runtimeconfig.json"], Shipped));
        Require(!SameMembers(["RDPlex.exe", "RDPlex.dll", "RDPlex.deps.json"], Shipped));
    }

    /// <summary>True when both lists hold the same names, compared ordinally one by one after sorting, with no duplicates
    /// (ignoring case, as Windows file names do).</summary>
    internal static bool SameMembers(IReadOnlyCollection<string> actual, IReadOnlyCollection<string> expected)
    {
        if (actual.Distinct(StringComparer.OrdinalIgnoreCase).Count() != actual.Count ||
            expected.Distinct(StringComparer.OrdinalIgnoreCase).Count() != expected.Count)
            return false;
        return actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>Diagnostic text only; never used to decide equality.</summary>
    private static string Describe(IEnumerable<string> names) => string.Join(", ", names.Order(StringComparer.Ordinal));

    private static void WriteFile(string publish, string name)
    {
        var path = Path.Combine(publish, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes($"synthetic {name} {Guid.NewGuid()}"));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "RDPlex.sln")) &&
                File.Exists(Path.Combine(directory.FullName, "installer", "Package.wxs")))
                return directory.FullName;
        }
        throw new InvalidOperationException("The RDPlex source folder (RDPlex.sln with installer\\Package.wxs) wasn't found above the test runner.");
    }

    private static void DirectoryBoundaries()
    {
        var root = Path.Combine(Path.GetTempPath(), "RDCM.Tests", "boundary");
        Require(IsWithinFolder(Path.Combine(root, "RDCM", "connections.json"), Path.Combine(root, "RDCM")));
        Require(IsWithinFolder(Path.Combine(root, "RDCM"), Path.Combine(root, "RDCM") + Path.DirectorySeparatorChar));
        Require(IsWithinFolder(Path.Combine(root, "rdcm", "a.json"), Path.Combine(root, "RDCM")));
        // A sibling whose name merely starts with the folder's name is separate.
        Require(!IsWithinFolder(Path.Combine(root, "RDCMData", "connections.json"), Path.Combine(root, "RDCM")));
        Require(!IsWithinFolder(Path.Combine(root, "RDCM.Tests", "settings.json"), Path.Combine(root, "RDCM")));
        Require(!IsWithinFolder(Path.Combine(root, "RDCM", "..", "Other", "a.json"), Path.Combine(root, "RDCM")));

        // Drive roots keep their separator after normalisation; paths only, nothing on disk is touched.
        var drive = Path.GetPathRoot(Path.GetFullPath(root))!;                     // e.g. "C:\"
        Require(IsWithinFolder(Path.Combine(drive, "a.json"), drive));
        Require(IsWithinFolder(Path.Combine(drive, "RDCM", "connections.json"), drive));
        Require(IsWithinFolder(drive, drive));
        Require(IsWithinFolder(drive.ToLowerInvariant(), drive.ToUpperInvariant()));
        Require(IsWithinFolder(Path.Combine(drive, "."), drive));
        Require(IsWithinFolder(Path.Combine(drive, "RDCM", "a.json"), drive + Path.DirectorySeparatorChar));
        var otherDrive = (char.ToUpperInvariant(drive[0]) == 'Z' ? "Y" : "Z") + @":\";
        Require(!IsWithinFolder(Path.Combine(otherDrive, "RDCM", "a.json"), drive));
        Require(!IsWithinFolder(drive, Path.Combine(drive, "RDCM")));
    }

    private static void Expect(string publish, string zip, Action<Dictionary<string, byte[]>> change, params string[] expected)
    {
        var entries = ReadPublish(publish);
        change(entries);
        WriteZip(zip, entries);
        var problems = Verify(zip, publish, Shipped, ChecksumLine(zip));
        if (!problems.SequenceEqual(expected))
            throw new InvalidOperationException($"Expected only '{string.Join("; ", expected)}' but got: {string.Join("; ", problems)}");
    }

    private static void WithFixture(Action<string, string, string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), "RDCM.Tests", Guid.NewGuid().ToString("N"));
        var publish = Path.Combine(folder, "publish");
        try
        {
            foreach (var name in Shipped)
            {
                var path = Path.Combine(publish, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, Encoding.UTF8.GetBytes($"synthetic {name} {Guid.NewGuid()}"));
            }
            var zip = Path.Combine(folder, "RDPlex-0.0.0-win-x64.zip");
            WriteZip(zip, ReadPublish(publish));
            test(publish, zip, ChecksumLine(zip));
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private static Dictionary<string, byte[]> ReadPublish(string publish) =>
        Shipped.ToDictionary(name => name, name => File.ReadAllBytes(Path.Combine(publish, name)), StringComparer.Ordinal);

    private static void WriteZip(string path, Dictionary<string, byte[]> entries, string? duplicate = null)
    {
        File.Delete(path);
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(data);
        }
        if (duplicate is not null)
        {
            using var stream = zip.CreateEntry(duplicate).Open();
            stream.Write("copy"u8);
        }
    }

    private static string ChecksumLine(string zip) => $"{Sha256(zip)}  {Path.GetFileName(zip)}";

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("No-install ZIP contract check failed.");
    }
}
