using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;

namespace RDCM;

public partial class WorkspaceBackupDialog : Window
{
    private readonly Func<CancellationToken, WorkspaceBackupSnapshot> _capture;
    private readonly Func<Window, string?> _chooseDestination;
    private readonly Action<string, WorkspaceBackupSnapshot, bool, CancellationToken, IProgress<BackupProgress>, Func<bool>> _export;
    private BackupOperation? _operation;
    private WorkspaceBackupSnapshot? _snapshot;
    private bool _choosingLocation;
    private bool _closeWhenIdle;

    internal WorkspaceBackupDialog(Func<CancellationToken, WorkspaceBackupSnapshot> capture,
        Func<Window, string?>? chooseDestination = null,
        Action<string, WorkspaceBackupSnapshot, bool, CancellationToken, IProgress<BackupProgress>, Func<bool>>? export = null)
    {
        _capture = capture;
        _chooseDestination = chooseDestination ?? (owner => AskForDestination(owner));
        _export = export ?? ((path, snapshot, notes, token, progress, beginPublication) =>
            WorkspaceBackupArchive.Export(path, snapshot, notes, token, progress, beginPublication: beginPublication));
        InitializeComponent();
        ThemeManager.TrackWindow(this);
        MonitorLayout.LimitHeightToMonitorWorkArea(this);
        ContentRendered += (_, _) => MonitorLayout.KeepInsideMonitorWorkArea(this);
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(() => MonitorLayout.KeepInsideMonitorWorkArea(this), DispatcherPriority.Loaded);
        Loaded += Prepare;
    }

    private async void Prepare(object sender, RoutedEventArgs e)
    {
        Loaded -= Prepare;
        CancelBackup.Focus();
        using var operation = Begin("Preparing workspace…");
        try
        {
            // Let the progress state render and accept cancellation before the dispatcher-owned copy.
            await Dispatcher.Yield(DispatcherPriority.Background);
            operation.Token.ThrowIfCancellationRequested();
            var snapshot = _capture(operation.Token);
            await Task.Run(() => snapshot.Validate(notesIncluded: false, readingArchive: false, operation.Token));
            operation.Token.ThrowIfCancellationRequested();
            _snapshot = snapshot;
            BackupCounts.Text = $"Profiles  {snapshot.Profiles.Length:N0}\nTemplates  {snapshot.Templates.Templates.Length:N0}\n" +
                $"Saved Views  {snapshot.SavedViews.Views.Length:N0}\nFavourites  {snapshot.Preferences.FavoriteProfileIds.Length:N0}";
            ShowReview("Review the workspace captured when this backup opened.");
            FocusManager.SetFocusedElement(this, BackupCounts);
            BackupCounts.Focus();
        }
        catch (OperationCanceledException) { Finish("Workspace backup cancelled."); }
        catch (WorkspaceBackupException exception) { Finish(exception.Message); }
        finally
        {
            _operation = null;
            CloseIfRequested();
        }
    }

