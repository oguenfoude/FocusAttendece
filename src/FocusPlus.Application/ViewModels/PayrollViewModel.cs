using System.Collections.ObjectModel;
using System.Globalization;
using FocusPlus.Application.Mvvm;
using FocusPlus.Application.Security;
using FocusPlus.Application.Services;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;
using FocusPlus.Domain.Payroll;

namespace FocusPlus.Application.ViewModels;

/// <summary>Read-only payroll row. Every value is pre-formatted so the view holds no arithmetic.</summary>
public sealed class PayrollLineVm
{
    public PayrollLineVm(PayrollLine model, bool arabic)
    {
        Model = model;
        var employee = model.Employee;
        Matricule = employee.Matricule;
        Employee = employee.DisplayName(arabic);
        Site = model.Site is null
            ? "—"
            : NonEmpty(arabic ? model.Site.NameAr : model.Site.NameFr);
        Department = model.Department is null
            ? "—"
            : NonEmpty(model.Department.DisplayName(arabic));

        ScheduledDays = model.ScheduledDays.ToString(CultureInfo.InvariantCulture);
        WorkedDays = model.WorkedDays.ToString(CultureInfo.InvariantCulture);
        AbsentDays = model.AbsentDays.ToString(CultureInfo.InvariantCulture);
        RestDaysWorked = model.RestDaysWorked.ToString(CultureInfo.InvariantCulture);
        RegularHours = Labels.Minutes(model.RegularMinutes);
        OvertimeHours = Labels.Minutes(model.OvertimeMinutes);
        RestDayOvertimeHours = Labels.Minutes(model.RestDayOvertimeMinutes);
        MissionHours = Labels.Minutes(model.MissionMinutes);
        LeaveHours = Labels.Minutes(model.LeaveMinutes);
        HolidayHours = Labels.Minutes(model.HolidayWorkedMinutes);
        ExitPermitHours = Labels.Minutes(model.ExitPermitMinutes);
        LateMinutes = Labels.Minutes(model.LateMinutes);
        EarlyLeaveMinutes = Labels.Minutes(model.EarlyLeaveMinutes);
        NightHours = Labels.Minutes(model.NightMinutes);
        HourlyRateText = Labels.Money(model.HourlyRate);
        MultiplierText = model.EffectiveOvertimeMultiplier.ToString("0.####", CultureInfo.InvariantCulture);
        BasePayText = Labels.Money(model.BasePay);
        OvertimePayText = Labels.Money(model.OvertimePay);
        DeductionText = Labels.Money(model.LateEarlyDeduction);
        NetPayText = Labels.Money(model.NetPay);
    }

    public PayrollLine Model { get; }
    public string Matricule { get; }
    public string Employee { get; }
    public string Site { get; }
    public string Department { get; }
    public string ScheduledDays { get; }
    public string WorkedDays { get; }
    public string AbsentDays { get; }
    public string RestDaysWorked { get; }
    public string RegularHours { get; }
    public string OvertimeHours { get; }
    public string RestDayOvertimeHours { get; }
    public string MissionHours { get; }
    public string LeaveHours { get; }
    public string HolidayHours { get; }
    public string ExitPermitHours { get; }
    public string LateMinutes { get; }
    public string EarlyLeaveMinutes { get; }
    public string NightHours { get; }
    public string HourlyRateText { get; }
    public string MultiplierText { get; }
    public string BasePayText { get; }
    public string OvertimePayText { get; }
    public string DeductionText { get; }
    public string NetPayText { get; }

    private static string NonEmpty(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
}

/// <summary>Audit finding shown in the violations card; <c>Text</c> is the ready display line.</summary>
public sealed class PayrollViolationVm
{
    public PayrollViolationVm(PayrollViolation model, string employeeName, bool arabic)
    {
        Model = model;
        EmployeeName = string.IsNullOrWhiteSpace(employeeName) ? model.EmployeeId : employeeName;
        DateText = model.Date is { } date
            ? date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
            : "—";
        Message = Localize(model.MessageKey, arabic);
        Text = $"{EmployeeName} — {DateText}: {Message}";
    }

    public PayrollViolation Model { get; }
    public string EmployeeName { get; }
    public string DateText { get; }
    public string Message { get; }
    public string Text { get; }

