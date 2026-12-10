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
            StatusText.Text = "Connection templates are unavailable. You can still create a profile.";
            return [];
        }
    }

    private void ShowTemplates()
    {
        try
        {
            var store = new TemplateStore(_templateStore.WorkspaceFilePath);
            var dialog = new TemplateManagerDialog(store, store.Load()) { Owner = this };
            dialog.ShowDialog();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            ChoiceDialog.ShowMessage(this, "Templates unavailable", TemplateManagerDialog.TemplateError(exception), ChoiceDialogKind.Warning);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (!CanModifyProfiles()) return;
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import RDCM profiles",
            Filter = "RDCM profile JSON (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var plan = _store.PreviewImport(Profiles, picker.FileName);
            var preview = new ProfileReviewDialog(plan) { Owner = this };
            if (preview.ShowDialog() == true)
            {
                ApplyReviewedProfileChange(plan);
            }
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(this, "Import unavailable", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (InvalidDataException exception)
        {
            ChoiceDialog.ShowMessage(this, "Import unavailable", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (JsonException)
        {
            ChoiceDialog.ShowMessage(this, "Import unavailable",
                "The selected file is not a valid RDCM profile export.", ChoiceDialogKind.Warning);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ChoiceDialog.ShowMessage(this, "Import unavailable",
                "The selected file or the current profiles could not be read. Check file access and try again.",
                ChoiceDialogKind.Warning);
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
            ChoiceDialog.ShowMessage(this, "Restore unavailable",
                "RDCM could not read the recovery point folder. Check file access and try again.", ChoiceDialogKind.Warning);
            return;
        }
        if (points.Count == 0)
        {
            ChoiceDialog.ShowMessage(this, "Restore connection profiles",
                "Apply an import, restore, or inventory-wide tag change to create a recovery point.",
                ChoiceDialogKind.Information);
            return;
        }

        var preview = new ProfileReviewDialog(points, point => _store.PreviewRestore(Profiles, point)) { Owner = this };
        if (preview.ShowDialog() == true && preview.Plan is { } plan)
        {
            ApplyReviewedProfileChange(plan);
        }
    }

    private void ApplyReviewedProfileChange(ProfileChangePlan plan)
    {
        try
        {
            _store.Apply(plan);
        }
        catch (ProfileSourceChangedException exception)
        {
            ChoiceDialog.ShowMessage(this, "Profiles changed", exception.Message, ChoiceDialogKind.Warning);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            ChoiceDialog.ShowMessage(this, "Profile change could not be saved",
                "RDCM could not save the profiles and their recovery point. Check file access and free disk space, then try again.",
                ChoiceDialogKind.Error);
            return;
        }

        var selectedId = SelectedProfile?.Id;
        var updatedProfiles = plan.IsRestore ? plan.After : Profiles.Concat(plan.After.Skip(plan.Before.Count)).ToArray();
        _profiles.ReplaceAll(updatedProfiles);

        _profilesLoaded = true;
        _workspaceProfilesSkipped = false;
        StatusText.Text = plan.IsRestore
            ? "Profiles restored. A new recovery point was saved."
            : $"Imported {plan.After.Count - plan.Before.Count} profile(s). A recovery point was saved.";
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


    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export RDCM profiles",
            Filter = "RDCM profile JSON (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            FileName = "rdcm-profiles.json"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            ProfileStore.Export(dialog.FileName, Profiles);
            StatusText.Text = $"Exported {Profiles.Count} profile(s) to {dialog.FileName}";
        }
        catch (InvalidDataException exception)
        {
            ChoiceDialog.ShowMessage(this, "Export failed", exception.Message, ChoiceDialogKind.Warning);
        }
        catch (IOException exception)
        {
            ShowError("Export failed", "The profiles couldn't be written to the selected location.", exception, $"File: {dialog.FileName}");
        }
        catch (UnauthorizedAccessException exception)
        {
            ShowError("Export failed", "Access to the selected location was denied.", exception, $"File: {dialog.FileName}");
        }
    }

    private void AppearanceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || AppearanceBox.SelectedItem is not ComboBoxItem { Content: string appearance })
        {
            return;
        }
        _settings.Appearance = appearance;
        ThemeManager.Apply(appearance);
    }

    private void SystemParameters_StaticPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() => ThemeManager.Apply(_settings.Appearance)));
    }
}
