using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// L2 and L3 (c): the live scenarios against the owner's two test servers (D7), from the owner's PC only and opt-in
/// (<c>--test-servers &lt;folder&gt; 1|2|all &lt;scenario&gt;...</c>). The sign-in comes from a Windows Credential Manager entry
/// <c>RDCM-Test/&lt;host&gt;</c> when one exists, otherwise from "RDP For Test.txt" at the repository root (never committed).
/// The harness lends it to the Remote Desktop control through a temporary session-only <c>TERMSRV/&lt;host&gt;</c> entry and
/// deletes that entry afterwards; RDCM itself never sees a password. Nothing it writes or prints names a server or an
/// account: console and files pass through a redactor, and screenshots are off because a tab there shows the remote desktop.
/// </summary>
internal static class LiveTestServerChecks
{
    private const string ServerFileName = "RDP For Test.txt";
    private const int RdpPort = 3389;
    // s9 stops this PC's own Remote Desktop Services, so it never runs here.
    private static readonly string[] Allowed = ["c12", "c12-bare", "s5", "s6", "s8", "s11", "s18", "s19"];
    private static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(5);
    private static readonly object CleanupLock = new();
    private static Action? _pendingCleanup;

    public static int Run(string outputDirectory, string choice, IReadOnlyList<string> names)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            Console.WriteLine("FAIL test servers: refused on CI; they run from the owner's PC only.");
            return 2;
        }
        if (names.Count == 0 || names.Any(name => !Allowed.Contains(name) || !LiveScenarioChecks.Names.Contains(name)))
        {
            Console.WriteLine($"FAIL test servers: names must be from {string.Join(", ", Allowed.Where(LiveScenarioChecks.Names.Contains))}.");
            return 2;
        }
        var servers = ReadServers();
        if (servers is null)
        {
            Console.WriteLine($"FAIL test servers: \"{ServerFileName}\" wasn't found above the checks folder.");
            return 2;
        }
        int[] picked = choice == "all"
            ? Enumerable.Range(1, servers.Count).ToArray()
            : int.TryParse(choice, out var number) && number >= 1 && number <= servers.Count ? [number] : [];
        if (picked.Length == 0)
        {
            Console.WriteLine($"FAIL test servers: choose 1 to {servers.Count} or all ({servers.Count} usable entries in the file).");
            return 2;
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RunPendingCleanup();
        var exit = 0;
        foreach (var index in picked)
        {
            exit = Math.Max(exit, RunOne(outputDirectory, index, servers[index - 1], names));
        }
        return exit;
    }

    private static int RunOne(string outputDirectory, int number, ServerEntry entry, IReadOnlyList<string> names)
    {
        var label = $"test server {number}";
        var saved = ReadGenericCredential($"RDCM-Test/{entry.Host}");
        var user = saved?.User ?? entry.User;
        var password = saved?.Password ?? entry.Password;
        var redactor = new Redactor(entry.Host, $"test-server-{number}", user, password);
        var console = Console.Out;
        Console.SetOut(new RedactingWriter(console, redactor));
        var finalFolder = Path.Combine(outputDirectory, $"test-server-{number}");
        var raw = Directory.CreateTempSubdirectory("rdcm-test-server-raw-");
        var started = DateTime.UtcNow;
        var lentCredential = false;
        _pendingCleanup = () =>
        {
            if (lentCredential) DeleteGenericCredential($"TERMSRV/{entry.Host}");
            CopyRedacted(raw, finalFolder, redactor);
            DeleteScenarioProfiles(started);
            Console.SetOut(console);
        };
        try
        {
            Console.WriteLine($"{label}: sign-in from {(saved is null ? "the test-server file" : "Windows Credential Manager (RDCM-Test entry)")}.");
            if (!Reachable(entry.Host))
            {
                Console.WriteLine($"BLOCKED {label}: Remote Desktop port {RdpPort} not reachable within {ReachTimeout.TotalSeconds:0} s.");
                File.WriteAllText(Path.Combine(raw.FullName, "scenarios.json"), $"{{ \"host\": \"{label}\", \"reachable\": false }}");
                return 1;
            }
            if (HasSavedSignIn(entry.Host))
            {
                Console.WriteLine($"{label}: Windows already holds a sign-in for this server; used as it is.");
            }
            else if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
            {
                Console.WriteLine($"{label}: no account or password found; the control will show the remote sign-in screen.");
            }
            else
            {
                lentCredential = WriteSessionCredential($"TERMSRV/{entry.Host}", user, password);
                Console.WriteLine($"{label}: temporary session-only sign-in entry {(lentCredential ? "written" : "could not be written")}.");
            }
            LiveLabChecks.ScreenshotsAllowed = false;
            return LiveScenarioChecks.RunAgainst(raw.FullName, names, entry.Host, user ?? "", label);
        }
        finally
        {
            RunPendingCleanup();
        }
    }

    private static void RunPendingCleanup()
    {
        lock (CleanupLock)
        {
            var cleanup = _pendingCleanup;
            _pendingCleanup = null;
            cleanup?.Invoke();
        }
    }

    private sealed record ServerEntry(string Host, string? User, string? Password);

    /// <summary>Blocks separated by a line of '=' signs; in each, "ip:", "user:" and "password:" lines. Headings are ignored.</summary>
    private static List<ServerEntry>? ReadServers()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, ServerFileName))) folder = folder.Parent;
        if (folder is null) return null;
        var entries = new List<ServerEntry>();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Flush()
        {
            var host = First(fields, "ip", "host", "address", "server");
            if (!string.IsNullOrEmpty(host)) entries.Add(new ServerEntry(host, First(fields, "user", "username", "login"), First(fields, "password", "pass", "pwd")));
            fields.Clear();
        }
        foreach (var raw in File.ReadAllLines(Path.Combine(folder.FullName, ServerFileName)))
        {
            var line = raw.Trim();
            if (line.Length >= 3 && line.All(c => c == '=' || char.IsWhiteSpace(c)))
            {
                Flush();
                continue;
            }
            var colon = line.IndexOf(':');
            if (colon <= 0 || colon == line.Length - 1) continue;
            fields.TryAdd(line[..colon].Trim(), line[(colon + 1)..].Trim());
        }
        Flush();
        return entries;
    }

    private static string? First(Dictionary<string, string> fields, params string[] keys) =>
        keys.Select(key => fields.TryGetValue(key, out var value) ? value : null).FirstOrDefault(value => !string.IsNullOrEmpty(value));

    private static bool Reachable(string host)
    {
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync(host, RdpPort).Wait(ReachTimeout) && client.Connected;
        }
        catch (Exception exception) when (exception is AggregateException or SocketException)
        {
            return false;
        }
    }

    private static void CopyRedacted(DirectoryInfo raw, string finalFolder, Redactor redactor)
    {
        try
        {
            Directory.CreateDirectory(finalFolder);
            foreach (var file in raw.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                // Text only; anything else (there should be nothing) is dropped rather than copied.
                if (file.Extension is ".log" or ".json" or ".txt")
                    File.WriteAllText(Path.Combine(finalFolder, file.Name), redactor.Apply(File.ReadAllText(file.FullName)));
            }
            raw.Delete(recursive: true);
        }
        catch (IOException exception)
        {
            Console.WriteLine($"test servers: cleaning the raw output failed ({exception.GetType().Name}); delete %TEMP%\\rdcm-test-server-raw-* by hand.");
        }
    }

    /// <summary>The scenario labs keep a profile with the host in %TEMP%; a stalled run exits before deleting it.</summary>
    private static void DeleteScenarioProfiles(DateTime startedUtc)
    {
        foreach (var folder in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories("rdcm-live-scenario-*")
                     .Where(folder => folder.CreationTimeUtc >= startedUtc.AddSeconds(-5)))
        {
            try { folder.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class Redactor
    {
        private readonly List<(string Secret, string Placeholder)> _pairs = [];

        public Redactor(string host, string hostPlaceholder, string? user, string? password)
        {
            _pairs.Add((host, hostPlaceholder));
            // Very short values would garble every log line; a password never reaches a log anyway (RDCM never sees it).
            if (password is { Length: >= 4 }) _pairs.Add((password, "<password>"));
            if (user is { Length: >= 3 }) _pairs.Add((user, "<test-user>"));
        }

        public string Apply(string? text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            foreach (var (secret, placeholder) in _pairs) text = text.Replace(secret, placeholder, StringComparison.OrdinalIgnoreCase);
            return text;
        }
    }

    private sealed class RedactingWriter(TextWriter inner, Redactor redactor) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;
        public override void Write(char value) => inner.Write(value);
        public override void Write(string? value) => inner.Write(redactor.Apply(value));
        public override void WriteLine(string? value) => inner.WriteLine(redactor.Apply(value));
        public override void Flush() => inner.Flush();
    }

    // Windows Credential Manager (advapi32). Generic entries only; the TERMSRV entry is session-only and removed afterwards.
    private const int CredTypeGeneric = 1;
    private const int CredTypeDomainPassword = 2;
    private const int CredPersistSession = 1;

    private static bool HasSavedSignIn(string host)
    {
        foreach (var type in new[] { CredTypeGeneric, CredTypeDomainPassword })
        {
            if (CredRead($"TERMSRV/{host}", type, 0, out var pointer))
            {
                CredFree(pointer);
                return true;
            }
        }
        return false;
    }

    private static (string? User, string? Password)? ReadGenericCredential(string target)
    {
        if (!CredRead(target, CredTypeGeneric, 0, out var pointer)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            var password = credential.CredentialBlobSize > 0
                ? Marshal.PtrToStringUni(credential.CredentialBlob, (int)credential.CredentialBlobSize / 2)
                : null;
            return (credential.UserName, password);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    private static bool WriteSessionCredential(string target, string user, string password)
    {
        var blob = Marshal.StringToCoTaskMemUni(password);
        try
        {
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = target,
                CredentialBlobSize = (uint)(password.Length * 2),
                CredentialBlob = blob,
                Persist = CredPersistSession,
                UserName = user
            };
            return CredWrite(ref credential, 0);
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    private static void DeleteGenericCredential(string target)
    {
        if (!CredDelete(target, CredTypeGeneric, 0))
            Console.WriteLine($"test servers: removing the temporary sign-in entry failed (error {Marshal.GetLastWin32Error()}).");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
