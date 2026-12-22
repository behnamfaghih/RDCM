using System.Windows.Threading;

namespace RDCM;

/// <summary>
/// E3: the last line of defence. The first unhandled error on the UI thread is logged (redacted, through
/// <see cref="AppLog"/>), explained in one message without the exception text, and followed by one clean exit with
/// <see cref="ExitCode"/>. Errors raised while RDCM is closing are logged only. An error on another thread ends the
/// process whatever RDCM does, so it is logged and explained but the runtime performs the exit.
/// </summary>
public sealed class FatalErrorHandler
{
    public const int ExitCode = 1;
    public const string Title = "RDPlex needs to close";
    public const string Message =
        "RDPlex ran into an unexpected problem and will close. Connections and preferences that were already saved aren't affected. Open RDPlex again to continue.";

    private readonly Action<string, string, string> _show;
    private readonly Action<int> _exit;
    private int _handled;

    /// <param name="show">Shows the title, message and details; must not throw (failures are logged).</param>
    /// <param name="exit">Closes RDCM with the given exit code.</param>
    public FatalErrorHandler(Action<string, string, string> show, Action<int> exit)
    {
        _show = show;
        _exit = exit;
    }

    public bool HasHandled => Volatile.Read(ref _handled) != 0;

    /// <summary>Returns false when an earlier error is already closing RDCM; that error is only logged.</summary>
    public bool Handle(Exception exception, string source, bool exit = true)
    {
        if (Claim(exception, source) is not { } logged) return false;
        Show(exception, logged);
        if (exit) _exit(ExitCode);
        return true;
    }

    // Logs the error on the calling thread, with no UI access. Null when an earlier error is already closing RDCM.
    private LoggedTo? Claim(Exception exception, string source)
    {
        if (Interlocked.Exchange(ref _handled, 1) != 0)
        {
            AppLog.Error($"Another unexpected error ({source}) while RDPlex was closing.", exception);
            return null;
        }
        var log = AppLog.ActiveDiagnosticLog;
        AppLog.Error($"Unexpected error ({source}). RDPlex is closing.", exception);
        return new LoggedTo(log?.FilePath, log?.LastWriteFailed == true);
    }

    private void Show(Exception exception, LoggedTo logged)
    {
        try
        {
            _show(Title, Message, Details(exception, logged.Path, logged.WriteFailed));
        }
        catch (Exception failure)
        {
            AppLog.Error("The closing message couldn't be shown.", failure);
        }
    }

    private sealed record LoggedTo(string? Path, bool WriteFailed);

    /// <summary>The error type and HRESULT, and where details are, never the exception message.</summary>
    internal static string Details(Exception exception, string? logPath, bool logWriteFailed = false) =>
        $"Technical details: {exception.GetType().FullName} (0x{exception.HResult:X8}){Environment.NewLine}" +
        (logPath is null
            ? "To record details for a support request if this happens again, turn on the diagnostic log in Settings, under Help and diagnostics."
            : logWriteFailed
                ? "The diagnostic log is on, but RDPlex couldn't add the details to it. Check that its folder can be written; you can open it from Settings, under Help and diagnostics."
                : $"Details were added to the diagnostic log: {logPath}");

    /// <summary>
    /// Handles unhandled errors from the dispatcher, from Windows Forms windows and callbacks on this thread, and from
    /// other threads until disposed. Call it on the UI thread: Windows Forms keeps its handler per thread.
    /// </summary>
    public IDisposable Attach(Dispatcher dispatcher)
    {
        DispatcherUnhandledExceptionEventHandler onDispatcher = (_, args) =>
        {
            // Handled even while closing, so a second error can't skip the clean exit already under way.
            args.Handled = true;
            Handle(args.Exception, "user interface");
        };
        // An error that Windows Forms catches (in the window procedure or callback of a Windows Forms window RDCM hosts)
        // would otherwise show Windows Forms' own error dialog, with the exception text and a Continue button.
        ThreadExceptionEventHandler onWindowsForms = (_, args) => Handle(args.Exception, "user interface");
        UnhandledExceptionEventHandler onDomain = (_, args) =>
        {
            if (args.ExceptionObject is Exception exception) HandleOtherThread(dispatcher, exception);
        };
        EventHandler<UnobservedTaskExceptionEventArgs> onTask = (_, args) =>
            AppLog.Warning("A background task failed and its error wasn't observed.", args.Exception);
        dispatcher.UnhandledException += onDispatcher;
        System.Windows.Forms.Application.ThreadException += onWindowsForms;
        AppDomain.CurrentDomain.UnhandledException += onDomain;
        TaskScheduler.UnobservedTaskException += onTask;
        return new Subscription(() =>
        {
            dispatcher.UnhandledException -= onDispatcher;
            System.Windows.Forms.Application.ThreadException -= onWindowsForms;
            AppDomain.CurrentDomain.UnhandledException -= onDomain;
            TaskScheduler.UnobservedTaskException -= onTask;
        });
    }

    /// <summary>
    /// The error is logged first, on this thread, so it is recorded even if the UI thread never answers. Only the message
    /// needs the UI thread, and the wait for it is bounded by <paramref name="wait"/> (10 seconds by default). A message
    /// that hasn't started by then is abandoned, so it can't appear after the runtime has ended RDCM.
    /// </summary>
    internal void HandleOtherThread(Dispatcher dispatcher, Exception exception, TimeSpan? wait = null)
    {
        if (Claim(exception, "background thread") is not { } logged) return;
        if (dispatcher.CheckAccess())
        {
            Show(exception, logged);
            return;
        }
        if (dispatcher.HasShutdownStarted) return;
        try
        {
            var operation = dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() => Show(exception, logged)));
            var status = operation.Wait(wait ?? TimeSpan.FromSeconds(10));
            if (status is DispatcherOperationStatus.Pending)
            {
                operation.Abort();
                AppLog.Warning("The UI thread didn't show the closing message in time.");
            }
        }
        catch (Exception failure) when (failure is InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            AppLog.Warning("The UI thread couldn't show the closing message.", failure);
        }
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
