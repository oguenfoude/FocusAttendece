using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using FocusPlus.Application;
using FocusPlus.Application.ViewModels;

namespace FocusPlus.Desktop.Views;

public partial class LabourRulesView : UserControl
{
    private readonly LabourRulesViewModel _vm;
    private readonly TextBlock _emptyHolidays;
    private bool _detached;

    public LabourRulesView()
    {
        AvaloniaXamlLoader.Load(this);
        _vm = new LabourRulesViewModel(App.Host, App.Messenger);
        DataContext = _vm;

        _emptyHolidays = this.FindControl<TextBlock>("EmptyHolidaysText")!;
        _vm.Holidays.CollectionChanged += OnHolidaysChanged;
        App.LanguageChanged += ApplyLanguage;
        DetachedFromVisualTree += OnDetached;

        ApplyLanguage();
        UpdateEmptyState();
    }

    private void OnHolidaysChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmptyState();

    private void UpdateEmptyState()
    {
        var arabic = App.Host.Session.IsArabic;
        _emptyHolidays.Text = arabic
            ? "لا توجد أعياد مسجلة. أضف عيداً رسمياً من النموذج أعلاه."
            : "Aucun jour férié enregistré. Ajoutez-en un depuis le formulaire ci-dessus.";
        _emptyHolidays.IsVisible = _vm.Holidays.Count == 0;
    }

