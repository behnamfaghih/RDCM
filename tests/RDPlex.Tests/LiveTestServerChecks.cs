using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// L2 and L3 (c): the live scenarios against the owner's two test servers (D7), from the owner's PC only and opt-in
/// (<c>--test-servers &lt;folder&gt; 1|2 &lt;scenario&gt;...</c>, one server per process). The sign-in comes from a Windows
/// Credential Manager entry <c>RDCM-Test/&lt;host&gt;</c> when one exists, otherwise from "RDP For Test.txt" at the repository
/// root (never committed). The harness lends it to the Remote Desktop control through a temporary session-only
/// <c>TERMSRV/&lt;host&gt;</c> entry, tagged as its own, and deletes that entry afterwards; RDCM itself never sees a password.
/// Nothing it writes or prints names a server or an account: what the scenarios print and write passes through a redactor,
/// the harness's own lines are fixed text, and screenshots are off because a tab there shows the remote desktop.
/// </summary>
internal static class LiveTestServerChecks
{
    private const string ServerFileName = "RDP For Test.txt";
    private const string HarnessComment = "RDCM.Tests temporary sign-in (test servers)";
    private const int RdpPort = 3389;
    private const int ExitBlocked = 4;
    // s9 stops this PC's own Remote Desktop Services, so it never runs here.
    // d2-prompt sets a user policy and runs on the hosted runner only.
    private static readonly string[] Allowed = ["c12", "c12-bare", "s5", "s6", "s8", "b3", "b3-bare", "b3-bare-one", "s11", "s18", "s19", "e6", "e6-off", "e6-bare", "d2", "d2-bare", "tf", "b16", "sharing", "window-end", "o1", "close-early"];
    // The goal forbids signing in to a test server as an administrator. Group membership can't be seen without signing in,
    // so this refuses the well-known administrator names; the account in use is the owner's test account.
    private static readonly string[] AdministratorNames = ["administrator", "admin", "root"];
    private static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(5);
    private static readonly object CleanupLock = new();
    private static Action? _pendingCleanup;
    private static volatile bool _stalled;

