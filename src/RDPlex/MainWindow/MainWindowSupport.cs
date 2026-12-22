using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RDCM;

public partial class MainWindow
{
    private IReadOnlyList<ConnectionTemplate> TemplatesForNewProfile()
    {
        try { return _templateStore.Load(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            StatusText.Text = "Connection templates are unavailable. You can still create a connection.";
            return [];
        }
    }

    /// <summary>Opens Template Manager. With connections selected it also offers Apply to selected (A8), which goes through the review.</summary>
    private void ShowTemplates()
    {
        var selected = SelectedProfiles;
        ConnectionTemplate? apply;
        try
        {
            var store = new TemplateStore(_templateStore.WorkspaceFilePath);
            var dialog = new TemplateManagerDialog(store, store.Load(), [.. selected.Select(profile => profile.Name)], Profiles) { Owner = DialogOwner };
            dialog.ShowDialog();
            apply = dialog.ApplyRequested;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Templates unavailable", TemplateManagerDialog.TemplateError(exception), ChoiceDialogKind.Warning);
            return;
        }
        if (apply is not null) ApplyTemplateToSelected(apply, selected);
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (DemoFilesUnavailable()) return;
        if (!CanModifyProfiles()) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import connections",
            Filter = "Connection files (*.rdp;*.rdg;*.xml;*.json)|*.rdp;*.rdg;*.xml;*.json|Remote Desktop files (*.rdp)|*.rdp|" +
                "RDCMan files (*.rdg)|*.rdg|mRemoteNG files (*.xml)|*.xml|RDPlex connection JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }
        ImportFiles(picker.FileNames);
    }

    // Dropping files on the window starts the same import as the picker. Text drops keep their usual targets.
    private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        // B12: a tab dragged off the strip can't be dropped anywhere else; A17: nor can connections off a group header.
        if (e.Data.GetDataPresent(TabDragFormat) || e.Data.GetDataPresent(ProfileDragFormat))
        {
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (IsDemo)
        {
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = System.Windows.DragDropEffects.Copy;
        e.Handled = true;
    }

    private void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
        if (IsDemo)
        {
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            return;
        }
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        e.Handled = true;
        // Review after the drop completes, so the program the files came from isn't held by the modal review.
        Dispatcher.InvokeAsync(() =>
        {
            if (CanModifyProfiles()) ImportFiles(paths);
        });
    }

    /// <summary>One RDCM JSON export, or any number of .rdp, .rdg and mRemoteNG files, goes through the review and a recovery point.</summary>
    internal void ImportFiles(IReadOnlyList<string> paths)
    {
        if (DemoFilesUnavailable() || paths.Count == 0) return;
        var jsonExport = RdpFileImport.IsJsonExportSelection(paths);
        try
        {
            var plan = jsonExport ? _store.PreviewImport(Profiles, paths[0]) : _store.PreviewRdpImport(Profiles, paths);
            var preview = new ProfileReviewDialog(plan) { Owner = DialogOwner };
            // Apply what was reviewed, including each Skip, Add or Add as copy choice; it keeps the reviewed revision.
            if (preview.ShowDialog() == true && preview.Plan is { CanApply: true } reviewed)
            {
                ApplyReviewedProfileChange(reviewed);
            }
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Import unavailable", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (InvalidDataException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Import unavailable", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Import unavailable",
                "The selected file is not a valid RDPlex connection export.", ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Import unavailable",
                "The selected file or the current connections could not be read. Check file access and try again.",
                ChoiceDialogKind.Warning);
        }
    }

    private void AddSeveral_Click(object sender, RoutedEventArgs e) => AddSeveral();