    /// <summary>Stable service keys are the only contract; unknown keys are shown verbatim.</summary>
    private static string Localize(string key, bool arabic) => key switch
    {
        "payroll.dailyLimit" => arabic ? "تجاوز الحد اليومي" : "Dépassement du plafond journalier",
        "payroll.weekly" => arabic ? "تجاوز الحد الأسبوعي" : "Dépassement hebdomadaire",
        "payroll.overtimeCap" => arabic ? "تجاوز سقف الساعات الإضافية" : "Dépassement du plafond d'heures supplémentaires",
        "payroll.restDayWorked" => arabic ? "عمل يوم الراحة" : "Travail le jour de repos",
        "payroll.leaveBalance" => arabic ? "رصيد العطل" : "Solde de congé",
        _ => key
    };
}

/// <summary>
/// Payroll workspace: filters, the priced sheet produced by <see cref="PayrollService"/>, its legal
/// findings and the CSV/HTML exports. It never re-computes minutes or money, the service owns them.
/// </summary>
public sealed class PayrollViewModel : ObservableObject
{
    private const string Csv = "csv";
    private const string Html = "html";

    private readonly AppHost _host;
    private readonly IUiMessenger _ui;
    private readonly PayrollService _service;
    private readonly Dictionary<string, string> _employeeNames = new(StringComparer.Ordinal);

    private PayrollSheet? _sheet;
    private DateTimeOffset _fromDate;
    private DateTimeOffset _toDate;
    private string _selectedCountryId = string.Empty;
    private string _selectedCityId = string.Empty;
    private string _selectedSiteId = string.Empty;
    private string _selectedSiteTypeId = string.Empty;
    private string _selectedDepartmentId = string.Empty;
    private string _selectedEmployeeId = string.Empty;
    private bool _isBusy;

    public PayrollViewModel(AppHost host, IUiMessenger ui)
    {
        _host = host;
        _ui = ui;
        _service = new PayrollService(host);

        var today = DateTime.Today;
        _fromDate = new DateTimeOffset(new DateTime(today.Year, today.Month, 1));
        _toDate = new DateTimeOffset(today);

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        CalculateCommand = new AsyncRelayCommand(CalculateAsync, () => !IsBusy);
        ThisMonthCommand = new RelayCommand(SelectThisMonth);
        ExportCsvCommand = new AsyncRelayCommand(ExportCsvToDefaultAsync, () => !IsBusy);
        ExportHtmlCommand = new AsyncRelayCommand(ExportHtmlToDefaultAsync, () => !IsBusy);
        ClearFiltersCommand = new RelayCommand(ClearFilters);

        // Startup stays read-only and fast: options are loaded, no payroll run is triggered.
        try
        {
            ApplyOptions(LoadOptions());
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Payroll filter options could not be loaded.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
    }

    public ObservableCollection<PayrollLineVm> Lines { get; } = [];

    public ObservableCollection<PayrollViolationVm> Violations { get; } = [];

    public ObservableCollection<NamedOption> Countries { get; } = [];

    public ObservableCollection<NamedOption> Cities { get; } = [];

    public ObservableCollection<NamedOption> Sites { get; } = [];

    public ObservableCollection<NamedOption> SiteTypes { get; } = [];

    public ObservableCollection<NamedOption> Departments { get; } = [];

    public ObservableCollection<NamedOption> Employees { get; } = [];

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand CalculateCommand { get; }

    public RelayCommand ThisMonthCommand { get; }

    public AsyncRelayCommand ExportCsvCommand { get; }

    public AsyncRelayCommand ExportHtmlCommand { get; }

    public RelayCommand ClearFiltersCommand { get; }

    public bool IsArabic => _host.Session.IsArabic;

    public bool CanChooseSite => _host.Access.IsSuperAdmin;

    public bool HasData => Lines.Count > 0;

    public bool HasViolations => Violations.Count > 0;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
            {
                return;
            }

            CalculateCommand.RaiseCanExecuteChanged();
            ExportCsvCommand.RaiseCanExecuteChanged();
            ExportHtmlCommand.RaiseCanExecuteChanged();
        }
    }

    public DateTimeOffset FromDate
    {
        get => _fromDate;
        set
        {
            var normalized = new DateTimeOffset(value.Date);
            if (!SetProperty(ref _fromDate, normalized))
            {
                return;
            }

            if (_fromDate > _toDate)
            {
                _toDate = _fromDate;
                OnPropertyChanged(nameof(ToDate));
            }

            OnPropertyChanged(nameof(PeriodText));
        }
    }

    public DateTimeOffset ToDate
    {
        get => _toDate;
        set
        {
            var normalized = new DateTimeOffset(value.Date);
            if (!SetProperty(ref _toDate, normalized))
            {
                return;
            }

            if (_toDate < _fromDate)
            {
                _fromDate = _toDate;
                OnPropertyChanged(nameof(FromDate));
            }

            OnPropertyChanged(nameof(PeriodText));
        }
    }

