using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

public partial class SettingsView : UserControl
{
    private readonly SettingsViewModel _vm;
    private readonly Border _restorePanel;
    private readonly Button _restoreButton;
    private readonly Button _confirmRestoreButton;
    private readonly TextBlock _restoreFile;
    private bool _detached;

    public SettingsView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new SettingsViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _restorePanel = this.FindControl<Border>("RestoreConfirmPanel")!;
        _restoreButton = this.FindControl<Button>("RestoreBackupButton")!;
        _confirmRestoreButton = this.FindControl<Button>("ConfirmRestoreButton")!;
        _restoreFile = this.FindControl<TextBlock>("RestoreConfirmFile")!;

        _vm.AppearanceChanged += OnAppearanceChanged;
        _vm.OpenFolderRequested += OnOpenFolderRequested;
        _vm.Backups.CollectionChanged += OnBackupsChanged;
        _vm.PropertyChanged += OnVmPropertyChanged;
        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);

        ApplyLanguage();
        UpdateRestoreState();
        _ = _vm.RefreshAsync();
    }

    private void OnAppearanceChanged()
    {
        App.SetLanguage(App.Host.Session.IsArabic);
        App.ApplyTheme(_vm.IsDark);
    }

    private void BackupList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        UpdateRestoreState();
    }

    private void RestoreBackup_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.SelectedBackup is not { CanRestore: true } backup)
        {
            return;
        }

        _restoreFile.Text = backup.Name;
        _restorePanel.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_restorePanel.IsVisible)
            {
                _confirmRestoreButton.Focus();
            }
        }, DispatcherPriority.Input);
    }

    private void ConfirmRestore_Click(object? sender, RoutedEventArgs e) => HideRestoreConfirm();

    private void CancelRestore_Click(object? sender, RoutedEventArgs e) => HideRestoreConfirm();

    private void HideRestoreConfirm()
    {
        _restorePanel.IsVisible = false;
        _restoreFile.Text = string.Empty;
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_restorePanel.IsVisible)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            HideRestoreConfirm();
            _restoreButton.Focus();
            e.Handled = true;
        }
    }

    private void OnBackupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // A refresh rebuilds the rows: drop the stale selection so the same backup can be
        // reselected (and the restore flow re-armed) after a restore or policy save.
        if (_vm.SelectedBackup is { } selected && !_vm.Backups.Contains(selected))
        {
            _vm.SelectedBackup = null;
        }

        UpdateRestoreState();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.SelectedBackup) or nameof(SettingsViewModel.IsBusy))
        {
            UpdateRestoreState();
        }
    }

    private void UpdateRestoreState()
    {
        var canRestore = _vm.SelectedBackup is { CanRestore: true } && !_vm.IsBusy;
        _restoreButton.IsEnabled = canRestore;
        if (!canRestore)
        {
            HideRestoreConfirm();
        }
    }

    private void OnOpenFolderRequested(string directory)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                App.Messenger.Notify(Lang.Get("ErrorGeneric"), UiSeverity.Error);
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Opening the backup folder failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorGeneric"), UiSeverity.Error);
        }
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;
        Set("RoleLabel", "Role");
        Set("GeneralTitle", "General");
        Set("CompanyLabel", "About");
        Set("ProductLabel", "About");
        Set("DbLabel", "Database");
        Set("ShiftsTitle", "Shifts");
        Set("ServicesTitle", "Services");
        Set("BackupTitle", "Backup");
        Set("OperatorsTitle", "Operators");
        Set("ArabicButton", "العربية");
        Set("FrenchButton", "Français");
        Set("ThemeButton", "Theme");
        Set("NewRuleButton", "Shifts");
        Set("DefaultRuleCheck", "DefaultRule");
        Set("AutoDeductLunchCheck", "AutoDeductLunch");
        Set("BackupButton", "Backup");
        Set("RestoreBackupButton", "Restore");
        Set("OpenBackupFolderButton", "OpenBackupFolder");
        Set("RestoreConfirmTitle", "Restore");
        Set("RestoreConfirmHint", "RestoreConfirmMessage");
        Set("ConfirmRestoreButton", "Restore");
        Set("CancelRestoreButton", "Cancel");
        Set("BackupDailyTimeLabel", "Hours");
        Set("BackupKeepDaysLabel", "WorkDays");
        Set("BackupKeepMonthlyLabel", "Month");
        Set("SaveBackupPolicyButton", "Save");
        Set("RuleCodeLabel", "Serial");
        Set("RuleArLabel", "Name");
        Set("RuleFrLabel", "Name");
        Set("MorningStartLabel", "Date");
        Set("EveningEndLabel", "Date");
        Set("LunchStartLabel", "Date");
        Set("LunchEndLabel", "Date");
        Set("MorningGraceLabel", "Status");
        Set("AfternoonGraceLabel", "Status");
        Set("EarlyLabel", "Status");
        Set("LunchDeductionLabel", "Hours");
        Set("AntiBounceLabel", "Status");
        Set("TargetLabel", "Hours");
        Set("SaveRuleButton", "Save");
        Set("CloseRuleButton", "Close");
    }

    private void Set(string control, string key)
    {
        var label = this.FindControl<TextBlock>(control);
        if (label is not null)
        {
            label.Text = Lang.Get(key);
            return;
        }

        var button = this.FindControl<Button>(control);
        if (button is not null)
        {
            button.Content = key is "العربية" or "Français" ? key : Lang.Get(key);
            return;
        }

        var check = this.FindControl<CheckBox>(control);
        if (check is not null)
        {
            check.Content = Lang.Get(key);
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        App.LanguageChanged -= ApplyLanguage;
        _vm.AppearanceChanged -= OnAppearanceChanged;
        _vm.OpenFolderRequested -= OnOpenFolderRequested;
        _vm.Backups.CollectionChanged -= OnBackupsChanged;
        _vm.PropertyChanged -= OnVmPropertyChanged;
    }
}