    /// <summary>A11: new connections from a pasted list or range, through the import review and a recovery point.</summary>
    private void AddSeveral()
    {
        if (!CanModifyProfiles()) return;
        var dialog = new AddSeveralDialog(GroupPath.Tree(Profiles.Select(profile => profile.Group))) { Owner = DialogOwner };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var review = new ProfileReviewDialog(_store.PreviewAddSeveral(Profiles, dialog.Entries, dialog.Group, dialog.Username))
                { Owner = DialogOwner };
            if (review.ShowDialog() == true && review.Plan is { CanApply: true } reviewed)
            {
                ApplyReviewedProfileChange(reviewed);
            }
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Add unavailable",
                "The current connections could not be read or verified. Check file access and try again.", ChoiceDialogKind.Warning);
        }
    }

    private void RestoreProfiles_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<ProfileRecoveryPoint> points;
        try
        {
            points = _store.GetRecoveryPoints();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Restore unavailable",
                "RDPlex could not read the recovery point folder. Check file access and try again.", ChoiceDialogKind.Warning);
            return;
        }
        if (points.Count == 0)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Restore connections",
                "Apply an import, restore, or inventory-wide tag change to create a recovery point.",
                ChoiceDialogKind.Information);
            return;
        }

        var preview = new ProfileReviewDialog(points, point => _store.PreviewRestore(Profiles, point)) { Owner = DialogOwner };
        if (preview.ShowDialog() == true && preview.Plan is { } plan)
        {
            ApplyReviewedProfileChange(plan);
        }
    }

    private void ApplyReviewedProfileChange(ProfileChangePlan plan)
    {
        var before = CaptureBeforeChange();
        try
        {
            ForgetUndo();
            ProtectDiagnosticIdentities(plan.After);
            _store.Apply(plan);
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connections changed", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (NotSupportedException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connection change could not be saved", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Connection change could not be saved",
                "RDPlex could not save the connections and their recovery point. Check file access and free disk space, then try again.",
                ChoiceDialogKind.Error);
            return;
        }

        var selectedId = SelectedProfile?.Id;
        var updatedProfiles = plan.IsRestore ? plan.After : Profiles.Concat(plan.After.Skip(plan.Before.Count)).ToArray();
        _profiles.ReplaceAll(updatedProfiles);

        _profilesLoaded = true;
        _workspaceProfilesSkipped = false;
        // A20: an import can be undone; a restore is itself the way back, so it ends the undo step.
        var imported = plan.After.Count - plan.Before.Count;
        if (plan.IsRestore)
            StatusText.Text = "Connections restored. A new recovery point was saved.";
        else
            OfferUndo($"imported {imported} connection(s)", before, $"Imported {imported} connection(s). A recovery point was saved.");
        ReportKeptNewerConnections(this);
        if (plan.IsRestore)
        {
            SavePreferences();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteIds)));
            UpdateRecentRanks();
        }
        UpdateConnectionCount();
        if (selectedId is not null)
        {
            ConnectionsList.SelectedItem = Profiles.FirstOrDefault(profile => profile.Id == selectedId);
        }
        UpdateSelectionCommands();
    }

    private sealed class ProfileCollection : ObservableCollection<ConnectionProfile>
    {
        public void ReplaceAll(IReadOnlyList<ConnectionProfile> profiles)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var profile in profiles)
            {
                Items.Add(profile);
            }
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }


    /// <summary>D3 tests answer the Save dialog (A10: the folder choice) here; null means the choice was cancelled.</summary>
    internal Func<ExportFormat, string?>? ExportPathPrompt { get; set; }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (DemoFilesUnavailable()) return;
        var choice = new ExportDialog(Profiles.ToArray(), SelectedProfilesOnScreen) { Owner = DialogOwner };
        if (choice.ShowDialog() != true) return;
        var chosen = choice.Chosen;
        if ((ExportPathPrompt is { } prompt ? prompt(choice.Format) : AskExportPath(choice.Format)) is not { } path) return;
        if (choice.Format == ExportFormat.Rdp)
        {
            ExportRdpFiles(path, chosen);
            return;
        }
        if (IsWorkspaceFile(path))
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Export unavailable",
                "Choose a different file. RDPlex uses this file for its own saved data.", ChoiceDialogKind.Warning);
            return;
        }

        try
        {
            if (choice.Format == ExportFormat.Csv) ProfileStore.ExportCsv(path, chosen);
            else ProfileStore.Export(path, chosen);
            StatusText.Text = $"Exported {chosen.Count} connection{(chosen.Count == 1 ? "" : "s")} to {path}";
        }
        catch (InvalidDataException exception)
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Export failed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (IOException exception)
        {
            ShowError("Export failed", "The connections couldn't be written to the selected location.", exception, $"File: {path}");
        }
        catch (UnauthorizedAccessException exception)
        {
            ShowError("Export failed", "Access to the selected location was denied.", exception, $"File: {path}");
        }
    }

    /// <summary>
    /// A10: one .rdp file per connection in the chosen folder, never replacing a file. RDCM's own data folders are refused,
    /// and connections whose file couldn't be written are named, with why.
    /// </summary>
    private void ExportRdpFiles(string folder, IReadOnlyList<ConnectionProfile> chosen)
    {
        if (chosen.Any(profile => IsWorkspaceFile(Path.Combine(folder, RdpFileExport.BaseName(profile.Name) + ".rdp"))))
        {
            ChoiceDialog.ShowMessage(DialogOwner, "Export unavailable",
                "Choose a different folder. RDPlex uses this folder for its own saved data.", ChoiceDialogKind.Warning);
            return;
        }
        var results = RdpFileExport.Export(folder, chosen);
        var written = results.Count(result => result.Path is not null);
        StatusText.Text = written == results.Count
            ? $"Exported {written} connection{(written == 1 ? "" : "s")} as .rdp files to {folder}"
            : $"Exported {written} of {results.Count} connections as .rdp files to {folder}";
        if (written == results.Count) return;
        var failed = results.Where(result => result.Error is not null).ToArray();
        const int listed = 10;
        var lines = failed.Take(listed).Select(result => $"• {result.Profile.Name}: {result.Error}")
            .Concat(failed.Length > listed ? [$"• and {failed.Length - listed} more"] : []);
        ChoiceDialog.ShowMessage(DialogOwner, "Some files weren't written",
            $"RDPlex wrote {written} of {results.Count} .rdp files to {folder}. These connections have no file:\n\n{string.Join("\n", lines)}",
            ChoiceDialogKind.Warning);
    }

    private string? AskExportPath(ExportFormat format)
    {
        if (format == ExportFormat.Rdp)
        {
            var folder = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder for the .rdp files" };
            return folder.ShowDialog(this) == true ? folder.FolderName : null;
        }
        var csv = format == ExportFormat.Csv;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = csv ? "Export a connection inventory" : "Export RDPlex connections",
            Filter = csv ? "Spreadsheet inventory (*.csv)|*.csv" : "RDPlex connection JSON (*.json)|*.json",
            DefaultExt = csv ? ".csv" : ".json",
            AddExtension = true,
            FileName = csv ? "rdplex-inventory.csv" : "rdplex-profiles.json"
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void SystemParameters_StaticPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            ThemeManager.Apply(_settings.Appearance);
            FollowTextSize();
            // High Contrast uses Windows' own title bar; the tabs move to and from it as it's turned on and off.
            _titleBar?.Update();
        }));
    }
}