    public string SelectedCountryId
    {
        get => _selectedCountryId;
        set => SetProperty(ref _selectedCountryId, value ?? string.Empty);
    }

    public string SelectedCityId
    {
        get => _selectedCityId;
        set => SetProperty(ref _selectedCityId, value ?? string.Empty);
    }

    public string SelectedSiteId
    {
        get => _selectedSiteId;
        set => SetProperty(ref _selectedSiteId, value ?? string.Empty);
    }

    public string SelectedSiteTypeId
    {
        get => _selectedSiteTypeId;
        set
        {
            var normalized = value is "0" or "1" ? value : string.Empty;
            SetProperty(ref _selectedSiteTypeId, normalized);
        }
    }

    public string SelectedDepartmentId
    {
        get => _selectedDepartmentId;
        set => SetProperty(ref _selectedDepartmentId, value ?? string.Empty);
    }

    public string SelectedEmployeeId
    {
        get => _selectedEmployeeId;
        set => SetProperty(ref _selectedEmployeeId, value ?? string.Empty);
    }

    public string PeriodText =>
        $"{FromDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} → " +
        $"{ToDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}";

    public string TotalBasePayText { get; private set; } = Labels.Money(0m);

    public string TotalOvertimePayText { get; private set; } = Labels.Money(0m);

    public string TotalDeductionsText { get; private set; } = Labels.Money(0m);

    public string TotalNetPayText { get; private set; } = Labels.Money(0m);

    public string EmployeeCountText { get; private set; } = "0";

    /// <summary>Reloads only the filter options and preserves the current selections.</summary>
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var snapshot = await Task.Run(LoadOptions).ConfigureAwait(true);
            ApplyOptions(snapshot);
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Payroll filter options could not be reloaded.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Prices the selected period and fills the sheet, the audit findings and the totals.</summary>
    public async Task CalculateAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var denied = _host.Access.Ensure(Permission.ViewAttendance);
        if (!denied.Success)
        {
            _ui.Notify(Labels.Error(denied.ErrorCode, IsArabic), UiSeverity.Error);
            return;
        }

