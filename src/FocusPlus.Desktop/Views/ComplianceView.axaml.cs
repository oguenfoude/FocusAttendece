using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

public partial class ComplianceView : UserControl
{
    private readonly ComplianceViewModel _vm;
    private readonly Button _exportButton;
    private bool _exporting;
    private bool _detached;

    public ComplianceView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new ComplianceViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _exportButton = this.FindControl<Button>("ExportRegisterButton")!;

        _vm.ExportRequested += OnExportRequested;
        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;

        ApplyLanguage();
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            await _vm.RefreshAsync();
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Compliance workspace load failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorLoad"), UiSeverity.Error);
        }
    }

    private async void OnExportRequested() => await ExportRegisterAsync();

    private async Task ExportRegisterAsync()
    {
        if (_exporting || _vm.IsBusy)
        {
            return;
        }

        _exporting = true;
        _exportButton.IsEnabled = false;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            {
                App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
                return;
            }

            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Lang.Get("ExportRegister"),
                SuggestedFileName = string.Create(
                    CultureInfo.InvariantCulture,
                    $"anpdp-register-{DateTime.Today:yyyyMMdd}.csv"),
                DefaultExtension = "csv",
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("CSV")
                    {
                        Patterns = new[] { "*.csv" }
                    }
                }
            });

            if (file is null)
            {
                App.Messenger.Notify(Lang.Get("ExportCancelled"), UiSeverity.Info);
                return;
            }

            var path = file.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
            {
                App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
                return;
            }

            var result = _vm.TryExportRegister(path);
            if (!result.Success || string.IsNullOrWhiteSpace(result.Value))
            {
                App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
                return;
            }

            App.Messenger.Notify(
                $"{Lang.Get("RegisterExported")} {Path.GetFileName(result.Value)}",
                UiSeverity.Success);
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Compliance register export failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
        }
        finally
        {
            _exporting = false;
            _exportButton.IsEnabled = _vm.ExportRegisterCommand.CanExecute(null);
        }
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;

        Set("ComplianceTitle", "Compliance");
        Set("ComplianceSubtitle", "ComplianceSubtitle");
        Set("RefreshButton", "Refresh");
        Set("ExportRegisterButton", "ExportRegister");

        Set("DeclarationStatusTitle", "DeclarationStatus");
        Set("DeclarationRefLabel", "DeclarationRef");
        Set("DeclarationDateLabel", "AnpdpDeclaredAt");
        Set("DpoNameLabel", "DpoName");
        Set("DpoContactLabel", "DpoContact");
        Set("ControllerLabel", "Controller");

        Set("PurposesTitle", "Purposes");
        Set("DataCategoriesTitle", "DataCategories");
        Set("RetentionTitle", "Retention");
        Set("RightsTitle", "DataSubjectRights");
        Set("LegalBasisTitle", "LegalBasis");
        Set("SecurityMeasuresTitle", "SecurityMeasures");
        Set("RecordsTitle", "Records");

        Set("KpiEmployeesLabel", "EmployeesCount");
        Set("KpiPunchesLabel", "Punches");
        Set("KpiDevicesLabel", "DevicesCount");
        Set("KpiAdjustmentsLabel", "AdjustmentsCount");
        Set("KpiBiometricsLabel", "BiometricTemplates");
        Set("KpiOldestLabel", "OldestRecord");
        Set("KpiRetentionDueLabel", "RetentionDue");
        Set("ErrorTitle", "ErrorLoad");
        Set("ErrorRetryButton", "Retry");
        Set("LoadingText", "Loading");

        // No Lang key exists for the archived-employee count on the register.
        var archived = this.FindControl<TextBlock>("KpiArchivedLabel");
        if (archived is not null)
        {
            archived.Text = App.IsArabic ? "الموظفون المؤرشفون" : "Employés archivés";
        }

        SetAutomationName("RefreshButton", "Refresh");
        SetAutomationName("ExportRegisterButton", "ExportRegister");
        SetAutomationName("DeclaredBadge", "Declared");
        SetAutomationName("NotDeclaredBadge", "NotDeclared");
    }

    private void Set(string control, string key)
    {
        var target = this.FindControl<Control>(control);
        switch (target)
        {
            case TextBlock text:
                text.Text = Lang.Get(key);
                break;
            case Button button:
                button.Content = Lang.Get(key);
                break;
        }
    }

    private void SetAutomationName(string control, string key)
    {
        var target = this.FindControl<Control>(control);
        if (target is not null)
        {
            AutomationProperties.SetName(target, Lang.Get(key));
        }
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        _vm.ExportRequested -= OnExportRequested;
        App.LanguageChanged -= ApplyLanguage;
    }
}
