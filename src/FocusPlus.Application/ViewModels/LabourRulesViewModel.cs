using System.Collections.ObjectModel;
using System.Globalization;
using FocusPlus.Application.Mvvm;
using FocusPlus.Application.Security;
using FocusPlus.Application.Services;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Application.ViewModels;

/// <summary>One public holiday row, projected for the bilingual read-only list.</summary>
public sealed class HolidayRowVm
{
    public HolidayRowVm(PublicHoliday model, bool arabic)
    {
        Model = model;
        DateText = model.IsRecurringYearly
            ? model.HolidayDate.ToString("dd/MM", CultureInfo.InvariantCulture)
            : model.HolidayDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        NameAr = model.NameAr;
        NameFr = model.NameFr;
        IsRecurringYearly = model.IsRecurringYearly;
        IsPaid = model.IsPaid;
        RecurringText = model.IsRecurringYearly ? "✓" : "—";
        PaidText = model.IsPaid ? "✓" : "—";
        EditLabel = arabic ? "تعديل" : "Modifier";
        DeleteLabel = arabic ? "حذف" : "Supprimer";
    }

    public PublicHoliday Model { get; }

    public string Id => Model.Id;

    public string DateText { get; }

    public string NameAr { get; }

    public string NameFr { get; }

    public bool IsRecurringYearly { get; }

    public bool IsPaid { get; }

    public string RecurringText { get; }

    public string PaidText { get; }

    public string EditLabel { get; }

    public string DeleteLabel { get; }
}

