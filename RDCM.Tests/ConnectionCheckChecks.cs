using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using RDCM;

/// <summary>
/// B6 on request: Check connection for the selected rows. Scripted probes only: nothing here resolves a name or opens a
/// socket, and every host is a reserved .invalid name.
/// </summary>
internal static class ConnectionCheckChecks
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly ReachabilityResult Open = new(NameCheck.Resolved, PortCheck.Open);
    private static readonly ReachabilityResult Refused = new(NameCheck.Resolved, PortCheck.Refused);
    private static readonly ReachabilityResult NotFound = new(NameCheck.NotFound, PortCheck.NotChecked);

    public static void Pure() => WithoutContext(Batch);

    private static void Batch()
    {
        ConnectionProfile Profile(int index) => new() { Name = $"Check {index}", Host = $"check-{index}.example.invalid", Port = 3389 + index };
        var probe = new ScriptedProbe();
        var batch = new ConnectionCheckBatch(Enumerable.Range(1, 6).Select(Profile).ToArray(), probe);
        var changes = 0;
        batch.Changed += () => changes++;
        Require(batch.Rows.Select(row => row.Name).SequenceEqual(Enumerable.Range(1, 6).Select(index => $"Check {index}")) &&
                batch.Rows.All(row => row.State == RowCheckState.Waiting && row.Status == "Waiting"),
            "Rows keep the order given and start as waiting.");

        batch.Start();
        Require(batch.IsRunning && probe.Calls.Count == ConnectionCheckBatch.MaxParallel && ConnectionCheckBatch.MaxParallel == 4,
            $"At most four checks run at once ({probe.Calls.Count} started).");
        Require(probe.Calls.Select(call => (call.Host, call.Port)).SequenceEqual(
                Enumerable.Range(1, 4).Select(index => ($"check-{index}.example.invalid", 3389 + index))) &&
                probe.Calls.All(call => call.Timeout == ConnectionRecovery.CheckTimeout),
            "Each check uses the row's saved host and port and the failure panel's timeout.");
        Require(batch.Rows.Take(4).All(row => row.Status == "Checking…") && batch.Rows.Skip(4).All(row => row.State == RowCheckState.Waiting),
            "Started rows say Checking…; the rest wait.");
        batch.Start();
        Require(probe.Calls.Count == 4, "Start while running doesn't start a second round.");

        probe.Complete(0, Open);
        Require(probe.Calls.Count == 5 && batch.Rows[0].State == RowCheckState.Done && batch.Rows[0].Status == "Port 3390 answered",
            "A finished check starts the next waiting row.");
        Require(batch.Summary == "Checking… 1 of 6 done, 1 answered.", $"Running summary ({batch.Summary}).");
        probe.Complete(1, Refused);
        probe.Complete(2, NotFound);
        probe.Fail(3);
        probe.Complete(4, Open);
        probe.Complete(5, new(NameCheck.Literal, PortCheck.TimedOut));
        Require(!batch.IsRunning && batch.Rows.All(row => row.State == RowCheckState.Done), "Every row is answered once.");
        Require(batch.Rows.Select(row => row.Status).SequenceEqual([
                "Port 3390 answered", "Port 3391 refused", "Name not found", "Couldn't be checked", "Port 3394 answered",
                "Port 3395 didn't answer in time"]),
            $"Short results ({string.Join(" | ", batch.Rows.Select(row => row.Status))}).");
        Require(batch.Summary == "Checked 6 connections: 2 answered, 4 didn't.", $"Finished summary ({batch.Summary}).");
        Require(batch.Rows[0].Details == "The computer name was found.\nPort 3390 answered." &&
                !batch.Rows.Any(row => row.Details.Contains("Try again", StringComparison.Ordinal)),
            "Row details reuse the panel's text without its Try again advice.");
        Require(batch.Rows.All(row => !row.Status.Contains("example.invalid", StringComparison.Ordinal) &&
                                      !row.Details.Contains("example.invalid", StringComparison.Ordinal)) &&
                batch.Rows[1].AutomationName == "Check 2, check-2.example.invalid:3391: Port 3391 refused",
            "Results name the port, never the host; the row's accessible name adds the connection's name and address.");
        Require(changes >= 7, $"Changes are reported ({changes}).");

        // Check again re-checks every row; Cancel ends at once and ignores late answers.
        batch.Start();
        Require(batch.IsRunning && probe.Calls.Count == 10 && batch.Rows.Skip(4).All(row => row.State == RowCheckState.Waiting),
            "Check again starts a new round from the first row.");
        var finishedBefore = changes;
        batch.Cancel();
        Require(!batch.IsRunning && probe.Calls.Skip(6).All(call => call.Token.IsCancellationRequested) &&
                batch.Rows.All(row => row.State == RowCheckState.NotChecked && row.Status == "Not checked") && changes == finishedBefore + 1,
            "Cancel stops every outstanding check at once and reports one change.");
        Require(batch.Summary == "Check cancelled. 0 of 6 checked, 0 answered.", $"Cancelled summary ({batch.Summary}).");
        probe.Complete(6, Open);
        Require(batch.Rows[0].State == RowCheckState.NotChecked && probe.Calls.Count == 10 && changes == finishedBefore + 1,
            "A late answer after Cancel changes nothing and starts nothing.");
        batch.Cancel();
        Require(changes == finishedBefore + 1, "Cancel when idle does nothing.");

        var single = new ConnectionCheckBatch([Profile(1)], probe);
        single.Start();
        probe.Complete(probe.Calls.Count - 1, Refused);
        Require(single.Summary == "The connection didn't answer.", $"One connection's summary ({single.Summary}).");
        Require(ConnectionCheckBatch.MaxConnections == 100 &&
                ConnectionCheckBatch.TooMany(101) == "101 connections are selected. Select 100 or fewer to check them.",
            "More than 100 selected are refused with a reason.");
        Require(ConnectionRecovery.Describe(Open, 3389) == "The computer name was found.\nPort 3389 answered. Select Try again to connect.",
            "The failure panel's text is unchanged.");
    }

    public static void Desktop()
    {
        var folder = Directory.CreateTempSubdirectory("rdcm-b6-rows-");
        var storePath = Path.Combine(folder.FullName, "connections.json");
        var store = new ProfileStore(storePath);
        store.Save([
            new ConnectionProfile { Name = "Rows web", Host = "rows-web.example.invalid", Port = 3390, Group = "Rows" },
            new ConnectionProfile { Name = "Rows db", Host = "rows-db.example.invalid", Group = "Rows" },
            new ConnectionProfile { Name = "Rows other", Host = "rows-other.example.invalid", Group = "Other" },
            .. Enumerable.Range(1, 100).Select(index => new ConnectionProfile
                { Name = $"Bulk {index:000}", Host = $"bulk-{index}.example.invalid", Group = "Bulk" })]);
        var saved = File.ReadAllBytes(storePath);
        var window = new MainWindow(store, new AppSettingsStore(Path.Combine(folder.FullName, "settings.json"))) { ShowInTaskbar = false };
        var probe = new ScriptedProbe();
        window.ReachabilityProbe = probe;
        window.Show();
        try
        {
            var list = (ListBox)window.FindName("ConnectionsList");
            var registry = (CommandRegistry)typeof(MainWindow).GetField("_commands", NonPublicInstance)!.GetValue(window)!;
            var command = registry.Get("connection.check");
            void Select(params string[] names)
            {
                list.SelectedItems.Clear();
                foreach (var name in names) list.SelectedItems.Add(window.Profiles.Single(profile => profile.Name == name));
                Idle(window);
            }

            Select();
            Require(!command.CanExecute() && command.UnavailableReason?.Invoke() is null, "Nothing selected: the command is hidden.");
            Select(window.Profiles.Where(profile => profile.Group == "Bulk").Select(profile => profile.Name).Append("Rows web").ToArray());
            Require(!command.CanExecute() && command.UnavailableReason?.Invoke() == ConnectionCheckBatch.TooMany(101),
                "101 selected: unavailable, with the reason.");
            var listMenuItem = list.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "CheckConnectionMenuItem");
            ((IInvokeProvider)new MenuItemAutomationPeer(listMenuItem).GetPattern(PatternInterface.Invoke)).Invoke();
            Idle(window);
            Require(((TextBlock)window.FindName("StatusText")).Text == ConnectionCheckBatch.TooMany(101) && probe.Calls.Count == 0 &&
                    !Application.Current.Windows.OfType<ConnectionCheckDialog>().Any(),
                "101 selected: the list menu says why in the status bar and opens nothing.");
            Select("Rows web", "Rows db");
            var menuItem = list.ContextMenu!.Items.OfType<MenuItem>().Single(item => item.Name == "CheckConnectionMenuItem");
            Require(command.CanExecute() && command.Title == "Check connection to selected connections" && menuItem.IsEnabled &&
                    (string)menuItem.Header == "Check connection" && AutomationProperties.GetName(menuItem).Length > 0,
                "Two selected: the command and the list menu item are available.");

            Drive(window, command.Execute, dialog =>
            {
                var check = (ConnectionCheckDialog)dialog;
                Idle(check);
                var results = (ListBox)check.FindName("ResultsList");
                var summary = (TextBlock)check.FindName("SummaryText");
                var cancel = (Button)check.FindName("CancelCheckButton");
                var again = (Button)check.FindName("CheckAgainButton");
                Require(check.Title == "Check 2 connections" && results.Items.Count == 2, $"The dialog lists both ({check.Title}).");
                // The list shows groups in name order, so Rows db comes before Rows web on screen and here.
                Require(probe.Calls.Select(call => (call.Host, call.Port)).SequenceEqual([("rows-db.example.invalid", 3389), ("rows-web.example.invalid", 3390)]),
                    $"Each selected row is checked once, in the list's order ({string.Join(", ", probe.Calls.Select(call => call.Host))}).");
                Require(cancel.IsVisible && !again.IsVisible && results.IsKeyboardFocusWithin,
                    "While checking, Cancel check is shown and the results have focus.");
                probe.Complete(0, NotFound);
                probe.Complete(1, Open);
                Idle(check);
                var names = results.Items.Cast<object>()
                    .Select(item => AutomationProperties.GetName(results.ItemContainerGenerator.ContainerFromItem(item))).ToArray();
                Require(names.SequenceEqual(["Rows db, rows-db.example.invalid: Name not found", "Rows web, rows-web.example.invalid:3390: Port 3390 answered"]),
                    $"Rows are named with their result ({string.Join(" | ", names)}).");
                Require(summary.Text == "Checked 2 connections: 1 answered, 1 didn't." && !cancel.IsVisible && again.IsVisible,
                    $"Finished: summary and Check again ({summary.Text}).");
                again.Focus();
                Invoke(again);
                Idle(check);
                Require(probe.Calls.Count == 4 && cancel.IsVisible && cancel.IsKeyboardFocused,
                    "Check again re-checks both, and focus moves to Cancel check.");
                Invoke(cancel);
                Idle(check);
                Require(summary.Text == "Check cancelled. 0 of 2 checked, 0 answered." && again.IsVisible && again.IsKeyboardFocused &&
                        probe.Calls.Skip(2).All(call => call.Token.IsCancellationRequested),
                    $"Cancel check stops both and focus returns to Check again ({summary.Text}).");
                Invoke(again);
                Idle(check);
                Invoke((Button)check.FindName("CloseButton"));
            });
            Require(probe.Calls.Count == 6 && probe.Calls.Skip(4).All(call => call.Token.IsCancellationRequested),
                "Closing the dialog cancels the checks still running.");
            probe.Complete(4, Open);
            Idle(window);
            Require(File.ReadAllBytes(storePath).SequenceEqual(saved), "Nothing is saved.");

            Select("Rows other");
            Drive(window, () => ((IInvokeProvider)new MenuItemAutomationPeer(menuItem).GetPattern(PatternInterface.Invoke)).Invoke(), dialog =>
            {
                Require(dialog is ConnectionCheckDialog { Title: "Check connection" }, $"One selected: singular title ({dialog.Title}).");
                Require(probe.Calls.Count == 7 && probe.Calls[6].Host == "rows-other.example.invalid", "The list menu checks the selected row.");
                dialog.Close();
            });
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }
    }

    /// <summary>Opens a modal flow and runs one step on each dialog it shows, in order.</summary>
    private static void Drive(MainWindow owner, Action open, params Action<Window>[] steps)
    {
        var index = 0;
        var attempts = 0;
        Window? last = null;
        ExceptionDispatchInfo? failure = null;
        void Next() => owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Step);
        void Step()
        {
            if (failure is not null || index >= steps.Length) return;
            var modal = Application.Current.Windows.OfType<Window>().LastOrDefault(window => window.Owner == owner && window.IsVisible);
            if (modal is null || ReferenceEquals(modal, last))
            {
                if (++attempts < 500) Next();
                return;
            }
            last = modal;
            attempts = 0;
            try
            {
                steps[index++](modal);
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                modal.Close();
                return;
            }
            if (index < steps.Length) Next();
        }
        Next();
        open();
        Idle(owner);
        failure?.Throw();
        Require(index == steps.Length, $"The flow showed {index} of {steps.Length} expected dialogs.");
    }

    /// <summary>Probe answers then continue at once on this thread, so each step can be checked right after it.</summary>
    private static void WithoutContext(Action action)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try { action(); }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static void Invoke(Button button) => ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();

    private static void Idle(FrameworkElement element) =>
        element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, element.UpdateLayout);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    /// <summary>Answers only when told to, and ignores cancellation, so checks can deliver late answers.</summary>
    private sealed class ScriptedProbe : IReachabilityProbe
    {
        public List<(string Host, int Port, TimeSpan Timeout, CancellationToken Token, TaskCompletionSource<ReachabilityResult> Source)> Calls { get; } = [];

        public Task<ReachabilityResult> CheckAsync(string host, int port, TimeSpan timeout, CancellationToken cancellation)
        {
            var source = new TaskCompletionSource<ReachabilityResult>();
            Calls.Add((host, port, timeout, cancellation, source));
            return source.Task;
        }

        public void Complete(int index, ReachabilityResult result) => Calls[index].Source.TrySetResult(result);

        public void Fail(int index) => Calls[index].Source.TrySetException(new InvalidOperationException("synthetic"));
    }
}
