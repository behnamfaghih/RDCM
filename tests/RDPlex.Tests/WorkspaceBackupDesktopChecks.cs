using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RDCM;

internal static partial class WorkspaceBackupChecks
{
    public static void Desktop()
    {
        var monitors = MonitorLayout.GetMonitors().Where(monitor => monitor.Dpi.Value is 96 or 168)
            .DistinctBy(monitor => monitor.Dpi).ToArray();
        if (monitors.Length == 0) monitors = MonitorLayout.GetMonitors().Take(1).ToArray();
        Require(monitors.Length > 0, "No display found for the workspace backup dialog.");
        foreach (var monitor in monitors)
            WithFolder(folder => DesktopOnMonitor(folder, monitor));
    }

    private static void DesktopOnMonitor(string folder, MonitorDescription monitor)
    {
        var fixture = new WorkspaceFixture(folder);
        fixture.Settings.MainWindow = WindowPlacementSettings.CenteredOn(monitor, 900, 590);
        fixture.SettingsStore.Save(fixture.Settings);
        var owner = new MainWindow(fixture.ProfileStore, fixture.SettingsStore) { ShowInTaskbar = false };
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var output = Path.Combine(folder, "desktop.rdcmbackup");
        try
        {
            owner.Show();
            if (monitor.Dpi.Value == 168) ApplyBackupHighContrast();
            // C2: Back up workspace is in the More menu, which keeps the old accessible name.
            var menuItem = Find<MenuItem>(owner, "WorkspaceBackupMenuItem");
            Require(new MenuItemAutomationPeer(menuItem).GetName() == "Back up workspace");
            var more = Find<Button>(owner, "MoreButton");
            var create = Find<Button>(owner, "NewButton");
            Require(more.TranslatePoint(new System.Windows.Point(more.ActualWidth, 0), owner).X <=
                    create.TranslatePoint(new System.Windows.Point(), owner).X, "More and New connection do not overlap at minimum width.");
            var command = ((CommandRegistry)typeof(MainWindow).GetField("_commands",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!).Get("workspace.backup");
            Require(command.ShowInPalette && command.Shortcut is null);
            command.Execute();
            var first = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
            WaitUntil(() => Find<Button>(first, "ChooseLocation").IsVisible);
            Require(Find<CheckBox>(first, "IncludeNotes").IsChecked == false);
            Press(first, Key.Escape);
            Require(!first.IsVisible && !File.Exists(output), "Escape should close the review.");

            owner.ShowWorkspaceBackup(capture => new(capture, _ => output, (path, snapshot, notes, _, cancellation, progress, beginPublication) =>
            {
                WorkspaceBackupArchive.Export(path, snapshot, notes, cancellation, progress, (step, _) =>
                {
                    if (step != BackupStep.Reopen) return;
                    writing.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(8), cancellation))
                        throw new InvalidOperationException("Desktop verification stage timed out.");
                }, beginPublication);
            }));
            var dialog = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
            WaitUntil(() => Find<Button>(dialog, "ChooseLocation").IsVisible);
            var handle = new WindowInteropHelper(dialog).Handle;
            Require(MonitorLayout.GetWindowDpi(handle)?.Value == monitor.Dpi.Value, "Backup review has the owner monitor DPI.");
            var corner = dialog.PointToScreen(new System.Windows.Point());
            var bottom = dialog.PointToScreen(new System.Windows.Point(dialog.ActualWidth - 20, dialog.ActualHeight - 48));
            Require(corner.X >= monitor.WorkArea.Left && corner.Y >= monitor.WorkArea.Top &&
                    bottom.X <= monitor.WorkArea.Right && bottom.Y <= monitor.WorkArea.Bottom,
                "Backup review fits inside the work area.");
            var counts = Find<TextBlock>(dialog, "BackupCounts");
            var settings = Find<TextBlock>(dialog, "PortablePreferences");
            var exclusions = Find<TextBlock>(dialog, "ExcludedData");
            var warning = Find<TextBlock>(dialog, "PlaintextWarning");
            var notesCheck = Find<CheckBox>(dialog, "IncludeNotes");
            var choose = Find<Button>(dialog, "ChooseLocation");
            Require(GetName(counts) == "1 connection · 1 template · 1 saved view · 1 favourite");
            Require(GetName(settings).Contains("collapsed groups") && GetName(exclusions).Contains("never stores passwords") &&
                    GetName(warning).Contains("isn't encrypted") && GetName(warning).Contains("addresses and usernames"));
            Require(warning.IsVisible && warning.ActualWidth < dialog.ActualWidth && warning.TextWrapping == TextWrapping.Wrap);
            if (dialog.IsActive || dialog.Activate())
            {
                counts.Focus();
                Require(counts.MoveFocus(new(FocusNavigationDirection.Next)) && settings.IsKeyboardFocused,
                    "Tab moves from the counts to preferences.");
                Require(settings.MoveFocus(new(FocusNavigationDirection.Previous)) && counts.IsKeyboardFocused,
                    "Shift+Tab returns to the counts.");
            }
            else
            {
                Require(ReferenceEquals(FocusManager.GetFocusedElement(dialog), counts) &&
                        counts.Focusable && settings.Focusable && exclusions.Focusable && warning.Focusable,
                    "The background review has the correct logical keyboard focus targets.");
            }
            var toggle = (IToggleProvider)new CheckBoxAutomationPeer(notesCheck);
            Require(toggle.ToggleState == ToggleState.Off && GetName(notesCheck) == "Include notes of the connections");
            toggle.Toggle();
            WaitUntil(() => Find<TextBlock>(dialog, "NotesWarning").IsVisible);
            Require(toggle.ToggleState == ToggleState.On);
            Require(choose.IsDefault && GetName(choose).Contains("Choose location"));
            ((IInvokeProvider)new ButtonAutomationPeer(choose)).Invoke();
            WaitUntil(() => writing.IsSet && Find<TextBlock>(dialog, "BackupStatus").Text.Contains("Verifying"));
            var progressBar = Find<ProgressBar>(dialog, "BackupProgressBar");
            Require(progressBar.IsVisible && progressBar.IsIndeterminate &&
                    new ProgressBarAutomationPeer(progressBar).GetAutomationControlType() == AutomationControlType.ProgressBar);
            Require(owner.IsEnabled && owner.Tabs.Count == 0, "The owner remains usable without native sessions.");
            owner.Profiles[0].Name = "Edited during archive";
            release.Set();
            WaitUntil(() => !progressBar.IsVisible);
            var result = Find<TextBlock>(dialog, "BackupStatus").Text;
            Require(result == "RDPlex checked the file after writing it." && Find<TextBlock>(dialog, "BackupHeading").Text == "Backup created" &&
                    GetName(Find<TextBlock>(dialog, "BackupStatus")) == $"Backup created. {result}", $"Unexpected desktop export result: {result}");
            Require(WorkspaceBackupArchive.Verify(output, CancellationToken.None).NotesIncluded);
            Require(System.Text.Encoding.UTF8.GetString(ReadEntries(output)[1].Data).Contains("Fictional workstation"));
            Press(dialog, Key.Escape);

            writing.Reset();
            var cancelled = Path.Combine(folder, "cancelled-on-close.rdcmbackup");
            owner.ShowWorkspaceBackup(capture => new(capture, _ => cancelled, (path, snapshot, notes, _, cancellation, progress, beginPublication) =>
            {
                WorkspaceBackupArchive.Export(path, snapshot, notes, cancellation, progress, (step, _) =>
                {
                    if (step != BackupStep.Rename) return;
                    writing.Set();
                    if (!cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(8)))
                        throw new InvalidOperationException("Owner did not cancel the active backup.");
                }, beginPublication);
            }));
            var exitDialog = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
            WaitUntil(() => Find<Button>(exitDialog, "ChooseLocation").IsVisible);
            Require(Find<CheckBox>(exitDialog, "IncludeNotes").IsChecked == false, "Notes reset on reopening.");
            ((IInvokeProvider)new ButtonAutomationPeer(Find<Button>(exitDialog, "ChooseLocation"))).Invoke();
            WaitUntil(() => writing.IsSet);
            owner.Close();
            WaitUntil(() => !owner.IsVisible);
            Require(!File.Exists(cancelled) && !Directory.EnumerateFiles(folder, "*.tmp").Any(),
                "Shutdown cancels before publishing and waits for cleanup.");
            Console.WriteLine($"Workspace backup desktop: {monitor.Dpi.Value * 100 / 96}% DPI, " +
                              $"{(monitor.Dpi.Value == 168 ? "RDPlex High Contrast" : "default")}.");
        }
        finally
        {
            release.Set();
            if (owner.IsVisible)
            {
                owner.Close();
                WaitUntil(() => !owner.IsVisible);
            }
            ThemeManager.Apply("System");
        }
    }

    public static void CancelledGoesBack() => WithFolder(folder =>
    {
        var fixture = new WorkspaceFixture(folder);
        var owner = new MainWindow(fixture.ProfileStore, fixture.SettingsStore) { ShowActivated = false, ShowInTaskbar = false };
        using var writing = new ManualResetEventSlim();
        var output = Path.Combine(folder, "cancelled.rdcmbackup");
        owner.Show();
        try
        {
            owner.ShowWorkspaceBackup(capture => new(capture, _ => output, (_, _, _, _, cancellation, _, _) =>
            {
                writing.Set();
                cancellation.WaitHandle.WaitOne(TimeSpan.FromSeconds(8));
                cancellation.ThrowIfCancellationRequested();
            }));
            var dialog = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
            var choose = Find<Button>(dialog, "ChooseLocation");
            WaitUntil(() => choose.IsVisible);
            Find<CheckBox>(dialog, "IncludeNotes").IsChecked = Find<CheckBox>(dialog, "ProtectWithPassphrase").IsChecked = true;
            var fields = new[] { Find<PasswordBox>(dialog, "Passphrase"), Find<PasswordBox>(dialog, "PassphraseConfirmation") };
            foreach (var field in fields) field.Password = "a passphrase for this check";
            ((IInvokeProvider)new ButtonAutomationPeer(choose)).Invoke();
            WaitUntil(() => writing.IsSet);
            Press(dialog, Key.Escape);
            WaitUntil(() => !Find<ProgressBar>(dialog, "BackupProgressBar").IsVisible);
            Require(dialog.IsVisible && choose.IsVisible && Find<CheckBox>(dialog, "IncludeNotes").IsChecked == true &&
                    Find<CheckBox>(dialog, "ProtectWithPassphrase").IsChecked == true && fields.All(field => field.IsVisible && field.Password == "a passphrase for this check"), "The review is back, with everything still chosen.");
            Require(Find<TextBlock>(dialog, "BackupStatus").Text == "Backup cancelled. No file was saved." && !File.Exists(output), "It says that nothing was saved.");
            dialog.Close();
        }
        finally { owner.Close(); }
    });

    public static void Narrator(int dpi, string stateFile) => WithFolder(folder =>
    {
        var monitor = MonitorLayout.GetMonitors().FirstOrDefault(item => item.Dpi.Value == dpi)
            ?? throw new InvalidOperationException("The requested DPI monitor is unavailable.");
        var fixture = new WorkspaceFixture(folder);
        fixture.Settings.MainWindow = WindowPlacementSettings.CenteredOn(monitor, 940, 600);
        fixture.SettingsStore.Save(fixture.Settings);
        var owner = new MainWindow(fixture.ProfileStore, fixture.SettingsStore)
        {
            Title = "RDPlex workspace backup Narrator check", ShowInTaskbar = true
        };
        owner.Show();
        if (dpi == 168) ApplyBackupHighContrast();
        owner.ShowWorkspaceBackup(capture => new(capture, dialog => WorkspaceBackupDialog.AskForDestination(dialog, folder),
            (path, snapshot, notes, passphrase, cancellation, progress, beginPublication) =>
            {
                // The practice run is confined to its own synthetic directory.
                Require(Path.GetDirectoryName(Path.GetFullPath(path)) == folder, "Choose the suggested synthetic folder.");
                WorkspaceBackupArchive.Export(path, snapshot, notes, cancellation, progress, (step, _) =>
                {
                    if (step is BackupStep.WriteManifest or BackupStep.Reopen)
                        cancellation.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(1200));
                }, beginPublication, passphrase);
            }));
        var review = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
        review.Closed += (_, _) =>
        {
            var output = Directory.EnumerateFiles(folder, "*.rdcmbackup").SingleOrDefault();
            bool encrypted;
            using (var file = output is null ? null : File.OpenRead(output)) encrypted = file is not null && WorkspaceBackupEnvelope.IsSealed(file);
            // D4: the dialog verified an encrypted export with its passphrase, which is gone once the dialog closes.
            File.WriteAllText(stateFile, output is null ? "Closed without export" : encrypted ? "Encrypted export" :
                WorkspaceBackupArchive.Verify(output, CancellationToken.None).NotesIncluded
                    ? "Verified export with Notes" : "Verified export without Notes");
            owner.Close();
            Dispatcher.ExitAllFrames();
        };
        File.WriteAllText(stateFile, "Ready");
        Dispatcher.Run();
    });

    // D4: the passphrase fields in the real dialog, with the diagnostic log on and a trace listener watching.
    public static void PassphraseDesktop() => WithFolder(folder =>
    {
        const string canary = "Fictional-canary-passphrase-UI-5K";
        var fixture = new WorkspaceFixture(folder);
        var log = new DiagnosticLog(Path.Combine(folder, "diagnostics"));
        using var trace = new StringWriter();
        using var listener = new TextWriterTraceListener(trace);
        AppLog.Attach(log);
        Trace.Listeners.Add(listener);
        var owner = new MainWindow(fixture.ProfileStore, fixture.SettingsStore) { ShowInTaskbar = false };
        var output = Path.Combine(folder, "protected.rdcmbackup");
        var picked = 0;
        try
        {
            owner.Show();
            AppLog.Information("D4 check: the diagnostic log is on.");
            owner.ShowWorkspaceBackup(capture => new(capture, _ => { picked++; return output; },
                (path, snapshot, notes, passphrase, cancellation, progress, beginPublication) => WorkspaceBackupArchive.Export(path, snapshot,
                    notes, cancellation, progress, beginPublication: beginPublication, passphrase: passphrase)));
            var dialog = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
            var choose = Find<Button>(dialog, "ChooseLocation");
            WaitUntil(() => choose.IsVisible);
            var protect = Find<CheckBox>(dialog, "ProtectWithPassphrase");
            var fields = Find<Border>(dialog, "PassphraseFields");
            var first = Find<PasswordBox>(dialog, "Passphrase");
            var second = Find<PasswordBox>(dialog, "PassphraseConfirmation");
            var error = Find<TextBlock>(dialog, "PassphraseError");
            var warning = Find<TextBlock>(dialog, "PlaintextWarning");
            Require(protect.IsChecked == false && !fields.IsVisible && GetName(warning).Contains("isn't encrypted"), "Protection starts off.");
            Require(GetName(protect) == "Protect with a passphrase" && GetName(first) == "Passphrase" && GetName(second) == "Confirm passphrase" &&
                    AutomationProperties.GetHelpText(protect).Contains("can't be recovered") &&
                    first.MaxLength == BackupPassphrase.MaxLength && second.MaxLength == BackupPassphrase.MaxLength,
                "The passphrase controls are named, explained and limited to what the recovery prompt accepts.");
            ((IToggleProvider)new CheckBoxAutomationPeer(protect)).Toggle();
            WaitUntil(() => fields.IsVisible);
            Require(GetName(warning).Contains("is encrypted") && !GetName(warning).Contains("isn't encrypted"), "The footer says the backup is encrypted.");
            ApplyBackupHighContrast();
            foreach (var field in new[] { first, second })
                Require(SameColour(field.Foreground, dialog.FindResource("PrimaryText")) &&
                        SameColour(field.Background, dialog.FindResource("ControlBackground")) &&
                        SameColour(field.BorderBrush, dialog.FindResource("InputStrokeBrush")), "A password field misses the theme's input colours.");
            if (dialog.IsActive || dialog.Activate())
            {
                protect.Focus();
                Require(protect.MoveFocus(new(FocusNavigationDirection.Next)) && first.IsKeyboardFocused, "Tab moves to the passphrase.");
                Require(first.MoveFocus(new(FocusNavigationDirection.Next)) && second.IsKeyboardFocused, "Tab moves to the confirmation.");
                Require(second.MoveFocus(new(FocusNavigationDirection.Previous)) && first.IsKeyboardFocused, "Shift+Tab returns to the passphrase.");
            }
            else
            {
                Require(new Control[] { protect, first, second }.All(control => control.Focusable && control.IsTabStop && control.IsEnabled),
                    "The background review keeps the passphrase controls in the Tab order.");
            }

            ((IInvokeProvider)new ButtonAutomationPeer(choose)).Invoke();
            WaitUntil(() => error.Text.Length > 0);
            Require(picked == 0 && error.Text.Contains("Enter a passphrase") && UiAssist.GetHasError(first), "An empty passphrase opened the file picker.");
            first.Password = canary;
            second.Password = canary + "x";
            ((IInvokeProvider)new ButtonAutomationPeer(choose)).Invoke();
            WaitUntil(() => error.Text.Contains("don't match"));
            Require(picked == 0 && first.Password.Length == 0 && second.Password.Length == 0, "A mismatched pair opened the file picker or stayed typed.");
            first.Password = canary;
            second.Password = canary;
            ((IInvokeProvider)new ButtonAutomationPeer(choose)).Invoke();
            var cancel = Find<Button>(dialog, "CancelBackup");
            WaitUntil(() => picked == 1);
            WaitUntil(() => Equals(cancel.Content, "_Close") || choose.IsVisible);
            var status = Find<TextBlock>(dialog, "BackupStatus").Text;
            Require(status == "It's encrypted. RDPlex checked the file after writing it.", $"Unexpected encrypted backup result: {status}");
            Require(picked == 1 && error.Text.Length == 0 && first.Password.Length == 0 && second.Password.Length == 0,
                "The fields weren't cleared after the backup.");
            try
            {
                WorkspaceBackupArchive.Verify(output, CancellationToken.None);
                throw new InvalidOperationException("The backup opened without its passphrase.");
            }
            catch (WorkspaceBackupException exception) when (exception.Problem == BackupProblem.PassphraseRequired) { }
            using (var passphrase = BackupPassphrase.From(canary))
                Require(WorkspaceBackupArchive.Verify(output, CancellationToken.None, passphrase).Payloads.Length == 4);
            Press(dialog, Key.Escape);
            owner.Close();
            WaitUntil(() => !owner.IsVisible);
            Trace.Flush();
            Require(!trace.ToString().Contains(canary), "The passphrase reached the trace.");
            RequireNowhere(folder, canary);
        }
        finally
        {
            AppLog.Detach(log);
            Trace.Listeners.Remove(listener);
            if (owner.IsVisible)
            {
                owner.Close();
                WaitUntil(() => !owner.IsVisible);
            }
            ThemeManager.Apply("System");
        }
    });

    private static bool SameColour(System.Windows.Media.Brush brush, object resource) =>
        brush is SolidColorBrush actual && resource is SolidColorBrush expected && actual.Color == expected.Color;

    private static void ApplyBackupHighContrast()
    {
        var palette = (IReadOnlyDictionary<string, System.Windows.Media.Color>)typeof(ThemeManager)
            .GetMethod("HighContrastPalette", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;
        foreach (var (key, color) in palette)
            Application.Current.Resources[key] = new SolidColorBrush(color);
    }

    private static string GetName(FrameworkElement element) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";

    private static T Find<T>(FrameworkElement element, string name) where T : FrameworkElement =>
        (T)element.FindName(name);

    private static void Press(FrameworkElement element, Key key) =>
        element.RaiseEvent(new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(element)!, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });

    private static void WaitUntil(Func<bool> predicate)
    {
        var limit = Stopwatch.StartNew();
        while (!predicate())
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(10))
                throw new InvalidOperationException("Workspace backup desktop check timed out.");
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
            Thread.Sleep(10);
        }
    }
}