/// <summary>
/// Legal working-time baseline, ANPDP declaration data and the public holiday register.
/// The page is only reachable for administrators; every mutation is gated by
/// <see cref="Permission.ManageRules"/> as the second line of defence.
/// </summary>
public sealed class LabourRulesViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly IUiMessenger _ui;
    private readonly ComplianceService _service;

    private bool _isBusy;
    private LegalProfile _profile = new();

    private decimal _weeklyHoursLimit;
    private decimal _dailyHoursLimit;
    private decimal _overtimeMinMultiplier;
    private decimal _nightMultiplier;
    private decimal _holidayMultiplier;
    private decimal _restDayMultiplier;
    private decimal _compensatoryRestRatio;
    private int _selectedRestDayIndex;
    private decimal _annualLeaveDaysPerMonth;
    private decimal _maxAnnualLeaveDays;
    private decimal _overtimeCapPercent;
    private decimal _minRestBetweenShiftsHours;
    private decimal _rawPunchRetentionMonths;
    private decimal _biometricRetentionDaysAfterExit;
    private int _nightStartHour;
    private int _nightStartMinute;
    private int _nightEndHour;
    private int _nightEndMinute;

    private string _anpdpDeclarationRef = string.Empty;
    private string _dpoName = string.Empty;
    private string _dpoContact = string.Empty;
    private DateTimeOffset? _anpdpDeclaredAt;

    private DateTimeOffset? _holidayDate = new(DateTime.Today);
    private string _holidayNameAr = string.Empty;
    private string _holidayNameFr = string.Empty;
    private bool _holidayRecurring = true;
    private bool _holidayPaid = true;
    private bool _isHolidayEditing;
    private string? _editingHolidayId;

    public LabourRulesViewModel(AppHost host, IUiMessenger ui)
    {
        _host = host;
        _ui = ui;
        _service = new ComplianceService(host);

        WeekDayNames = Enumerable.Range(0, 7)
            .Select(index => Labels.Day((DayOfWeek)index, host.Session.IsArabic))
            .ToArray();

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        SaveProfileCommand = new AsyncRelayCommand(SaveProfileAsync);
        NewHolidayCommand = new RelayCommand(NewHoliday);
        EditHolidayCommand = new RelayCommand<HolidayRowVm>(EditHoliday);
        SaveHolidayCommand = new AsyncRelayCommand(SaveHolidayAsync);
        DeleteHolidayCommand = new RelayCommand<HolidayRowVm>(DeleteHoliday, _ => !IsBusy);
        CancelHolidayCommand = new RelayCommand(NewHoliday);

        TryLoad();
    }

    public ObservableCollection<HolidayRowVm> Holidays { get; } = [];

    public IReadOnlyList<string> WeekDayNames { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand SaveProfileCommand { get; }
    public RelayCommand NewHolidayCommand { get; }
    public RelayCommand<HolidayRowVm> EditHolidayCommand { get; }
    public AsyncRelayCommand SaveHolidayCommand { get; }
    public RelayCommand<HolidayRowVm> DeleteHolidayCommand { get; }
    public RelayCommand CancelHolidayCommand { get; }

    public bool IsArabic => _host.Session.IsArabic;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseAllCommandStates();
            }
        }
    }

    /// <summary>Stored legal profile last loaded from the database.</summary>
    public LegalProfile Profile
    {
        get => _profile;
        private set => SetProperty(ref _profile, value);
    }

    public decimal WeeklyHoursLimit
    {
        get => _weeklyHoursLimit;
        set => SetProperty(ref _weeklyHoursLimit, value);
    }

    public decimal DailyHoursLimit
    {
        get => _dailyHoursLimit;
        set => SetProperty(ref _dailyHoursLimit, value);
    }

    public decimal OvertimeMinMultiplier
    {
        get => _overtimeMinMultiplier;
        set => SetProperty(ref _overtimeMinMultiplier, value);
    }

    public decimal NightMultiplier
    {
        get => _nightMultiplier;
        set => SetProperty(ref _nightMultiplier, value);
    }

    public decimal HolidayMultiplier
    {
        get => _holidayMultiplier;
        set => SetProperty(ref _holidayMultiplier, value);
    }

    public decimal RestDayMultiplier
    {
        get => _restDayMultiplier;
        set => SetProperty(ref _restDayMultiplier, value);
    }

    public decimal CompensatoryRestRatio
    {
        get => _compensatoryRestRatio;
        set => SetProperty(ref _compensatoryRestRatio, value);
    }

    public decimal AnnualLeaveDaysPerMonth
    {
        get => _annualLeaveDaysPerMonth;
        set => SetProperty(ref _annualLeaveDaysPerMonth, value);
    }

    public decimal MaxAnnualLeaveDays
    {
        get => _maxAnnualLeaveDays;
        set => SetProperty(ref _maxAnnualLeaveDays, value);
    }

    public decimal OvertimeCapPercent
    {
        get => _overtimeCapPercent;
        set => SetProperty(ref _overtimeCapPercent, value);
    }

    public decimal MinRestBetweenShiftsHours
    {
        get => _minRestBetweenShiftsHours;
        set => SetProperty(ref _minRestBetweenShiftsHours, value);
    }

    public decimal RawPunchRetentionMonths
    {
        get => _rawPunchRetentionMonths;
        set => SetProperty(ref _rawPunchRetentionMonths, value);
    }

    public decimal BiometricRetentionDaysAfterExit
    {
        get => _biometricRetentionDaysAfterExit;
        set => SetProperty(ref _biometricRetentionDaysAfterExit, value);
    }

    public int NightStartHour
    {
        get => _nightStartHour;
        set => SetProperty(ref _nightStartHour, value);
    }

    public int NightStartMinute
    {
        get => _nightStartMinute;
        set => SetProperty(ref _nightStartMinute, value);
    }

    public int NightEndHour
    {
        get => _nightEndHour;
        set => SetProperty(ref _nightEndHour, value);
    }

    public int NightEndMinute
    {
        get => _nightEndMinute;
        set => SetProperty(ref _nightEndMinute, value);
    }

    public int SelectedRestDayIndex
    {
        get => _selectedRestDayIndex;
        set
        {
            if (SetProperty(ref _selectedRestDayIndex, Math.Clamp(value, 0, 6)))
            {
                OnPropertyChanged(nameof(WeeklyRestDayName));
            }
        }
    }

    public string WeeklyRestDayName => WeekDayNames.Count == 0
        ? string.Empty
        : WeekDayNames[Math.Clamp(SelectedRestDayIndex, 0, WeekDayNames.Count - 1)];

    public string AnpdpDeclarationRef
    {
        get => _anpdpDeclarationRef;
        set => SetProperty(ref _anpdpDeclarationRef, value);
    }

    public string DpoName
    {
        get => _dpoName;
        set => SetProperty(ref _dpoName, value);
    }

    public string DpoContact
    {
        get => _dpoContact;
        set => SetProperty(ref _dpoContact, value);
    }

    public DateTimeOffset? AnpdpDeclaredAt
    {
        get => _anpdpDeclaredAt;
        set => SetProperty(ref _anpdpDeclaredAt, value);
    }

    public DateTimeOffset? HolidayDate
    {
        get => _holidayDate;
        set => SetProperty(ref _holidayDate, value);
    }

    public string HolidayNameAr
    {
        get => _holidayNameAr;
        set => SetProperty(ref _holidayNameAr, value);
    }

    public string HolidayNameFr
    {
        get => _holidayNameFr;
        set => SetProperty(ref _holidayNameFr, value);
    }

    public bool HolidayRecurring
    {
        get => _holidayRecurring;
        set => SetProperty(ref _holidayRecurring, value);
    }

    public bool HolidayPaid
    {
        get => _holidayPaid;
        set => SetProperty(ref _holidayPaid, value);
    }

    public bool IsHolidayEditing
    {
        get => _isHolidayEditing;
        private set => SetProperty(ref _isHolidayEditing, value);
    }

    public string? EditingHolidayId
    {
        get => _editingHolidayId;
        private set => SetProperty(ref _editingHolidayId, value);
    }

    /// <summary>Invariant summary: no locale digits, safe inside RTL layouts.</summary>
    public string ProfileSummary => string.Format(
        CultureInfo.InvariantCulture,
        "{0:0.##} h / {1:0.##} h — OT ≥ {2:0.##}×",
        WeeklyHoursLimit,
        DailyHoursLimit,
        OvertimeMinMultiplier);

    public string HolidaySummary => IsArabic
        ? $"{Holidays.Count} عيد رسمي"
        : $"{Holidays.Count} jours fériés";

    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            LoadProfile();
            LoadHolidays();
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Labour rules refresh failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void TryLoad()
    {
        try
        {
            LoadProfile();
            LoadHolidays();
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Labour rules load failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
    }

    private void LoadProfile()
    {
        Profile = _service.GetProfile();
        ApplyProfile(Profile);
        OnPropertyChanged(nameof(ProfileSummary));
    }

    private void ApplyProfile(LegalProfile profile)
    {
        WeeklyHoursLimit = (decimal)profile.WeeklyHoursLimit;
        DailyHoursLimit = (decimal)profile.DailyHoursLimit;
        OvertimeMinMultiplier = (decimal)profile.OvertimeMinMultiplier;
        NightMultiplier = (decimal)profile.NightMultiplier;
        HolidayMultiplier = (decimal)profile.HolidayMultiplier;
        RestDayMultiplier = (decimal)profile.RestDayMultiplier;
        CompensatoryRestRatio = (decimal)profile.CompensatoryRestRatio;
        AnnualLeaveDaysPerMonth = (decimal)profile.AnnualLeaveDaysPerMonth;
        MaxAnnualLeaveDays = (decimal)profile.MaxAnnualLeaveDays;
        OvertimeCapPercent = (decimal)profile.OvertimeCapPercent;
        MinRestBetweenShiftsHours = (decimal)profile.MinRestBetweenShiftsHours;
        RawPunchRetentionMonths = (decimal)profile.RawPunchRetentionMonths;
        BiometricRetentionDaysAfterExit = (decimal)profile.BiometricRetentionDaysAfterExit;

        SelectedRestDayIndex = Math.Clamp(profile.WeeklyRestDay, 0, 6);

        var start = Math.Clamp(profile.NightStartMin, 0, 1439);
        NightStartHour = start / 60;
        NightStartMinute = start % 60;

        var end = Math.Clamp(profile.NightEndMin, 0, 1439);
        NightEndHour = end / 60;
        NightEndMinute = end % 60;

        AnpdpDeclarationRef = profile.AnpdpDeclarationRef ?? string.Empty;
        DpoName = profile.DpoName ?? string.Empty;
        DpoContact = profile.DpoContact ?? string.Empty;
        AnpdpDeclaredAt = profile.AnpdpDeclaredAtUtc is { } declared
            ? new DateTimeOffset(DateTime.SpecifyKind(declared.Date, DateTimeKind.Utc))
            : null;
    }

    private void LoadHolidays()
    {
        Holidays.Clear();
        foreach (var holiday in _service.GetHolidays())
        {
            Holidays.Add(new HolidayRowVm(holiday, IsArabic));
        }

        OnPropertyChanged(nameof(HolidaySummary));
    }

    private async Task SaveProfileAsync()
    {
        var denied = _host.Access.Ensure(Permission.ManageRules);
        if (!denied.Success)
        {
            _ui.Notify(Labels.Error(denied.ErrorCode, IsArabic), UiSeverity.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var current = Profile;
            var profile = new LegalProfile
            {
                Id = current.Id,
                CountryCode = current.CountryCode,
                WeeklyHoursLimit = (double)WeeklyHoursLimit,
                DailyHoursLimit = (double)DailyHoursLimit,
                OvertimeMinMultiplier = (double)OvertimeMinMultiplier,
                NightMultiplier = (double)NightMultiplier,
                HolidayMultiplier = (double)HolidayMultiplier,
                RestDayMultiplier = (double)RestDayMultiplier,
                CompensatoryRestRatio = (double)CompensatoryRestRatio,
                WeeklyRestDay = SelectedRestDayIndex,
                AnnualLeaveDaysPerMonth = (double)AnnualLeaveDaysPerMonth,
                MaxAnnualLeaveDays = (double)MaxAnnualLeaveDays,
                OvertimeCapPercent = (double)OvertimeCapPercent,
                MinRestBetweenShiftsHours = (double)MinRestBetweenShiftsHours,
                NightStartMin = NightStartHour * 60 + NightStartMinute,
                NightEndMin = NightEndHour * 60 + NightEndMinute,
                RawPunchRetentionMonths = (int)Math.Round(RawPunchRetentionMonths, MidpointRounding.AwayFromZero),
                BiometricRetentionDaysAfterExit = (int)Math.Round(BiometricRetentionDaysAfterExit, MidpointRounding.AwayFromZero),
                AnpdpDeclarationRef = NullIfBlank(AnpdpDeclarationRef),
                // Declaration dates are calendar dates: keep the picked day whatever the local offset.
                AnpdpDeclaredAtUtc = AnpdpDeclaredAt is { } declared
                    ? DateTime.SpecifyKind(declared.Date, DateTimeKind.Utc)
                    : null,
                DpoName = NullIfBlank(DpoName),
                DpoContact = NullIfBlank(DpoContact),
                UpdatedAtUtc = current.UpdatedAtUtc,
                UpdatedBy = current.UpdatedBy
            };

            var result = _service.SaveProfile(profile, _host.Session.Actor);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return;
            }

            // Re-read the stored row so the form shows exactly what the repository accepted.
            LoadProfile();
            _ui.Notify(IsArabic ? "تم حفظ الملف القانوني." : "Profil légal enregistré.", UiSeverity.Success);
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Legal profile save failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveHolidayAsync()
    {
        var denied = _host.Access.Ensure(Permission.ManageRules);
        if (!denied.Success)
        {
            _ui.Notify(Labels.Error(denied.ErrorCode, IsArabic), UiSeverity.Warning);
            return;
        }

        if (HolidayDate is null
            || string.IsNullOrWhiteSpace(HolidayNameAr)
            || string.IsNullOrWhiteSpace(HolidayNameFr))
        {
            _ui.Notify(Labels.Error(ErrorCodes.Required, IsArabic), UiSeverity.Error);
            return;
        }

        IsBusy = true;
        try
        {
            var existing = EditingHolidayId is { } id
                ? Holidays.FirstOrDefault(row => string.Equals(row.Id, id, StringComparison.Ordinal))?.Model
                : null;

            var holiday = new PublicHoliday
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                CountryCode = existing?.CountryCode ?? Profile.CountryCode,
                NameAr = HolidayNameAr.Trim(),
                NameFr = HolidayNameFr.Trim(),
                HolidayDate = HolidayDate.Value.Date,
                IsRecurringYearly = HolidayRecurring,
                IsPaid = HolidayPaid,
                CreatedAtUtc = existing?.CreatedAtUtc ?? DateTime.UtcNow
            };

            var result = _service.SaveHoliday(holiday, _host.Session.Actor);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return;
            }

            NewHoliday();
            LoadHolidays();
            _ui.Notify(IsArabic ? "تم حفظ العيد." : "Jour férié enregistré.", UiSeverity.Success);
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Public holiday save failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void DeleteHoliday(HolidayRowVm? row)
    {
        if (row is null)
        {
            return;
        }

        var denied = _host.Access.Ensure(Permission.ManageRules);
        if (!denied.Success)
        {
            _ui.Notify(Labels.Error(denied.ErrorCode, IsArabic), UiSeverity.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            var result = _service.DeleteHoliday(row.Id, _host.Session.Actor);
            if (!result.Success)
            {
                _ui.Notify(Labels.Error(result.ErrorCode, IsArabic, result.Detail), UiSeverity.Error);
                return;
            }

            if (string.Equals(EditingHolidayId, row.Id, StringComparison.Ordinal))
            {
                NewHoliday();
            }

            LoadHolidays();
            _ui.Notify(IsArabic ? "تم حذف العيد." : "Jour férié supprimé.", UiSeverity.Success);
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Public holiday delete failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void NewHoliday()
    {
        HolidayDate = new DateTimeOffset(DateTime.Today);
        HolidayNameAr = string.Empty;
        HolidayNameFr = string.Empty;
        HolidayRecurring = true;
        HolidayPaid = true;
        IsHolidayEditing = false;
        EditingHolidayId = null;
    }

    private void EditHoliday(HolidayRowVm? row)
    {
        if (row is null)
        {
            return;
        }

        HolidayDate = new DateTimeOffset(row.Model.HolidayDate.Date);
        HolidayNameAr = row.NameAr;
        HolidayNameFr = row.NameFr;
        HolidayRecurring = row.IsRecurringYearly;
        HolidayPaid = row.IsPaid;
        EditingHolidayId = row.Id;
        IsHolidayEditing = true;
    }

    private void RaiseAllCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        SaveProfileCommand.RaiseCanExecuteChanged();
        SaveHolidayCommand.RaiseCanExecuteChanged();
        DeleteHolidayCommand.RaiseCanExecuteChanged();
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