    /// <summary>
    /// The delete confirmation is an in-process modal window: the view owns the destructive
    /// confirmation step, the view-model only executes the audited delete.
    /// </summary>
    private async void DeleteHoliday_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: HolidayRowVm row })
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        try
        {
            var confirm = new Button
            {
                Content = Lang.Get("DeleteHoliday"),
                IsDefault = true,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            confirm.Classes.Add("primary");

            var cancel = new Button
            {
                Content = Lang.Get("Cancel"),
                IsCancel = true,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            cancel.Classes.Add("ghost");

            var dialog = new Window
            {
                Title = Lang.Get("DeleteHoliday"),
                Width = 380,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FlowDirection = App.Direction
            };

            confirm.Click += (_, _) => dialog.Close(true);
            cancel.Click += (_, _) => dialog.Close(false);
            dialog.Opened += (_, _) => confirm.Focus();

            dialog.Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{Lang.Get("DeleteHolidayConfirm")} {row.DateText} — {row.NameFr}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { cancel, confirm }
                    }
                }
            };

            var confirmed = await dialog.ShowDialog<bool>(owner);
            if (confirmed)
            {
                _vm.DeleteHolidayCommand.Execute(row);
            }
        }
        catch (Exception ex)
        {
            App.Host.Logger.Error("Public holiday delete confirmation failed.", ex);
            App.Messenger.Notify(Lang.Get("ErrorGeneric"), UiSeverity.Error);
        }
    }

    private void ApplyLanguage()
    {
        FlowDirection = App.Direction;

        Set("PageTitle", "LabourRules");
        Set("PageSubtitle", "LabourSubtitle");
        Set("RefreshButton", "Refresh");

        Set("LegalProfileTitle", "LegalProfile");
        Set("WeeklyHoursLimitLabel", "WeeklyHoursLimit");
        Set("DailyHoursLimitLabel", "DailyHoursLimit");
        Set("OvertimeMinMultiplierLabel", "OvertimeMinMultiplier");
        Set("NightMultiplierLabel", "NightMultiplier");
        Set("HolidayMultiplierLabel", "HolidayMultiplier");
        Set("RestDayMultiplierLabel", "RestDayMultiplier");
        Set("CompensatoryRestRatioLabel", "CompensatoryRestRatio");
        Set("WeeklyRestDayLabel", "WeeklyRestDay");
        Set("AnnualLeaveDaysPerMonthLabel", "AnnualLeaveDaysPerMonth");
        Set("MaxAnnualLeaveDaysLabel", "MaxAnnualLeaveDays");
        Set("OvertimeCapPercentLabel", "OvertimeCapPercent");
        Set("MinRestBetweenShiftsHoursLabel", "MinRestBetweenShiftsHours");
        Set("NightStartLabel", "NightStart");
        Set("NightEndLabel", "NightEnd");
        Set("RawPunchRetentionMonthsLabel", "RawPunchRetentionMonths");
        Set("BiometricRetentionDaysAfterExitLabel", "BiometricRetentionDaysAfterExit");
        Set("SaveProfileButton", "SaveProfile");

        Set("ComplianceTitle", "Compliance");
        Set("ComplianceSubtitle", "ComplianceSubtitle");
        Set("AnpdpDeclarationRefLabel", "AnpdpDeclarationRef");
        Set("AnpdpDeclaredAtLabel", "AnpdpDeclaredAt");
        Set("DpoNameLabel", "DpoName");
        Set("DpoContactLabel", "DpoContact");

        Set("PublicHolidaysTitle", "PublicHolidays");
        Set("AddHolidayButton", "AddHoliday");
        Set("HolidayDateLabel", "HolidayDate");
        Set("HolidayNameArLabel", "HolidayNameAr");
        Set("HolidayNameFrLabel", "HolidayNameFr");
        Set("HolidayRecurringCheck", "RecurringYearly");
        Set("HolidayPaidCheck", "PaidHoliday");
        Set("SaveHolidayButton", "Save");
        Set("CancelHolidayButton", "Cancel");
        Set("HolidayDateColumn", "HolidayDate");
        Set("HolidayNameArColumn", "HolidayNameAr");
        Set("HolidayNameFrColumn", "HolidayNameFr");
        Set("HolidayRecurringColumn", "RecurringYearly");
        Set("HolidayPaidColumn", "PaidHoliday");
        Set("BusyLabel", "Loading");

        SetAutomationName("WeeklyHoursLimitBox", "WeeklyHoursLimit");
        SetAutomationName("DailyHoursLimitBox", "DailyHoursLimit");
        SetAutomationName("OvertimeMinMultiplierBox", "OvertimeMinMultiplier");
        SetAutomationName("NightMultiplierBox", "NightMultiplier");
        SetAutomationName("HolidayMultiplierBox", "HolidayMultiplier");
        SetAutomationName("RestDayMultiplierBox", "RestDayMultiplier");
        SetAutomationName("CompensatoryRestRatioBox", "CompensatoryRestRatio");
        SetAutomationName("WeeklyRestDayBox", "WeeklyRestDay");
        SetAutomationName("AnnualLeaveDaysPerMonthBox", "AnnualLeaveDaysPerMonth");
        SetAutomationName("MaxAnnualLeaveDaysBox", "MaxAnnualLeaveDays");
        SetAutomationName("OvertimeCapPercentBox", "OvertimeCapPercent");
        SetAutomationName("MinRestBetweenShiftsHoursBox", "MinRestBetweenShiftsHours");
        SetAutomationName("NightStartHourBox", "NightStart", "Hours");
        SetAutomationName("NightStartMinuteBox", "NightStart", "Minutes");
        SetAutomationName("NightEndHourBox", "NightEnd", "Hours");
        SetAutomationName("NightEndMinuteBox", "NightEnd", "Minutes");
        SetAutomationName("RawPunchRetentionMonthsBox", "RawPunchRetentionMonths");
        SetAutomationName("BiometricRetentionDaysAfterExitBox", "BiometricRetentionDaysAfterExit");
        SetAutomationName("AnpdpDeclarationRefBox", "AnpdpDeclarationRef");
        SetAutomationName("AnpdpDeclaredAtPicker", "AnpdpDeclaredAt");
        SetAutomationName("DpoNameBox", "DpoName");
        SetAutomationName("DpoContactBox", "DpoContact");
        SetAutomationName("HolidayDatePicker", "HolidayDate");
        SetAutomationName("HolidayNameArBox", "HolidayNameAr");
        SetAutomationName("HolidayNameFrBox", "HolidayNameFr");

        UpdateEmptyState();
    }

    private void Set(string control, string key)
    {
        if (this.FindControl<Control>(control) is not { } target)
        {
            return;
        }

        switch (target)
        {
            case TextBlock label:
                label.Text = Lang.Get(key);
                break;
            case CheckBox check:
                check.Content = Lang.Get(key);
                break;
            case Button button:
                button.Content = Lang.Get(key);
                break;
        }
    }

    private void SetAutomationName(string control, string key, string? unitKey = null)
    {
        var target = this.FindControl<Control>(control);
        if (target is null)
        {
            return;
        }

        var text = Lang.Get(key);
        if (unitKey is not null)
        {
            text = $"{text} {Lang.Get(unitKey)}";
        }

        AutomationProperties.SetName(target, text);
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        App.LanguageChanged -= ApplyLanguage;
        _vm.Holidays.CollectionChanged -= OnHolidaysChanged;
    }
}
