using System.Diagnostics;

namespace RDCM;

/// <summary>
/// Technical diagnostics (debugger / DebugView output). User-facing messages stay concise;
/// exception details and HRESULTs are written here instead. When the user turns on the diagnostic log (E2), each entry
/// is also written, redacted and size-capped, to <see cref="ActiveDiagnosticLog"/>.
/// </summary>
public static class AppLog
{
    private static DiagnosticLog? _diagnosticLog;

    /// <summary>The opt-in diagnostic log file, or null while it is off (the default).</summary>
    public static DiagnosticLog? ActiveDiagnosticLog => Volatile.Read(ref _diagnosticLog);

    internal static void Attach(DiagnosticLog log) => Volatile.Write(ref _diagnosticLog, log);

    /// <summary>Turns the file off only if <paramref name="log"/> is the one in use.</summary>
    internal static void Detach(DiagnosticLog log) => Interlocked.CompareExchange(ref _diagnosticLog, null, log);

    public static void Information(string message)
    {
        Trace.TraceInformation(Format(message, null));
        ActiveDiagnosticLog?.Write("Information", message, null);
    }

    public static void Warning(string message, Exception? exception = null)
    {
        Trace.TraceWarning(Format(message, exception));
        ActiveDiagnosticLog?.Write("Warning", message, exception);
    }

    public static void Error(string message, Exception? exception = null)
    {
        Trace.TraceError(Format(message, exception));
        ActiveDiagnosticLog?.Write("Error", message, exception);
    }

    private static string Format(string message, Exception? exception) =>
        exception is null ? $"RDPlex: {message}" : $"RDPlex: {message}{Environment.NewLine}{exception}";
}
