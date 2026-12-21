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
            // C2: Back up workspace is in the Data menu, which keeps the old accessible name.
            var menuItem = Find<MenuItem>(owner, "WorkspaceBackupMenuItem");
            Require(new MenuItemAutomationPeer(menuItem).GetName() == "Create workspace backup");
            var toolbar = Find<Button>(owner, "DataButton");
            var goTo = Find<Button>(owner, "CommandPaletteButton");
            Require(toolbar.TranslatePoint(new System.Windows.Point(toolbar.ActualWidth, 0), owner).X <=
                    goTo.TranslatePoint(new System.Windows.Point(), owner).X, "Data and Go to do not overlap at minimum width.");
            var command = ((CommandRegistry)typeof(MainWindow).GetField("_commands",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!).Get("workspace.backup");
            Require(command.ShowInPalette && command.Shortcut is null);
            command.Execute();
            var first = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
            WaitUntil(() => Find<Button>(first, "ChooseLocation").IsVisible);
            Require(Find<CheckBox>(first, "IncludeNotes").IsChecked == false);
            Press(first, Key.Escape);
            Require(!first.IsVisible && !File.Exists(output), "Escape should close the review.");

            owner.ShowWorkspaceBackup(capture => new(capture, _ => output, (path, snapshot, notes, cancellation, progress, beginPublication) =>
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
            Require(GetName(counts).Contains("Profiles  1") && GetName(counts).Contains("Templates  1") &&
                    GetName(counts).Contains("Saved Views  1") && GetName(counts).Contains("Favourites  1"));
            Require(GetName(settings).Contains("collapsed groups") && GetName(exclusions).Contains("stored credentials") &&
                    GetName(warning).Contains("plaintext") && GetName(warning).Contains("Windows account names"));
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
            Require(toggle.ToggleState == ToggleState.Off && GetName(notesCheck) == "Include profile Notes");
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
            Require(result.Contains("created and verified"), $"Unexpected desktop export result: {result}");
            Require(WorkspaceBackupArchive.Verify(output, CancellationToken.None).NotesIncluded);
            Require(System.Text.Encoding.UTF8.GetString(ReadEntries(output)[1].Data).Contains("Fictional workstation"));
            Press(dialog, Key.Escape);

            writing.Reset();
            var cancelled = Path.Combine(folder, "cancelled-on-close.rdcmbackup");
            owner.ShowWorkspaceBackup(capture => new(capture, _ => cancelled, (path, snapshot, notes, cancellation, progress, beginPublication) =>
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
            (path, snapshot, notes, cancellation, progress, beginPublication) =>
            {
                // The practice run is confined to its own synthetic directory.
                Require(Path.GetDirectoryName(Path.GetFullPath(path)) == folder, "Choose the suggested synthetic folder.");
                WorkspaceBackupArchive.Export(path, snapshot, notes, cancellation, progress, (step, _) =>
                {
                    if (step is BackupStep.WriteManifest or BackupStep.Reopen)
                        cancellation.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(1200));
                }, beginPublication);
            }));
        var review = owner.OwnedWindows.OfType<WorkspaceBackupDialog>().Single();
        review.Closed += (_, _) =>
        {
            var output = Directory.EnumerateFiles(folder, "*.rdcmbackup").SingleOrDefault();
            File.WriteAllText(stateFile, output is null ? "Closed without export" :
                WorkspaceBackupArchive.Verify(output, CancellationToken.None).NotesIncluded
                    ? "Verified export with Notes" : "Verified export without Notes");
            owner.Close();
            Dispatcher.ExitAllFrames();
        };
        File.WriteAllText(stateFile, "Ready");
        Dispatcher.Run();
    });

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
