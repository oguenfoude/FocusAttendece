using System.Globalization;
using System.Text;
using Dapper;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Application.Services;

/// <summary>Annual leave ledger for one employee at a given date.</summary>
public sealed record LeaveBalance(
    int MonthsWorked,
    double AccruedDays,
    double TakenDays,
    double BalanceDays,
    double CapDays);

/// <summary>Point-in-time compliance register: counts, retention exposure and ANPDP declaration data.</summary>
public sealed record ComplianceSnapshot(
    int Employees,
    int ArchivedEmployees,
    int Punches,
    int Devices,
    int Adjustments,
    int BiometricTemplates,
    DateTime? OldestPunchUtc,
    int PunchesBeyondRetention,
    bool AnpdpDeclared,
    string? AnpdpDeclarationRef,
    DateTime? AnpdpDeclaredAtUtc,
    string? DpoName,
    string? DpoContact,
    string CountryCode,
    string ControllerName);

/// <summary>
/// Configuration and reporting for the legal profile, public holidays and the ANPDP register.
/// Constructed by the composition root / caller; it is not registered as a singleton.
/// </summary>
public sealed class ComplianceService(AppHost host)
{
    public LegalProfile GetProfile() => host.LegalProfiles.Get();

    public OperationResult SaveProfile(LegalProfile profile, string actor)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (!IsValid(profile, out var field))
        {
            return OperationResult.Fail(ErrorCodes.InvalidRange, field);
        }

