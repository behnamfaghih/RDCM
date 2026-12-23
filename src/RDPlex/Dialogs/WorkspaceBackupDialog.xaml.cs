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
    private readonly Action<string, WorkspaceBackupSnapshot, bool, BackupPassphrase?, CancellationToken, IProgress<BackupProgress>, Func<bool>> _export;
    private BackupOperation? _operation;
    private WorkspaceBackupSnapshot? _snapshot;
    private bool _choosingLocation;
    private bool _closeWhenIdle;
    private DateTimeOffset _takenAt;

    /// <summary>I3: when this PC last made a backup, said in the review.</summary>
    internal DateTimeOffset? LastBackup { get; set; }

    /// <summary>I3: called once a backup is written and checked, with the time its content is from.</summary>
    internal Action<DateTimeOffset>? BackedUp { get; set; }

    internal WorkspaceBackupDialog(Func<CancellationToken, WorkspaceBackupSnapshot> capture,
        Func<Window, string?>? chooseDestination = null,
        Action<string, WorkspaceBackupSnapshot, bool, BackupPassphrase?, CancellationToken, IProgress<BackupProgress>, Func<bool>>? export = null)
    {
        _capture = capture;
        _chooseDestination = chooseDestination ?? (owner => AskForDestination(owner));
        _export = export ?? ((path, snapshot, notes, passphrase, token, progress, beginPublication) =>
            WorkspaceBackupArchive.Export(path, snapshot, notes, token, progress, beginPublication: beginPublication, passphrase: passphrase));
        InitializeComponent();
        ShowExcluded();
        ThemeManager.TrackWindow(this);
        WindowPlacer.TrackDialog(this);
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
            _takenAt = DateTimeOffset.Now;
            await Task.Run(() => snapshot.Validate(notesIncluded: false, readingArchive: false, operation.Token));
            operation.Token.ThrowIfCancellationRequested();
            _snapshot = snapshot;
            BackupCounts.Text = string.Join(" · ", Count(snapshot.Profiles.Length, "connection"), Count(snapshot.Templates.Templates.Length, "template"),
                Count(snapshot.SavedViews.Views.Length, "saved view"), Count(snapshot.Preferences.FavoriteProfileIds.Length, "favourite"));
            ShowReview($"Your workspace as it was when this window opened. {LastBackupText.For(LastBackup, DateTime.Now)}.");
            FocusManager.SetFocusedElement(this, BackupCounts);
            BackupCounts.Focus();
        }
        catch (OperationCanceledException) { Finish("Backup cancelled. No file was saved."); }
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
        // D4: checked before the location picker opens; the copy is cleared from memory when this backup ends.
        using var passphrase = ProtectWithPassphrase.IsChecked == true ? TakePassphrase() : null;
        if (ProtectWithPassphrase.IsChecked == true && passphrase is null) return;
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
        ShowReviewing(false);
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
            await Task.Run(() => _export(destination, snapshot, notes, passphrase, operation.Token, progress, operation.TryBeginPublication));
            BackedUp?.Invoke(_takenAt);
            BackupHeading.Text = "Backup created";
            SavedPlace.Text = $"{System.IO.Path.GetFileName(destination)}{Environment.NewLine}{System.IO.Path.GetDirectoryName(destination)}";
            SavedPlace.Visibility = Visibility.Visible;
            var result = $"{(passphrase is null ? "" : "It's encrypted. ")}RDPlex checked the file after writing it.";
            // The title says that it's created; a screen reader hears it here.
            System.Windows.Automation.AutomationProperties.SetName(BackupStatus, $"Backup created. {result}");
            Finish(result);
        }
        // Everything chosen is still there, so another try starts from it.
        catch (OperationCanceledException)
        {
            ShowReview("Backup cancelled. No file was saved.");
            ChooseLocation.Focus();
        }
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
        ShowReviewing(true);
        Announce(message);
    }

    /// <summary>The review with its status under the title, or the status alone in the middle.</summary>
    private void ShowReviewing(bool reviewing)
    {
        var show = reviewing ? Visibility.Visible : Visibility.Collapsed;
        (Review.Visibility, ChooseLocation.Visibility) = (show, show);
        WorkingState.Visibility = reviewing ? Visibility.Collapsed : Visibility.Visible;
        (reviewing ? WorkingStatus : ReviewStatus).Child = null;
        (reviewing ? ReviewStatus : WorkingStatus).Child = BackupStatus;
        BackupStatus.SetResourceReference(System.Windows.Controls.TextBlock.FontSizeProperty, reviewing ? "FontSizeCaption" : "FontSizeBody");
        BackupStatus.TextAlignment = reviewing ? TextAlignment.Left : TextAlignment.Center;
        BackupStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, reviewing ? "SecondaryText" : "PrimaryText");
    }

    private static string Count(int count, string what) => $"{count:N0} {what}{(count == 1 ? "" : "s")}";

    private void Finish(string message)
    {
        _snapshot = null;
        Passphrase.Clear();
        PassphraseConfirmation.Clear();
        CancelBackup.IsEnabled = true;
        BackupProgressBar.Visibility = Visibility.Collapsed;
        ShowReviewing(false);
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
        ShowExcluded();
        NotesWarning.Visibility = IncludeNotes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NotesWarning.IsVisible)
            UIElementAutomationPeer.CreatePeerForElement(NotesWarning)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ShowExcluded()
    {
        ExcludedData.Text = $"{(IncludeNotes.IsChecked == true ? "Recent" : "Notes, recent")} history, open sessions, window sizes and positions, the list's width, recovery points and the diagnostic log with its setting. " +
            "RDPlex never stores passwords, so a backup has none.";
        System.Windows.Automation.AutomationProperties.SetName(ExcludedData, $"Not included. {ExcludedData.Text}");
    }

    private void PassphraseChanged(object sender, RoutedEventArgs e)
    {
        if (PassphraseFields is null) return;
        var protect = ProtectWithPassphrase.IsChecked == true;
        PassphraseFields.Visibility = protect ? Visibility.Visible : Visibility.Collapsed;
        // The switch says what protection does; the note is only about a file that anyone can read.
        PlaintextNotice.Visibility = protect ? Visibility.Collapsed : Visibility.Visible;
        if (protect) return;
        Passphrase.Clear();
        PassphraseConfirmation.Clear();
        ShowPassphraseError(null);
    }

    /// <summary>D4: why the typed passphrase can't be used, or null when both fields hold the same passphrase.</summary>
    internal static string? PassphraseProblem(BackupPassphrase passphrase, BackupPassphrase confirmation) =>
        passphrase.Length == 0 ? "Enter a passphrase, or clear Protect with a passphrase." :
        !passphrase.Matches(confirmation) ? "The passphrases don't match. Type the passphrase again in both fields." :
        passphrase.IsWellFormed ? null : "The passphrase has a character that can't be used. Type it again without it.";

    // Neither field's text becomes a string; a refused pair is cleared and focus returns to the first field.
    private BackupPassphrase? TakePassphrase()
    {
        using var typed = Passphrase.SecurePassword;
        using var retyped = PassphraseConfirmation.SecurePassword;
        var passphrase = BackupPassphrase.From(typed);
        using var confirmation = BackupPassphrase.From(retyped);
        var problem = PassphraseProblem(passphrase, confirmation);
        ShowPassphraseError(problem);
        if (problem is null) return passphrase;
        passphrase.Dispose();
        Passphrase.Clear();
        PassphraseConfirmation.Clear();
        Passphrase.Focus();
        return null;
    }

    private void ShowPassphraseError(string? problem)
    {
        PassphraseError.Text = problem ?? "";
        UiAssist.SetHasError(Passphrase, problem is not null);
        UiAssist.SetHasError(PassphraseConfirmation, problem is not null);
        if (problem is not null)
            UIElementAutomationPeer.CreatePeerForElement(PassphraseError)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    protected override void OnClosed(EventArgs e)
    {
        Passphrase.Clear();
        PassphraseConfirmation.Clear();
        base.OnClosed(e);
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
