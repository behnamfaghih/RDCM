using System.Diagnostics;
using System.IO;
using System.Text;

namespace RDCM;

/// <summary>
/// E2: replaces connection names, host names, addresses, user names, the Windows user folder and the computer name with
/// placeholders, as <see cref="RdpDiagnosticReport.Redact"/> does for one session. One pass, longest value first, whole
/// words only, so placeholders are never rescanned and "server" never hides part of "servers".
/// </summary>
public sealed class DiagnosticRedactor
{
    public static readonly DiagnosticRedactor Empty = new([]);

    private readonly (string Value, string Placeholder)[] _tokens;
    private readonly Dictionary<char, (string Value, string Placeholder)[]> _byFirstCharacter;

    public DiagnosticRedactor(IEnumerable<(string Value, string Placeholder)> tokens)
    {
        _tokens = tokens
            .Select(token => (Value: (token.Value ?? "").Trim(), token.Placeholder))
            // A single character, or a value with no letter or digit (".\admin" yields "."), is never a pattern.
            .Where(token => token.Value.Length >= 2 && token.Value.Any(char.IsLetterOrDigit))
            .DistinctBy(token => token.Value, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _byFirstCharacter = _tokens
            .GroupBy(token => char.ToUpperInvariant(token.Value[0]))
            .ToDictionary(group => group.Key, group => group.OrderByDescending(token => token.Value.Length).ToArray());
    }

    /// <summary>
    /// This redactor plus the given identities, so a new or changed connection or session is protected before anything
    /// can log it. Nothing is removed: values that are no longer used stay hidden until the next full rebuild.
    /// </summary>
    public DiagnosticRedactor Including(IEnumerable<ConnectionProfile> profiles, IEnumerable<SessionIdentity> sessions)
    {
        var added = new List<(string, string)>();
        foreach (var profile in profiles) AddIdentity(added, profile.Name, profile.Host, profile.Address, profile.Username, profile.Gateway);
        foreach (var session in sessions) AddIdentity(added, session.Name, session.Host, session.Address, session.Username, session.Gateway);
        return added.Count == 0 ? this : new DiagnosticRedactor(_tokens.Concat(added));
    }

    /// <summary>The environment, the saved connections and any open sessions (including Quick Connect).</summary>
    public static DiagnosticRedactor ForWorkspace(IEnumerable<ConnectionProfile> profiles, IEnumerable<SessionIdentity> sessions)
    {
        var tokens = EnvironmentTokens().ToList();
        foreach (var profile in profiles) AddIdentity(tokens, profile.Name, profile.Host, profile.Address, profile.Username, profile.Gateway);
        foreach (var session in sessions) AddIdentity(tokens, session.Name, session.Host, session.Address, session.Username, session.Gateway);
        return new DiagnosticRedactor(tokens);
    }

    public static DiagnosticRedactor ForEnvironment() => new(EnvironmentTokens());

    private static IEnumerable<(string, string)> EnvironmentTokens()
    {
        // The user folder comes first and is longest, so a path never leaves the account name behind.
        yield return (SafeEnvironment(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "<user folder>");
        yield return (SafeEnvironment(() => Environment.UserName), "<user>");
        yield return (SafeEnvironment(() => Environment.MachineName), "<computer>");
        yield return (SafeEnvironment(() => Environment.UserDomainName), "<domain>");
    }

    private static string SafeEnvironment(Func<string> read)
    {
        try { return read(); }
        catch (Exception exception) when (exception is InvalidOperationException or PlatformNotSupportedException or System.Security.SecurityException)
        {
            return "";
        }
    }

    private static void AddIdentity(List<(string, string)> tokens, string? name, string? host, string? address, string? username,
        ProfileGateway? gateway)
    {
        // B13: a gateway's name is a host name too.
        if (gateway is not null)
        {
            tokens.Add((gateway.Address, "<host>"));
            tokens.Add((gateway.Host, "<host>"));
        }
        tokens.Add((name ?? "", "<connection>"));
        tokens.Add((address ?? "", "<host>"));
        tokens.Add((host ?? "", "<host>"));
        tokens.Add(((host ?? "").Trim().Trim('[', ']'), "<host>"));
        tokens.Add((username ?? "", "<user>"));
        // Parts of DOMAIN\user and user@domain.
        foreach (var part in (username ?? "").Split('\\', '@')) tokens.Add((part, "<user>"));
    }

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text) || _byFirstCharacter.Count == 0) return text;
        StringBuilder? output = null;
        var copied = 0;
        var index = 0;
        while (index < text.Length)
        {
            (string Value, string Placeholder)? match = null;
            if (_byFirstCharacter.TryGetValue(char.ToUpperInvariant(text[index]), out var candidates))
            {
                foreach (var candidate in candidates)
                {
                    if (Matches(text, index, candidate.Value))
                    {
                        match = candidate;
                        break;
                    }
                }
            }
            if (match is not { } found)
            {
                index++;
                continue;
            }
            (output ??= new StringBuilder(text.Length)).Append(text, copied, index - copied).Append(found.Placeholder);
            index += found.Value.Length;
            copied = index;
        }
        return output is null ? text : output.Append(text, copied, text.Length - copied).ToString();
    }

    private static bool Matches(string text, int start, string value)
    {
        var end = start + value.Length;
        if (end > text.Length || string.Compare(text, start, value, 0, value.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
        var openBefore = start == 0 || !char.IsLetterOrDigit(text[start - 1]) || !char.IsLetterOrDigit(value[0]);
        var openAfter = end == text.Length || !char.IsLetterOrDigit(text[end]) || !char.IsLetterOrDigit(value[^1]);
        return openBefore && openAfter;
    }
}

/// <summary>
/// E2: the opt-in diagnostic log. Off by default; while on, <see cref="AppLog"/> entries are redacted and appended to
/// <see cref="FilePath"/>. When the next entry would pass <see cref="MaxFileBytes"/>, the file replaces
/// <see cref="PreviousFilePath"/>, so the log never holds more than two capped files. Exception messages are never
/// written, because native and system messages can quote host names, paths or file contents. A failed write is
/// traced and never reaches the caller.
/// </summary>
public sealed class DiagnosticLog
{
    public const long DefaultMaxFileBytes = 512 * 1024;
    public const string FileName = "rdcm-diagnostics.log";
    public const string PreviousFileName = "rdcm-diagnostics.1.log";
    private const int MaxFramesPerException = 40;
    private const int MaxExceptionDepth = 4;

    private readonly object _gate = new();
    private volatile DiagnosticRedactor _redactor = DiagnosticRedactor.ForEnvironment();

    public DiagnosticLog(string folder, long maxFileBytes = DefaultMaxFileBytes)
    {
        if (maxFileBytes < 1024) throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        Folder = Path.GetFullPath(folder);
        MaxFileBytes = maxFileBytes;
    }

    public string Folder { get; }
    public long MaxFileBytes { get; }
    public string FilePath => Path.Combine(Folder, FileName);
    public string PreviousFilePath => Path.Combine(Folder, PreviousFileName);

    /// <summary>Replaced as a whole (on the UI thread) when connections or sessions change; read by any writer.</summary>
    public DiagnosticRedactor Redactor
    {
        get => _redactor;
        set
        {
            var next = value ?? DiagnosticRedactor.Empty;
            if (!ReferenceEquals(next, _redactor)) Interlocked.Increment(ref _redactorReplacements);
            _redactor = next;
        }
    }

    private int _redactorReplacements;

    /// <summary>How many times a different redactor was installed; checks use it to keep rebuilds bounded.</summary>
    internal int RedactorReplacements => Volatile.Read(ref _redactorReplacements);

    public bool LastWriteFailed { get; private set; }

    public void Write(string level, string message, Exception? exception)
    {
        var redactor = _redactor;
        var entry = new StringBuilder()
            .Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture))
            .Append(' ').Append(level).Append(' ').Append(redactor.Redact(message ?? "")).AppendLine();
        if (exception is not null) entry.Append(DescribeException(exception, redactor));
        // UTF-8 needs at most three bytes per UTF-16 unit, so a shortened entry always fits an empty file.
        var maxCharacters = (int)Math.Min(16 * 1024, MaxFileBytes / 4);
        var text = entry.ToString();
        if (text.Length > maxCharacters) text = string.Concat(text.AsSpan(0, maxCharacters - 40), " … (entry shortened)", Environment.NewLine);
        var bytes = Encoding.UTF8.GetBytes(text);

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var current = new FileInfo(FilePath);
                if (current.Exists && current.Length + bytes.Length > MaxFileBytes) File.Move(FilePath, PreviousFilePath, overwrite: true);
                using (var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Write(bytes);
                }
                LastWriteFailed = false;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                LastWriteFailed = true;
                // Not through AppLog, which would come back here.
                Trace.TraceWarning($"RDPlex: the diagnostic log couldn't be written ({failure.GetType().Name}, 0x{failure.HResult:X8}).");
            }
        }
    }

    /// <summary>Type, HRESULT and stack frames for the exception and its causes; no messages and no source paths.</summary>
    internal static string DescribeException(Exception exception, DiagnosticRedactor redactor)
    {
        var builder = new StringBuilder();
        var depth = 0;
        for (var current = exception; current is not null && depth < MaxExceptionDepth; current = current.InnerException, depth++)
        {
            builder.Append(depth == 0 ? "  Exception: " : "  Caused by: ")
                .Append(current.GetType().FullName).Append($" (0x{current.HResult:X8})").AppendLine();
            var frames = (current.StackTrace ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var frame in frames.Take(MaxFramesPerException))
            {
                builder.Append("    ").AppendLine(redactor.Redact(WithoutSourceLocation(frame)));
            }
            if (frames.Length > MaxFramesPerException) builder.AppendLine($"    … {frames.Length - MaxFramesPerException} more frames");
        }
        return builder.ToString();
    }

    // "at Type.Method(Args) in C:\path\File.cs:line 12": everything after the argument list is a source location, in any
    // UI language, so it is dropped. Lines without an argument list (such as the async boundary marker) are kept.
    private static string WithoutSourceLocation(string frame)
    {
        var open = frame.IndexOf('(');
        var close = open < 0 ? -1 : frame.IndexOf(')', open);
        return close < 0 ? frame : frame[..(close + 1)];
    }
}
