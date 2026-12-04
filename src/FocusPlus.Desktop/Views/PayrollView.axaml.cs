using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

/// <summary>
/// Payroll workspace. The view only picks files and forwards paths; the view-model owns pricing,
/// guards and every localized message so the page stays testable without Avalonia.
/// </summary>
public partial class PayrollView : UserControl
{
    private readonly PayrollViewModel _vm;
    private readonly Button _exportCsv;
    private readonly Button _exportReport;
    private bool _exporting;
    private bool _detached;

    public PayrollView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new PayrollViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _exportCsv = this.FindControl<Button>("ExportCsvButton")!;
        _exportReport = this.FindControl<Button>("ExportReportButton")!;

        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;

        ApplyLanguage();
    }

    private async void ExportCsv_Click(object? sender, RoutedEventArgs e) => await ExportAsync(csv: true);

    private async void ExportHtml_Click(object? sender, RoutedEventArgs e) => await ExportAsync(csv: false);

    private async Task ExportAsync(bool csv)
    {
        if (_exporting || _vm.IsBusy)
        {
            return;
        }

        _exporting = true;
        _exportCsv.IsEnabled = false;
        _exportReport.IsEnabled = false;
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.StorageProvider is null)
            {
                App.Messenger.Notify(Lang.Get("ExportFailed"), UiSeverity.Error);
                return;
            }

            var extension = csv ? "csv" : "html";
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Lang.Get(csv ? "ExportCsv" : "ExportReport"),
                SuggestedFileName = string.Create(
                    CultureInfo.InvariantCulture,
                    $"payroll-{_vm.FromDate:yyyyMMdd}-{_vm.ToDate:yyyyMMdd}.{extension}"),
                DefaultExtension = extension,
                ShowOverwritePrompt = true,
                FileTypeChoices = new[]
                {
                    new FilePickerFileType(csv ? "CSV" : "HTML")
                    {
                        Patterns = new[] { $"*.{extension}" }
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
                App.Messenger.Notify(Lang.Get("ExportFailed"), UiSeverity.Error);
                return;
            }

            var result = csv ? _vm.ExportCsv(path) : _vm.ExportHtml(path);
            if (!result.Success || result.Value is null)
            {
                // The view-model already surfaced the localized reason (forbidden, no data, IO).
                return;
            }

            App.Messenger.Notify(
                $"{Lang.Get("ExportSaved")}: {Path.GetFileName(result.Value)}",
                UiSeverity.Success);
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Payroll export failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorExport"), UiSeverity.Error);
        }
        finally
        {
            _exporting = false;
            _exportCsv.IsEnabled = !_vm.IsBusy;
            _exportReport.IsEnabled = !_vm.IsBusy;
        }
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;

        Set("PayrollTitle", "Payroll");
        Set("PayrollSubtitleText", "PayrollSubtitle");
        Set("ThisMonthButton", "ThisMonth");
        Set("CalculateButton", "Calculate");
        Set("ExportCsvButton", "ExportCsv");
        Set("ExportReportButton", "ExportReport");
        Set("ClearFiltersButton", "ClearFilters");

        Set("CountryLabel", "Country");
        Set("CityLabel", "City");
        Set("SiteLabel", "Site");
        Set("SiteTypeLabel", "SiteType");
        Set("DepartmentLabel", "ServiceName");
        Set("EmployeeLabel", "Employee");
        Set("FromLabel", "From");
        Set("ToLabel", "To");

        Set("KpiEmployeeCountLabel", "PayrollEmployeeCount");
        Set("KpiTotalNetLabel", "TotalNet");
        Set("KpiOvertimeLabel", "OvertimePay");
        Set("KpiDeductionsLabel", "Deductions");

        Set("ColMatricule", "Matricule");
        Set("ColEmployee", "Employee");
        Set("ColSite", "Site");
        Set("ColDepartment", "ServiceName");
        Set("ColScheduledDays", "ScheduledDays");
        Set("ColWorkedDays", "WorkedDays");
        Set("ColAbsentDays", "AbsenceDays");
        Set("ColRegularHours", "RegularHours");
        Set("ColOvertimeHours", "OvertimeMinutes");
        Set("ColMissionHours", "MissionHours");
        Set("ColLeaveHours", "LeaveHours");
        Set("ColHolidayHours", "HolidayHours");
        Set("ColExitPermitHours", "ExitPermitHours");
        Set("ColLateMinutes", "LateMinutes");
        Set("ColEarlyMinutes", "EarlyMinutes");
        Set("ColBasePay", "BasePay");
        Set("ColOvertimePay", "OvertimePay");
        Set("ColDeduction", "Deductions");
        Set("ColNetPay", "NetPay");

        Set("ViolationsTitle", "LegalViolations");
        Set("EmptyStateText", "NoPayrollData");

        SetPlaceholder("SiteFilter", "AllSites");
        SetPlaceholder("DepartmentFilter", "AllServices");
        SetPlaceholder("EmployeeFilter", "AllEmployees");

        var calculate = this.FindControl<Button>("CalculateButton");
        if (calculate is not null)
        {
            AutomationProperties.SetHelpText(calculate, Lang.Get("PayrollGenerated"));
        }

        SetAutomationName("CountryFilter", "Country");
        SetAutomationName("CityFilter", "City");
        SetAutomationName("SiteFilter", "Site");
        SetAutomationName("SiteTypeFilter", "SiteType");
        SetAutomationName("DepartmentFilter", "ServiceName");
        SetAutomationName("EmployeeFilter", "Employee");
        SetAutomationName("FromPicker", "From");
        SetAutomationName("ToPicker", "To");
    }

    private void Set(string control, string key)
    {
        switch (this.FindControl<Control>(control))
        {
            case TextBlock text:
                text.Text = Lang.Get(key);
                break;
            case Button button:
                button.Content = Lang.Get(key);
                break;
        }
    }

    private void SetPlaceholder(string control, string key)
    {
        var combo = this.FindControl<ComboBox>(control);
        if (combo is not null)
        {
            combo.PlaceholderText = Lang.Get(key);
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
        App.LanguageChanged -= ApplyLanguage;
    }
}