        IsBusy = true;
        try
        {
            var query = BuildQuery();
            var arabic = IsArabic;
            var (sheet, violations) = await Task.Run(
                () => (_service.Calculate(query), _service.Validate(query))).ConfigureAwait(true);

            ApplyResults(sheet, violations, arabic);

            _ui.Notify(
                sheet.Lines.Count == 0
                    ? (arabic ? "لا توجد بيانات لهذه الفترة." : "Aucune donnée pour cette période.")
                    : (arabic ? "تم إنشاء كشف الأجور." : "Feuille de paie générée."),
                sheet.Lines.Count == 0 ? UiSeverity.Info : UiSeverity.Success);
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Payroll calculation failed.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>CSV export of the last calculated sheet; never throws, mirrors access and data guards.</summary>
    public OperationResult<string> ExportCsv(string path)
    {
        var guard = _host.Access.Ensure(Permission.ExportData);
        if (!guard.Success)
        {
            return NotifyFailure(guard.ErrorCode ?? ErrorCodes.Forbidden);
        }

        var sheet = EnsureSheet();
        if (sheet is null || sheet.Lines.Count == 0)
        {
            return NotifyFailure(ErrorCodes.NotFound);
        }

        try
        {
            return OperationResult<string>.Ok(_service.ExportCsv(sheet, path, IsArabic));
        }
        catch (Exception ex)
        {
            return FailExport("Payroll CSV export failed.", ex);
        }
    }

    /// <summary>Printable bilingual report of the last calculated sheet; never throws.</summary>
    public OperationResult<string> ExportHtml(string path)
    {
        var guard = _host.Access.Ensure(Permission.ExportData);
        if (!guard.Success)
        {
            return NotifyFailure(guard.ErrorCode ?? ErrorCodes.Forbidden);
        }

        var sheet = EnsureSheet();
        if (sheet is null || sheet.Lines.Count == 0)
        {
            return NotifyFailure(ErrorCodes.NotFound);
        }

        try
        {
            return OperationResult<string>.Ok(_service.ExportHtml(sheet, path, IsArabic));
        }
        catch (Exception ex)
        {
            return FailExport("Payroll HTML export failed.", ex);
        }
    }

    private void SelectThisMonth()
    {
        var today = DateTime.Today;
        FromDate = new DateTimeOffset(new DateTime(today.Year, today.Month, 1));
        ToDate = new DateTimeOffset(today);
        _ = CalculateAsync();
    }

    private void ClearFilters()
    {
        SelectedCountryId = string.Empty;
        SelectedCityId = string.Empty;
        SelectedSiteId = string.Empty;
        SelectedSiteTypeId = string.Empty;
        SelectedDepartmentId = string.Empty;
        SelectedEmployeeId = string.Empty;
        ApplySiteScope();
    }

    private Task ExportCsvToDefaultAsync() => ExportToDefaultAsync(csv: true);

    private Task ExportHtmlToDefaultAsync() => ExportToDefaultAsync(csv: false);

    private Task ExportToDefaultAsync(bool csv)
    {
        var path = Path.Combine(
            _host.DataDirectory,
            "Exports",
            string.Create(
                CultureInfo.InvariantCulture,
                $"payroll-{FromDate:yyyyMMdd}-{ToDate:yyyyMMdd}.{(csv ? Csv : Html)}"));

        var result = csv ? ExportCsv(path) : ExportHtml(path);
        if (result.Success && result.Value is not null)
        {
            _ui.Notify(
                $"{(IsArabic ? "تم حفظ الملف" : "Fichier enregistré")}: {Path.GetFileName(result.Value)}",
                UiSeverity.Success);
        }

        return Task.CompletedTask;
    }

    private PayrollSheet? EnsureSheet()
    {
        if (_sheet is not null)
        {
            return _sheet;
        }

        try
        {
            var query = BuildQuery();
            var sheet = _service.Calculate(query);
            var violations = _service.Validate(query);
            ApplyResults(sheet, violations, IsArabic);
            return sheet;
        }
        catch (Exception ex)
        {
            _host.Logger.Error("Payroll sheet could not be calculated for export.", ex);
            _ui.Notify(Labels.Error(null, IsArabic), UiSeverity.Error);
            return null;
        }
    }

    private void ApplyResults(
        PayrollSheet sheet,
        IReadOnlyList<PayrollViolation> violations,
        bool arabic)
    {
        _sheet = sheet;

        Lines.Clear();
        foreach (var line in sheet.Lines)
        {
            Lines.Add(new PayrollLineVm(line, arabic));
        }

        Violations.Clear();
        foreach (var violation in violations)
        {
            var name = _employeeNames.TryGetValue(violation.EmployeeId, out var stored)
                ? stored
                : violation.EmployeeId;
            Violations.Add(new PayrollViolationVm(violation, name, arabic));
        }

        TotalBasePayText = Labels.Money(sheet.TotalBasePay);
        TotalOvertimePayText = Labels.Money(sheet.TotalOvertimePay);
        TotalDeductionsText = Labels.Money(sheet.TotalDeductions);
        TotalNetPayText = Labels.Money(sheet.TotalNetPay);
        EmployeeCountText = sheet.EmployeeCount.ToString(CultureInfo.InvariantCulture);

        OnPropertyChanged(
            nameof(HasData), nameof(HasViolations), nameof(PeriodText),
            nameof(TotalBasePayText), nameof(TotalOvertimePayText),
            nameof(TotalDeductionsText), nameof(TotalNetPayText), nameof(EmployeeCountText));
    }

    private PayrollQuery BuildQuery()
    {
        var siteId = NullIfEmpty(SelectedSiteId);
        var siteType = ParseSiteType(SelectedSiteTypeId);
        var country = NullIfEmpty(SelectedCountryId);
        var city = NullIfEmpty(SelectedCityId);

        if (!CanChooseSite)
        {
            // Re-derive the scope at query time: a Chef de service must never get an unscoped
            // run because the selection was cleared or no site option was available.
            ApplySiteScope();
            siteId = NullIfEmpty(SelectedSiteId) ?? "__no_site__";
            siteType = null;
            country = null;
            city = null;
        }

        return new PayrollQuery
        {
            From = FromDate.Date,
            To = ToDate.Date,
            SiteId = siteId,
            SiteType = siteType,
            CountryCode = country,
            City = city,
            DepartmentId = NullIfEmpty(SelectedDepartmentId),
            EmployeeId = NullIfEmpty(SelectedEmployeeId)
        };
    }

    private OptionsSnapshot LoadOptions()
    {
        var sites = _host.Sites.GetAll()
            .OrderBy(site => site.NameAr, StringComparer.OrdinalIgnoreCase)
            .ThenBy(site => site.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var departments = _host.Organization.GetDepartments()
            .OrderBy(department => department.NameFr, StringComparer.OrdinalIgnoreCase)
            .ThenBy(department => department.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var employees = _host.EmployeeRepo.GetAll()
            .OrderBy(employee => employee.DisplayNameFr, StringComparer.OrdinalIgnoreCase)
            .ThenBy(employee => employee.Matricule, StringComparer.Ordinal)
            .ToList();

        return new OptionsSnapshot(sites, departments, employees);
    }

    private void ApplyOptions(OptionsSnapshot snapshot)
    {
        var arabic = IsArabic;

        var countries = snapshot.Sites
            .Select(site => site.CountryCode?.Trim())
            .Where(code => !string.IsNullOrEmpty(code))
            .Select(code => code!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(code => code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cities = snapshot.Sites
            .Select(site => site.City?.Trim())
            .Where(city => !string.IsNullOrEmpty(city))
            .Select(city => city!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(city => city, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var countryId = SelectedCountryId;
        var cityId = SelectedCityId;
        var siteId = SelectedSiteId;
        var departmentId = SelectedDepartmentId;
        var employeeId = SelectedEmployeeId;

        Countries.Clear();
        Countries.Add(new NamedOption(string.Empty, arabic ? "كل الدول" : "Tous les pays"));
        foreach (var code in countries)
        {
            Countries.Add(new NamedOption(code, code));
        }

        Cities.Clear();
        Cities.Add(new NamedOption(string.Empty, arabic ? "كل المدن" : "Toutes les villes"));
        foreach (var city in cities)
        {
            Cities.Add(new NamedOption(city, city));
        }

        Sites.Clear();
        Sites.Add(new NamedOption(string.Empty, arabic ? "كل المواقع" : "Tous les sites"));
        foreach (var site in snapshot.Sites)
        {
            Sites.Add(new NamedOption(site.Id, SiteName(site, arabic)));
        }

        SiteTypes.Clear();
        SiteTypes.Add(new NamedOption(string.Empty, arabic ? "كل الأنواع" : "Tous les types"));
        SiteTypes.Add(new NamedOption("0", arabic ? "موقع رئيسي" : "Site principal"));
        SiteTypes.Add(new NamedOption("1", arabic ? "فرع" : "Antenne"));

        Departments.Clear();
        Departments.Add(new NamedOption(string.Empty, arabic ? "كل المصالح" : "Tous les services"));
        foreach (var department in snapshot.Departments)
        {
            Departments.Add(new NamedOption(department.Id, department.DisplayName(arabic)));
        }

        Employees.Clear();
        _employeeNames.Clear();
        Employees.Add(new NamedOption(string.Empty, arabic ? "كل الموظفين" : "Tous les employés"));
        foreach (var employee in snapshot.Employees)
        {
            var name = employee.DisplayName(arabic);
            _employeeNames[employee.Id] = name;
            Employees.Add(new NamedOption(employee.Id, $"{employee.Matricule} — {name}"));
        }

        SelectedCountryId = Countries.Any(option => option.Id == countryId) ? countryId : string.Empty;
        SelectedCityId = Cities.Any(option => option.Id == cityId) ? cityId : string.Empty;
        SelectedSiteId = Sites.Any(option => option.Id == siteId) ? siteId : string.Empty;
        SelectedDepartmentId = Departments.Any(option => option.Id == departmentId) ? departmentId : string.Empty;
        SelectedEmployeeId = Employees.Any(option => option.Id == employeeId) ? employeeId : string.Empty;

        ApplySiteScope();
    }

    /// <summary>
    /// Operators are scoped to the single main site; administrators keep the free selector.
    /// Without a main site the first active site is used, and an empty list stays unselected.
    /// </summary>
    private void ApplySiteScope()
    {
        if (CanChooseSite)
        {
            return;
        }

        var sites = _host.Sites.GetAll();
        var main = sites.FirstOrDefault(site => site.SiteType == SiteType.MainSite);
        var fallback = main ?? (sites.Count > 0 ? sites[0] : null);
        SelectedSiteId = fallback?.Id ?? string.Empty;
    }

    private OperationResult<string> NotifyFailure(string errorCode, string? detail = null)
    {
        _ui.Notify(Labels.Error(errorCode, IsArabic, detail), UiSeverity.Error);
        return OperationResult<string>.Fail(errorCode, detail);
    }

    private OperationResult<string> FailExport(string logMessage, Exception ex)
    {
        _host.Logger.Error(logMessage, ex);
        return NotifyFailure(ErrorCodes.ValidationFailed, ex.Message);
    }

    private static SiteType? ParseSiteType(string id) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
        && value is 0 or 1
            ? (SiteType)value
            : null;

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string SiteName(Site site, bool arabic)
    {
        var name = arabic ? site.NameAr : site.NameFr;
        return string.IsNullOrWhiteSpace(name) ? site.Code : name;
    }

    private sealed record OptionsSnapshot(
        IReadOnlyList<Site> Sites,
        IReadOnlyList<Department> Departments,
        IReadOnlyList<Employee> Employees);
}