        profile.Id = LegalProfile.DefaultId;
        profile.UpdatedAtUtc = DateTime.UtcNow;
        profile.UpdatedBy = actor;
        host.LegalProfiles.Upsert(profile);
        host.Audit.Add(Log("legal.profile.updated", actor, "LegalProfile", profile.Id, profile.CountryCode));
        return OperationResult.Ok();
    }

    public IReadOnlyList<PublicHoliday> GetHolidays(string? countryCode = null)
    {
        var code = string.IsNullOrWhiteSpace(countryCode)
            ? host.LegalProfiles.Get().CountryCode
            : countryCode.Trim().ToUpperInvariant();
        return host.Holidays.GetAll(code);
    }

    public OperationResult SaveHoliday(PublicHoliday holiday, string actor)
    {
        ArgumentNullException.ThrowIfNull(holiday);

        if (string.IsNullOrWhiteSpace(holiday.NameAr)
            || string.IsNullOrWhiteSpace(holiday.NameFr)
            || holiday.HolidayDate == default)
        {
            return OperationResult.Fail(ErrorCodes.Required);
        }

        holiday.CountryCode = string.IsNullOrWhiteSpace(holiday.CountryCode)
            ? host.LegalProfiles.Get().CountryCode
            : holiday.CountryCode.Trim().ToUpperInvariant();
        holiday.NameAr = holiday.NameAr.Trim();
        holiday.NameFr = holiday.NameFr.Trim();

        if (host.Holidays.Exists(holiday.CountryCode, holiday.HolidayDate, holiday.Id))
        {
            return OperationResult.Fail(ErrorCodes.DuplicateCode, holiday.HolidayDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        host.Holidays.Upsert(holiday);
        host.Audit.Add(Log("legal.holiday.saved", actor, "PublicHoliday", holiday.Id, $"{holiday.CountryCode} {holiday.HolidayDate:yyyy-MM-dd}"));
        return OperationResult.Ok();
    }

    public OperationResult DeleteHoliday(string id, string actor)
    {
        if (string.IsNullOrWhiteSpace(id) || host.Holidays.Get(id) is null)
        {
            return OperationResult.Fail(ErrorCodes.NotFound);
        }

        host.Holidays.Delete(id);
        host.Audit.Add(Log("legal.holiday.deleted", actor, "PublicHoliday", id, null));
        return OperationResult.Ok();
    }

    /// <summary>
    /// Accrual starts at the hire date (or the record creation date) and counts only completed
    /// months. Full-day annual leave counts one day; partial leave is normalised by the daily target.
    /// </summary>
    public LeaveBalance GetLeaveBalance(string employeeId, DateTime asOf)
    {
        var profile = host.LegalProfiles.Get();
        var employee = host.EmployeeRepo.Get(employeeId);
        if (employee is null)
        {
            return new LeaveBalance(0, 0, 0, 0, profile.MaxAnnualLeaveDays);
        }

        var start = (employee.HireDate ?? employee.CreatedAtUtc).Date;
        var end = asOf.Date;
        var months = 0;
        if (end >= start)
        {
            months = (end.Year - start.Year) * 12 + end.Month - start.Month;
            if (end.Day < start.Day)
            {
                months--;
            }

            months = Math.Max(0, months);
        }

        var accrued = Math.Min(months * profile.AnnualLeaveDaysPerMonth, profile.MaxAnnualLeaveDays);
        var target = ResolveDailyTargetMinutes(employee);
        var taken = host.AdjustmentRepo
            .GetForEmployee(employee.Id, DateTime.MinValue, end)
            .Where(a => !a.IsArchived && a.Kind == AdjustmentKind.AnnualLeave)
            .Sum(a => a.StartLocal is null && a.EndLocal is null
                ? 1d
                : (double)a.HoursCreditedMinutes / target);

        return new LeaveBalance(months, accrued, taken, Math.Max(0, accrued - taken), profile.MaxAnnualLeaveDays);
    }

    public ComplianceSnapshot GetSnapshot()
    {
        var profile = host.LegalProfiles.Get();
        using var connection = host.Db.Open();

        var employees = connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Employees WHERE IsArchived = 0;");
        var archivedEmployees = connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Employees WHERE IsArchived = 1;");
        var punches = connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Punches;");
        var adjustments = connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM AttendanceAdjustments;");
        var biometricTemplates = connection.ExecuteScalar<int>(
            "SELECT COALESCE(SUM(FpCount + FaceCount), 0) FROM Employees WHERE IsArchived = 0;");

        // Consolidation imports add an IsImported flag in a later schema; honour it when present.
        var hasImportedFlag = connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM pragma_table_info('Devices') WHERE name = 'IsImported';") > 0;
        var devices = connection.ExecuteScalar<int>(
            hasImportedFlag
                ? "SELECT COUNT(*) FROM Devices WHERE IsArchived = 0 AND IsImported = 0;"
                : "SELECT COUNT(*) FROM Devices WHERE IsArchived = 0;");

        var oldestRaw = connection.ExecuteScalar<string>(
            "SELECT MIN(PunchTimeUtc) FROM Punches;");
        DateTime? oldestPunchUtc = null;
        if (!string.IsNullOrWhiteSpace(oldestRaw)
            && DateTime.TryParse(oldestRaw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            oldestPunchUtc = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        var cutoff = DateTime.UtcNow.AddMonths(-profile.RawPunchRetentionMonths);
        var beyondRetention = connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Punches WHERE PunchTimeUtc < @cutoff;",
            new { cutoff });

        var mainSite = connection.QueryFirstOrDefault<Site>(
            "SELECT * FROM Sites WHERE SiteType = 0 ORDER BY CreatedAtUtc LIMIT 1;");
        var controllerName = !string.IsNullOrWhiteSpace(mainSite?.NameFr)
            ? mainSite.NameFr
            : !string.IsNullOrWhiteSpace(mainSite?.NameAr)
                ? mainSite.NameAr
                : "FocusPlus";

        return new ComplianceSnapshot(
            employees,
            archivedEmployees,
            punches,
            devices,
            adjustments,
            biometricTemplates,
            oldestPunchUtc,
            beyondRetention,
            !string.IsNullOrWhiteSpace(profile.AnpdpDeclarationRef) || profile.AnpdpDeclaredAtUtc.HasValue,
            profile.AnpdpDeclarationRef,
            profile.AnpdpDeclaredAtUtc,
            profile.DpoName,
            profile.DpoContact,
            profile.CountryCode,
            controllerName);
    }

    /// <summary>Writes the ANPDP / payroll register as UTF-8 without BOM, semicolon separated.</summary>
    public string ExportRegisterCsv(string path, bool arabic, string actor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var snapshot = GetSnapshot();
        var profile = GetProfile();
        var builder = new StringBuilder();
        builder.AppendLine("Section;Field;Value");

        Row("ANPDP", Text(arabic, "Controller", "المسؤول عن المعالجة"), snapshot.ControllerName);
        Row("ANPDP", Text(arabic, "Country", "الدولة"), snapshot.CountryCode);
        Row(
            "ANPDP",
            Text(arabic, "Purposes", "أغراض المعالجة"),
            Text(arabic, "Personnel and payroll management", "Gestion du personnel et de la paie"));
        Row(
            "ANPDP",
            Text(arabic, "Data categories", "فئات البيانات"),
            Text(arabic, "Identity, attendance and payroll data", "Données d'identité, de pointage et de paie"));
        Row(
            "ANPDP",
            Text(arabic, "Declaration status", "حالة التصريح"),
            snapshot.AnpdpDeclared
                ? Text(arabic, "Declared", "مُصرَّح به")
                : Text(arabic, "Not declared", "غير مُصرَّح به"));
        Row("ANPDP", Text(arabic, "Declaration reference", "مرجع التصريح"), snapshot.AnpdpDeclarationRef ?? string.Empty);
        Row("ANPDP", Text(arabic, "Declared at (UTC)", "تاريخ التصريح (UTC)"), FormatUtc(snapshot.AnpdpDeclaredAtUtc));
        Row("ANPDP", Text(arabic, "Data protection officer", "مسؤول حماية البيانات"), snapshot.DpoName ?? string.Empty);
        Row("ANPDP", Text(arabic, "DPO contact", "الاتصال بمسؤول حماية البيانات"), snapshot.DpoContact ?? string.Empty);

        Row(
            "RETENTION",
            Text(arabic, "Raw punch retention (months)", "مدة حفظ البصمات الخام (أشهر)"),
            profile.RawPunchRetentionMonths.ToString(CultureInfo.InvariantCulture));
        Row(
            "RETENTION",
            Text(arabic, "Biometric retention after exit (days)", "مدة حفظ البيانات البيومترية بعد المغادرة (أيام)"),
            profile.BiometricRetentionDaysAfterExit.ToString(CultureInfo.InvariantCulture));
        Row(
            "RETENTION",
            Text(arabic, "Retention cutoff (UTC)", "حد الحفظ (UTC)"),
            DateTime.UtcNow.AddMonths(-profile.RawPunchRetentionMonths).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Row(
            "RETENTION",
            Text(arabic, "Punches beyond retention", "البصمات المتجاوزة لمدة الحفظ"),
            snapshot.PunchesBeyondRetention.ToString(CultureInfo.InvariantCulture));

        Row("REGISTER", Text(arabic, "Employees", "الموظفون"), snapshot.Employees.ToString(CultureInfo.InvariantCulture));
        Row("REGISTER", Text(arabic, "Archived employees", "الموظفون المؤرشفون"), snapshot.ArchivedEmployees.ToString(CultureInfo.InvariantCulture));
        Row("REGISTER", Text(arabic, "Punches", "البصمات"), snapshot.Punches.ToString(CultureInfo.InvariantCulture));
        Row("REGISTER", Text(arabic, "Devices", "الأجهزة"), snapshot.Devices.ToString(CultureInfo.InvariantCulture));
        Row("REGISTER", Text(arabic, "Adjustments", "التسويات"), snapshot.Adjustments.ToString(CultureInfo.InvariantCulture));
        Row("REGISTER", Text(arabic, "Biometric templates", "القوالب البيومترية"), snapshot.BiometricTemplates.ToString(CultureInfo.InvariantCulture));
        Row("REGISTER", Text(arabic, "Oldest punch (UTC)", "أقدم بصمة (UTC)"), FormatUtc(snapshot.OldestPunchUtc));

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, builder.ToString(), new UTF8Encoding(false));
        host.Audit.Add(Log("compliance.register.exported", actor, "Compliance", "register", fullPath));
        return fullPath;

        void Row(string section, string field, string value) =>
            builder.Append(Escape(section)).Append(';')
                .Append(Escape(field)).Append(';')
                .Append(Escape(value)).AppendLine();
    }

    /// <summary>
    /// Upper limits encode Algerian statutory ceilings where one exists (12 h/day, 20 % OT cap);
    /// lower bounds are permissive so part-time institutions and stricter internal policies remain
    /// configurable. The offending field is returned so the UI can name it.
    /// </summary>
    private static bool IsValid(LegalProfile profile, out string field)
    {
        if (!InRange(profile.WeeklyHoursLimit, 1, 48)) { field = nameof(profile.WeeklyHoursLimit); return false; }
        if (!InRange(profile.DailyHoursLimit, 0.5, 12)) { field = nameof(profile.DailyHoursLimit); return false; }
        if (!InRange(profile.OvertimeMinMultiplier, 1, 5)) { field = nameof(profile.OvertimeMinMultiplier); return false; }
        if (!InRange(profile.NightMultiplier, 1, 5)) { field = nameof(profile.NightMultiplier); return false; }
        if (!InRange(profile.HolidayMultiplier, 1, 5)) { field = nameof(profile.HolidayMultiplier); return false; }
        if (!InRange(profile.RestDayMultiplier, 1, 5)) { field = nameof(profile.RestDayMultiplier); return false; }
        if (!InRange(profile.CompensatoryRestRatio, 0, 2)) { field = nameof(profile.CompensatoryRestRatio); return false; }
        if (!InRange(profile.WeeklyRestDay, 0, 6)) { field = nameof(profile.WeeklyRestDay); return false; }
        if (!InRange(profile.AnnualLeaveDaysPerMonth, 0, 3)) { field = nameof(profile.AnnualLeaveDaysPerMonth); return false; }
        if (!InRange(profile.MaxAnnualLeaveDays, 1, 45)) { field = nameof(profile.MaxAnnualLeaveDays); return false; }
        if (!InRange(profile.OvertimeCapPercent, 0, 20)) { field = nameof(profile.OvertimeCapPercent); return false; }
        if (!InRange(profile.MinRestBetweenShiftsHours, 0, 24)) { field = nameof(profile.MinRestBetweenShiftsHours); return false; }
        if (!InRange(profile.NightStartMin, 0, 1439)) { field = nameof(profile.NightStartMin); return false; }
        if (!InRange(profile.NightEndMin, 0, 1439)) { field = nameof(profile.NightEndMin); return false; }
        if (!InRange(profile.RawPunchRetentionMonths, 1, 120)) { field = nameof(profile.RawPunchRetentionMonths); return false; }
        if (!InRange(profile.BiometricRetentionDaysAfterExit, 0, 365)) { field = nameof(profile.BiometricRetentionDaysAfterExit); return false; }
        field = string.Empty;
        return true;
    }

    private static bool InRange(double value, double minimum, double maximum) =>
        double.IsFinite(value) && value >= minimum && value <= maximum;

    private int ResolveDailyTargetMinutes(Employee employee)
    {
        var rule = (!string.IsNullOrWhiteSpace(employee.WorkRuleId)
                        ? host.WorkRules.Get(employee.WorkRuleId)
                        : null)
                   ?? host.WorkRules.GetDefault();
        return rule is { StandardDailyTargetMinutes: > 0 } resolved
            ? resolved.StandardDailyTargetMinutes
            : 450;
    }

    private static string Text(bool arabic, string french, string arabicText) =>
        arabic ? arabicText : french;

    private static string FormatUtc(DateTime? value) =>
        value?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Escape(string value) =>
        value.Contains(';', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;

    private static AuditLogEntry Log(string action, string actor, string entityType, string entityId, string? details) => new()
    {
        Action = action,
        Actor = actor,
        EntityType = entityType,
        EntityId = entityId,
        Details = details
    };
}