    public static int Run(string outputDirectory, string choice, IReadOnlyList<string> names)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
        {
            Console.WriteLine("FAIL test servers: refused on CI; they run from the owner's PC only.");
            return 2;
        }
        if (NameError(names) is { } nameError)
        {
            Console.WriteLine($"FAIL test servers: {nameError}");
            return 2;
        }
        var servers = ReadServers();
        if (servers is null)
        {
            Console.WriteLine($"FAIL test servers: \"{ServerFileName}\" wasn't found above the checks folder.");
            return 2;
        }
        // One server per process: the scenario watchdog and trace buffer are per process.
        if (!int.TryParse(choice, out var number) || number < 1 || number > servers.Count)
        {
            Console.WriteLine($"FAIL test servers: choose one server from 1 to {servers.Count} ({servers.Count} usable entries in the file).");
            return 2;
        }
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RunPendingCleanup();
        // A crash on any thread ends the process without ProcessExit: the lent sign-in entry and the raw folders go first.
        AppDomain.CurrentDomain.UnhandledException += (_, _) => RunPendingCleanup();
        // A stalled run is ended by the scenario watchdog, which may have to terminate the process before ProcessExit runs,
        // so the watchdog runs this cleanup itself first.
        // On a stall the process ends right after, and a thread that was only slow may still print: the console stays redacted.
        LiveLabChecks.OnStall(() =>
        {
            _stalled = true;
            RunPendingCleanup();
        });
        return RunOne(outputDirectory, number, servers[number - 1], names);
    }

    internal static string? NameError(IReadOnlyList<string> names) =>
        names.Count == 0 || names.Any(name => !Allowed.Contains(name) || !LiveScenarioChecks.Names.Contains(name))
            ? $"names must be from {string.Join(", ", Allowed.Where(LiveScenarioChecks.Names.Contains))}."
            : null;

    private static int RunOne(string outputDirectory, int number, ServerEntry entry, IReadOnlyList<string> names)
    {
        var label = $"test server {number}";
        var saved = ReadGenericCredential($"RDCM-Test/{entry.Host}");
        var user = saved?.User ?? entry.User;
        var password = saved?.Password ?? entry.Password;
        if (IsAdministratorName(user))
        {
            Console.WriteLine($"FAIL {label}: the account is named like an administrator; the harness never signs in as one.");
            return 2;
        }
        var redactor = new Redactor(entry.Host, $"test-server-{number}", user, password);
        // The harness's own lines are fixed text and go to this console as they are; what the scenarios write is redacted.
        var console = Console.Out;
        Console.SetOut(new RedactingWriter(console, redactor));
        var finalFolder = Path.Combine(outputDirectory, $"test-server-{number}");
        var raw = Directory.CreateTempSubdirectory("rdcm-test-server-raw-");
        var started = DateTime.UtcNow;
        var lentCredential = false;
        // D2: what "Remember me" saves is a domain-password entry, so d2 lends that kind instead of a generic one.
        var lentType = names.Any(name => name.StartsWith("d2", StringComparison.Ordinal)) ? CredTypeDomainPassword : CredTypeGeneric;
        _pendingCleanup = () =>
        {
            LiveScenarioChecks.SecretProbe = null;
            if (lentCredential)
            {
                DeleteCredential($"TERMSRV/{entry.Host}", lentType, console);
                console.WriteLine($"{label}: temporary sign-in entry {(HasSavedSignIn(entry.Host) ? "STILL PRESENT" : "removed")}.");
            }
            // A watchdog exit leaves the scenario trace open; close it so it can be read and deleted.
            foreach (var listener in Trace.Listeners.OfType<TextWriterTraceListener>().ToList())
            {
                Trace.Listeners.Remove(listener);
                listener.Close();
            }
            CopyRedacted(raw, finalFolder, redactor, console);
            DeleteScenarioProfiles(started);
            if (!_stalled) Console.SetOut(console);
        };
        try
        {
            console.WriteLine($"{label}: sign-in from {(saved is null ? "the test-server file" : "Windows Credential Manager (RDCM-Test entry)")}.");
            if (!Reachable(entry.Host))
            {
                console.WriteLine($"BLOCKED {label}: Remote Desktop port {RdpPort} not reachable within {ReachTimeout.TotalSeconds:0} s.");
                File.WriteAllText(Path.Combine(raw.FullName, "scenarios.json"), $"{{ \"host\": \"{label}\", \"reachable\": false }}");
                return ExitBlocked;
            }
            if (RemoveLeftoverHarnessEntry($"TERMSRV/{entry.Host}"))
            {
                console.WriteLine($"{label}: removed a temporary sign-in entry left by an earlier, interrupted run.");
            }
            if (HasSavedSignIn(entry.Host))
            {
                console.WriteLine($"{label}: Windows already holds a sign-in for this server; used as it is.");
                if (lentType == CredTypeDomainPassword)
                {
                    console.WriteLine($"BLOCKED {label}: d2 can't tell which saved sign-in the control used.");
                    return ExitBlocked;
                }
            }
            else if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
            {
                console.WriteLine($"{label}: no account or password found; the control will show the remote sign-in screen.");
            }
            else
            {
                var form = WriteSessionCredential($"TERMSRV/{entry.Host}", user, password, lentType);
                lentCredential = form is not null;
                console.WriteLine($"{label}: temporary session-only {(lentType == CredTypeDomainPassword ? "domain-password" : "generic")} " +
                                  $"sign-in entry {(lentCredential ? $"written ({form})" : "could not be written")}.");
            }
            if (!string.IsNullOrEmpty(password))
            {
                // A short password would match inside ordinary words, so it counts only as a whole token.
                var secret = password;
                LiveScenarioChecks.SecretProbe = secret.Length >= 4
                    ? text => text.Contains(secret, StringComparison.Ordinal)
                    : text => System.Text.RegularExpressions.Regex.IsMatch(text,
                        $"(?<![A-Za-z0-9]){System.Text.RegularExpressions.Regex.Escape(secret)}(?![A-Za-z0-9])");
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
        // Bounded: a crash handler must not wait forever on a cleanup another thread is running.
        if (!System.Threading.Monitor.TryEnter(CleanupLock, TimeSpan.FromSeconds(30))) return;
        try
        {
            var cleanup = _pendingCleanup;
            _pendingCleanup = null;
            cleanup?.Invoke();
        }
        finally
        {
            System.Threading.Monitor.Exit(CleanupLock);
        }
    }

    internal sealed record ServerEntry(string Host, string? User, string? Password);

    private static List<ServerEntry>? ReadServers()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, ServerFileName))) folder = folder.Parent;
        return folder is null ? null : ParseServers(File.ReadAllLines(Path.Combine(folder.FullName, ServerFileName)));
    }

    /// <summary>Blocks separated by a line of '=' signs; in each, "ip:", "user:" and "password:" lines. Headings are ignored.</summary>
    internal static List<ServerEntry> ParseServers(IEnumerable<string> lines)
    {
        var entries = new List<ServerEntry>();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Flush()
        {
            var host = First(fields, "ip", "host", "address", "server");
            if (!string.IsNullOrEmpty(host)) entries.Add(new ServerEntry(host, First(fields, "user", "username", "login"), First(fields, "password", "pass", "pwd")));
            fields.Clear();
        }
        foreach (var raw in lines)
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

    private static void CopyRedacted(DirectoryInfo raw, string finalFolder, Redactor redactor, TextWriter console)
    {
        Directory.CreateDirectory(finalFolder);
        foreach (var file in raw.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            // Text only; anything else (there should be nothing) is dropped rather than copied.
            if (file.Extension is not (".log" or ".json" or ".txt")) continue;
            try
            {
                using var reader = new StreamReader(new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                File.WriteAllText(Path.Combine(finalFolder, file.Name), redactor.Apply(reader.ReadToEnd()));
            }
            catch (IOException exception)
            {
                console.WriteLine($"test servers: {file.Name} couldn't be copied ({exception.GetType().Name}).");
            }
        }
        try
        {
            raw.Delete(recursive: true);
        }
        catch (IOException exception)
        {
            console.WriteLine($"test servers: the raw output couldn't be deleted ({exception.GetType().Name}); delete %TEMP%\\rdcm-test-server-raw-* by hand.");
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

    internal sealed class Redactor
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

    internal sealed class RedactingWriter(TextWriter inner, Redactor redactor) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;
        public override void Write(char value) => inner.Write(value);
        public override void Write(char[] buffer, int index, int count) => inner.Write(redactor.Apply(new string(buffer, index, count)));
        public override void Write(string? value) => inner.Write(redactor.Apply(value));
        public override void WriteLine(string? value) => inner.WriteLine(redactor.Apply(value));
        public override void Flush() => inner.Flush();
    }

    /// <summary>Host-free checks of the parts that keep the owner's servers private. Synthetic values only.</summary>
    public static void RunAll(Action<string, Action> run)
    {
        run("test servers: the harness reads a synthetic server file, redacts host and account in text and console, and refuses s9 and unknown scenarios", () =>
        {
            var entries = ParseServers([
                "Alpha:", "ip : 192.0.2.10", "user : labuser", "password : example-pass", "",
                "==========", "Beta host:", "ip: 192.0.2.20", "user: second", "password: 1"
            ]);
            Require(entries.Count == 2, "two entries");
            Require(entries[0] == new ServerEntry("192.0.2.10", "labuser", "example-pass"), "first entry");
            Require(entries[1] == new ServerEntry("192.0.2.20", "second", "1"), "second entry");
            Require(ParseServers(["heading only:", "======"]).Count == 0, "a block without a host is skipped");

            var redactor = new Redactor("192.0.2.10", "test-server-1", "labuser", "example-pass");
            var text = redactor.Apply("Connecting to 192.0.2.10 as LABUSER with example-pass");
            Require(text == "Connecting to test-server-1 as <test-user> with <password>", text);
            var output = new StringWriter();
            var writer = new RedactingWriter(output, redactor);
            writer.WriteLine("host 192.0.2.10");
            writer.Write("user labuser ".ToCharArray(), 0, 13);
            Require(!output.ToString().Contains("192.0.2.10") && !output.ToString().Contains("labuser"), output.ToString());

            Require(NameError(["s9"]) is not null, "s9 refused");
            Require(NameError(["nope"]) is not null, "unknown refused");
            Require(NameError([]) is not null, "empty refused");
            Require(NameError(["s8", "c12"]) is null, "known scenarios accepted");
            Require(NameError(["d2"]) is null && NameError(["d2-prompt"]) is not null, "d2 allowed, d2-prompt (user policy) refused");
            Require(IsAdministratorName("Administrator") && IsAdministratorName(@"HOST\admin") && IsAdministratorName("root@example.test") &&
                    !IsAdministratorName("labuser") && !IsAdministratorName(@"HOST\administrators-team") && !IsAdministratorName(null),
                "administrator account names refused");
        });
        run("test servers: the scenario watchdog reports, cleans up and ends a run whose window stopped responding, even when an exit handler never returns",
            StalledRunEnds);
    }

    /// <summary>
    /// On 21 December 2026 a run against test server 1 stopped responding after connecting and its watchdog never ended it:
    /// listing this process's windows waited on the stopped window's thread. The child process reproduces that stall.
    /// </summary>
    private static void StalledRunEnds()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-lab-watchdog-");
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(LiveTestServerChecks).Assembly.Location);
            start.ArgumentList.Add("--lab-watchdog-stall");
            start.ArgumentList.Add(folder.FullName);
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var ended = child.WaitForExit(30_000);
            if (!ended)
            {
                child.Kill();
                child.WaitForExit(5000);
            }
            var printed = output.Wait(5000) ? output.Result.Trim() : "(no output)";
            Require(ended, $"the watchdog didn't end the stalled run within 30 s; it printed: {printed}");
            Require(child.ExitCode == 3, $"exit code {child.ExitCode}, expected 3; it printed: {printed}");
            var report = Path.Combine(folder.FullName, "stalled.txt");
            var text = File.Exists(report) ? File.ReadAllText(report) : "";
            Require(text.Contains("a synthetic stall", StringComparison.Ordinal), "stalled.txt names the phase that overran");
            // The stopped window was listed, and its title asked for without waiting on it: the step that blocked before.
            Require(text.Contains("'(no answer)' class", StringComparison.Ordinal),
                $"stalled.txt lists the stopped window with no answer to its title; it says: {text}");
            Require(File.Exists(Path.Combine(folder.FullName, "stall-cleanup.txt")), "the stall cleanups ran before the exit");
        }
        finally
        {
            try { folder.Delete(recursive: true); }
            catch (IOException) { }
        }
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"test servers check failed: {what}");
    }

    // Windows Credential Manager (advapi32). Generic entries only; the TERMSRV entry is session-only, tagged with
    // HarnessComment and removed afterwards (an interrupted run's entry is removed at the next start).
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

    private static bool RemoveLeftoverHarnessEntry(string target)
    {
        var removed = false;
        foreach (var type in new[] { CredTypeGeneric, CredTypeDomainPassword })
        {
            if (!CredRead(target, type, 0, out var pointer)) continue;
            bool ours;
            try { ours = Marshal.PtrToStructure<Credential>(pointer).Comment == HarnessComment; }
            finally { CredFree(pointer); }
            removed |= ours && CredDelete(target, type, 0);
        }
        return removed;
    }

    internal static bool IsAdministratorName(string? user)
    {
        var name = user ?? "";
        name = name[(name.LastIndexOf('\\') + 1)..];
        if (name.IndexOf('@') is var at and > 0) name = name[..at];
        return AdministratorNames.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);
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

    /// <summary>
    /// Writes the session-only entry; returns the user name form used (never the value), or null. A domain-password entry
    /// needs a qualified name, so a bare one is tried as given and then as a local account (".\name").
    /// </summary>
    private static string? WriteSessionCredential(string target, string user, string password, int type)
    {
        var forms = type == CredTypeDomainPassword && !user.Contains('\\') && !user.Contains('@')
            ? new[] { (user, "user name as given"), ($@".\{user}", "local-account form") }
            : new[] { (user, "user name as given") };
        var blob = Marshal.StringToCoTaskMemUni(password);
        try
        {
            foreach (var (name, form) in forms)
            {
                var credential = new Credential
                {
                    Type = type,
                    TargetName = target,
                    Comment = HarnessComment,
                    CredentialBlobSize = (uint)(password.Length * 2),
                    CredentialBlob = blob,
                    Persist = CredPersistSession,
                    UserName = name
                };
                if (CredWrite(ref credential, 0)) return form;
            }
            return null;
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(blob);
        }
    }

    private static void DeleteCredential(string target, int type, TextWriter console)
    {
        if (!CredDelete(target, type, 0))
            console.WriteLine($"test servers: removing the temporary sign-in entry failed (error {Marshal.GetLastWin32Error()}).");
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