    internal static string? AskForDestination(Window owner, string? initialDirectory = null)
    {
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save workspace backup",
            Filter = "RDPlex workspace backup (*.rdcmbackup)|*.rdcmbackup",
            DefaultExt = WorkspaceBackupArchive.Extension,
            FileName = $"RDPlex-workspace-{DateTime.Today:yyyy-MM-dd}{WorkspaceBackupArchive.Extension}",
            AddExtension = true,
            CheckPathExists = true,
            OverwritePrompt = false,
            CreatePrompt = false,
            AddToRecent = false,
            DereferenceLinks = false
        };
        if (initialDirectory is not null) picker.InitialDirectory = initialDirectory;
        return picker.ShowDialog(owner) == true ? picker.FileName : null;
    }

    private async void ChooseLocation_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot is not { } snapshot || _operation is not null || _choosingLocation) return;
        string? destination;
        _choosingLocation = true;
        try { destination = _chooseDestination(this); }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            Announce("RDPlex could not open the backup location picker. Try again.");
            destination = null;
        }
        finally { _choosingLocation = false; }
        if (_closeWhenIdle)
        {
            Close();
            return;
        }
        if (destination is null) return;

        var notes = IncludeNotes.IsChecked == true;
        using var operation = Begin("Preparing backup…");
        Review.Visibility = Visibility.Collapsed;
        PlaintextWarning.Visibility = Visibility.Collapsed;
        ChooseLocation.Visibility = Visibility.Collapsed;
        CancelBackup.Focus();
        var progress = new Progress<BackupProgress>(stage =>
        {
            if (_operation != operation || operation.Token.IsCancellationRequested) return;
            if (stage == BackupProgress.Publishing) CancelBackup.IsEnabled = false;
            Announce(stage switch
            {
                BackupProgress.Writing => "Writing backup…",
                BackupProgress.Verifying => "Verifying backup…",
                _ => "Publishing backup…"
            });
        });
        try
        {
            await Task.Run(() => _export(destination, snapshot, notes, operation.Token, progress, operation.TryBeginPublication));
            Finish("Workspace backup created and verified.");
        }
        catch (OperationCanceledException) { Finish("Workspace backup cancelled."); }
        catch (WorkspaceBackupException exception)
        {
            if (exception.Problem is BackupProblem.DestinationExists or BackupProblem.LocalPath or BackupProblem.Limit or
                BackupProblem.Write or BackupProblem.Publication)
            {
                ShowReview(exception.Message);
                ChooseLocation.Focus();
            }
            else
            {
                Finish(exception.Problem == BackupProblem.Verification
                    ? "RDPlex could not verify the workspace backup. No backup was published."
                    : exception.Message);
            }
        }
        finally
        {
            _operation = null;
            CloseIfRequested();
        }
    }

    internal bool DeferOwnerClose()
    {
        if (_operation is null && !_choosingLocation) return false;
        _closeWhenIdle = true;
        RequestCancellation();
        return true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_operation is not null || _choosingLocation)
        {
            e.Cancel = true;
            RequestCancellation();
        }
        base.OnClosing(e);
    }

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_operation is null) Close();
            else RequestCancellation();
        }
        base.OnPreviewKeyDown(e);
    }

    private BackupOperation Begin(string message)
    {
        Announce(message);
        BackupProgressBar.Visibility = Visibility.Visible;
        return _operation = new();
    }

    private void RequestCancellation()
    {
        if (_operation?.TryCancel() == true) Announce("Cancelling backup…");
    }

    private void CloseIfRequested()
    {
        if (_closeWhenIdle) Close();
    }

    private void ShowReview(string message)
    {
        CancelBackup.IsEnabled = true;
        BackupProgressBar.Visibility = Visibility.Collapsed;
        Review.Visibility = Visibility.Visible;
        PlaintextWarning.Visibility = Visibility.Visible;
        ChooseLocation.Visibility = Visibility.Visible;
        Announce(message);
    }

    private void Finish(string message)
    {
        _snapshot = null;
        CancelBackup.IsEnabled = true;
        BackupProgressBar.Visibility = Visibility.Collapsed;
        CancelBackup.Content = "_Close";
        Announce(message);
        CancelBackup.Focus();
    }

    private void Announce(string message)
    {
        BackupStatus.Text = message;
        UIElementAutomationPeer.CreatePeerForElement(BackupStatus)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void NotesChanged(object sender, RoutedEventArgs e)
    {
        if (NotesWarning is null) return;
        NotesWarning.Visibility = IncludeNotes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NotesWarning.IsVisible)
            UIElementAutomationPeer.CreatePeerForElement(NotesWarning)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is null) Close();
        else RequestCancellation();
    }

    private sealed class BackupOperation : IDisposable
    {
        private const int Pending = 0;
        private const int Cancelling = 1;
        private const int Publishing = 2;
        private readonly CancellationTokenSource _source = new();
        private int _state;

        public CancellationToken Token => _source.Token;

        public bool TryCancel()
        {
            if (Interlocked.CompareExchange(ref _state, Cancelling, Pending) != Pending) return false;
            _source.Cancel();
            return true;
        }

        public bool TryBeginPublication() => Interlocked.CompareExchange(ref _state, Publishing, Pending) == Pending;

        public void Dispose() => _source.Dispose();
    }
}
