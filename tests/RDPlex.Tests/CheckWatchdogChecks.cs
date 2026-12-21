using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

/// <summary>The runner's own safety net: a stalled check fails with evidence instead of hanging the run.</summary>
internal static class CheckWatchdogChecks
{
    private static readonly TimeSpan ShortLimit = TimeSpan.FromSeconds(1);
    // The watchdog waits at most its stall limit for the stalled thread's stack. A hosted runner can take over a second
    // to start a new window's modal loop, so the dialog check allows more than ShortLimit (CI, 17 December 2026).
    private static readonly TimeSpan DialogLimit = TimeSpan.FromSeconds(5);
    private const string DialogTitle = "Synthetic watchdog dialog";

    public static void RunAll(Action<string, Action> run)
    {
        run("check watchdog: a check stuck behind a modal dialog is reported with its stack and windows, the dialog closes as Cancel, the check fails and the run goes on",
            ModalDialog);
        run("check watchdog: a check blocked outside a message loop is reported without a stack and ends the run after the grace period",
            BlockedThread);
    }

    private static void ModalDialog()
    {
        var lines = new List<string>();
        var exits = new List<string>();
        CheckWatchdog.Watch? watch = null;
        bool? dialogResult = true;
        using (var watchdog = new CheckWatchdog(DialogLimit, TimeSpan.FromMinutes(1), Record(lines), Record(exits)))
        {
            OnStaThread(() =>
            {
                var owner = new Window { Title = "Synthetic watchdog owner", Width = 240, Height = 120, ShowActivated = false, ShowInTaskbar = false };
                owner.Show();
                try
                {
                    using (watch = watchdog.Start("synthetic dialog check"))
                    {
                        dialogResult = StallBehindDialog(owner);
                    }
                }
                finally
                {
                    owner.Close();
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
        }
        var report = Joined(lines);
        Require(watch is { Stalled: true } && dialogResult != true, "the stalled check is marked and its dialog closes as Cancel");
        Require(report.Contains("STALLED synthetic dialog check", StringComparison.Ordinal) &&
                report.Contains("disabled thread", StringComparison.Ordinal) &&
                report.Contains($"\"{DialogTitle}\"", StringComparison.Ordinal),
            $"the report names the check and lists the waiting owner and the dialog:{Environment.NewLine}{report}");
        Require(report.Contains(nameof(StallBehindDialog), StringComparison.Ordinal) && report.Contains("ShowDialog", StringComparison.Ordinal),
            $"the stack shows where the check waited:{Environment.NewLine}{report}");
        Require(report.Contains($"Closing \"{DialogTitle}\"", StringComparison.Ordinal) && exits.Count == 0,
            "the dialog is closed and the run isn't ended");
        Require(Throws<TimeoutException>(watch!.ThrowIfStalled), "a check that returned only after the watchdog stepped in still fails");
    }

    private static void BlockedThread()
    {
        var lines = new List<string>();
        var exits = new List<string>();
        var released = false;
        CheckWatchdog.Watch? watch = null;
        using (var watchdog = new CheckWatchdog(ShortLimit, ShortLimit, Record(lines), name =>
               {
                   Record(exits)(name);
                   Volatile.Write(ref released, true);
               }))
        {
            OnStaThread(() =>
            {
                _ = Dispatcher.CurrentDispatcher;
                using (watch = watchdog.Start("synthetic blocked check"))
                {
                    // Thread.Sleep doesn't pump messages, like a thread stuck on a lock or a native call.
                    var deadline = Environment.TickCount64 + 30_000;
                    while (!Volatile.Read(ref released) && Environment.TickCount64 < deadline) Thread.Sleep(50);
                }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            });
        }
        var report = Joined(lines);
        Require(watch is { Stalled: true } && exits.SequenceEqual(["synthetic blocked check"]),
            $"the exit action runs once for the blocked check:{Environment.NewLine}{report}");
        Require(report.Contains("isn't processing messages", StringComparison.Ordinal) &&
                report.Contains("No modal dialog is open", StringComparison.Ordinal),
            $"the report says why there's no stack and that no dialog was open:{Environment.NewLine}{report}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool? StallBehindDialog(Window owner) =>
        new Window { Title = DialogTitle, Owner = owner, Width = 240, Height = 120, ShowInTaskbar = false }.ShowDialog();

    private static Action<string> Record(List<string> lines) => line =>
    {
        lock (lines) lines.Add(line);
    };

    private static string Joined(List<string> lines)
    {
        lock (lines) return string.Join(Environment.NewLine, lines);
    }

    private static void OnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static bool Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return true; }
        return false;
    }

    private static void Require(bool okay, string scenario)
    {
        if (!okay) throw new InvalidOperationException($"Check watchdog: {scenario}");
    }
}
