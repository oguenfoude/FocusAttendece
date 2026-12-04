using System.Globalization;
using FocusPlus.Domain;
using FocusPlus.Domain.Attendance;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Application.Services;

/// <summary>One configurable legal rule, identified by a stable code the UI localises.</summary>
public enum LegalRule
{
    DailyAmplitude,
    WeeklyHours,
    OvertimeCap,
    OvertimeMultiplier,
    WeeklyRestWorked,
    HolidayWorked,
    NightWork,
    RestBetweenShifts,
    AnnualLeaveBalance
}

public enum LegalSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

/// <summary>A single finding produced by <see cref="LegalValidator"/>.</summary>
public sealed record LegalViolation(
    LegalRule Rule,
    LegalSeverity Severity,
    string EmployeeId,
    DateTime? Date,
    double Value,
    string MessageKey);

/// <summary>An employee-day pair fed to the period validator, without re-reading the database.</summary>
public sealed record LegalDay(Employee Employee, AttendanceDayResult Day);

/// <summary>
/// Pure legal-compliance rules. Nothing here writes to the database, so the same checks can gate a
/// save (work rule / employee) and report a period (attendance sheet).
/// </summary>
public static class LegalValidator
{
    private const double MinutesPerHour = 60;

    /// <summary>Checks a shift definition against the country profile before it is persisted.</summary>
    public static IReadOnlyList<LegalViolation> ValidateWorkRule(WorkRule rule, LegalProfile profile)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(profile);

        var violations = new List<LegalViolation>();
        var dailyLimitMinutes = profile.DailyHoursLimit * MinutesPerHour;

        if (rule.Mode == WorkMode.FixedShift)
        {
            var amplitude = (rule.EveningEndMin - rule.MorningStartMin)
                            - (rule.AutoDeductLunchBreak ? rule.LunchDeductionMinutes : 0);
            if (amplitude >= dailyLimitMinutes)
            {
                violations.Add(new LegalViolation(
                    LegalRule.DailyAmplitude,
                    LegalSeverity.Error,
                    string.Empty,
                    null,
                    amplitude,
                    "legal.shiftAmplitude"));
            }

            // Zero grace is a valid, stricter tolerance; only a negative tolerance is invalid.
            if (rule.MorningGraceMinutes < 0
                || rule.AfternoonGraceMinutes < 0
                || rule.EarlyLeaveGraceMinutes < 0)
            {
                violations.Add(new LegalViolation(
                    LegalRule.DailyAmplitude,
                    LegalSeverity.Error,
                    string.Empty,
                    null,
                    0,
                    "legal.ruleInvalid"));
            }

            if (rule.LunchDeductionMinutes > 60)
            {
                violations.Add(new LegalViolation(
                    LegalRule.DailyAmplitude,
                    LegalSeverity.Error,
                    string.Empty,
                    null,
                    rule.LunchDeductionMinutes,
                    "legal.breakTooLong"));
            }

            if (rule.LunchStartMin < rule.MorningStartMin
                || rule.LunchEndMin > rule.EveningEndMin
                || rule.LunchStartMin > rule.LunchEndMin)
            {
                violations.Add(new LegalViolation(
                    LegalRule.DailyAmplitude,
                    LegalSeverity.Error,
                    string.Empty,
                    null,
                    0,
                    "legal.ruleInvalid"));
            }
        }
        else if (rule.MorningGraceMinutes < 0
                 || rule.AfternoonGraceMinutes < 0
                 || rule.EarlyLeaveGraceMinutes < 0)
        {
            // FreeTime seeds zero graces on purpose; only a negative tolerance is invalid.
            violations.Add(new LegalViolation(
                LegalRule.DailyAmplitude,
                LegalSeverity.Error,
                string.Empty,
                null,
                0,
                "legal.ruleInvalid"));
        }

        if (rule.StandardDailyTargetMinutes > dailyLimitMinutes)
        {
            violations.Add(new LegalViolation(
                LegalRule.DailyAmplitude,
                LegalSeverity.Error,
                string.Empty,
                null,
                rule.StandardDailyTargetMinutes,
                "legal.dailyTarget"));
        }

        return violations;
    }

    /// <summary>
    /// Checks the employee-level contractual values. A multiplier below the statutory floor is only
    /// a warning: the default employee multiplier (1.0) must remain saveable.
    /// </summary>
    public static IReadOnlyList<LegalViolation> ValidateEmployee(Employee employee, LegalProfile profile)
    {
        ArgumentNullException.ThrowIfNull(employee);
        ArgumentNullException.ThrowIfNull(profile);

        var violations = new List<LegalViolation>();

        if (employee.OvertimeMultiplier < 0)
        {
            violations.Add(new LegalViolation(
                LegalRule.OvertimeMultiplier,
                LegalSeverity.Error,
                employee.Id,
                null,
                (double)employee.OvertimeMultiplier,
                "legal.overtimeMultiplier"));
        }
        else if (employee.OvertimeMultiplier < (decimal)profile.OvertimeMinMultiplier)
        {
            violations.Add(new LegalViolation(
                LegalRule.OvertimeMultiplier,
                LegalSeverity.Warning,
                employee.Id,
                null,
                (double)employee.OvertimeMultiplier,
                "legal.overtimeMultiplier"));
        }

        if (employee.BaseSalaryDzd < 0)
        {
            violations.Add(new LegalViolation(
                LegalRule.DailyAmplitude,
                LegalSeverity.Error,
                employee.Id,
                null,
                (double)employee.BaseSalaryDzd,
                "legal.ruleInvalid"));
        }

        if (employee.DailyRateDzd < 0)
        {
            violations.Add(new LegalViolation(
                LegalRule.DailyAmplitude,
                LegalSeverity.Error,
                employee.Id,
                null,
                (double)employee.DailyRateDzd,
                "legal.ruleInvalid"));
        }

        if (employee.HourlyRateDzd < 0)
        {
            violations.Add(new LegalViolation(
                LegalRule.DailyAmplitude,
                LegalSeverity.Error,
                employee.Id,
                null,
                (double)employee.HourlyRateDzd,
                "legal.ruleInvalid"));
        }

        return violations;
    }

    /// <summary>Walks a computed attendance period and returns every legal finding, worst first.</summary>
    public static IReadOnlyList<LegalViolation> ValidatePeriod(
        IReadOnlyList<LegalDay> days,
        LegalProfile profile,
        IReadOnlySet<DateTime>? holidays = null)
    {
        ArgumentNullException.ThrowIfNull(days);
        ArgumentNullException.ThrowIfNull(profile);

        var violations = new List<LegalViolation>();
        var holidayDates = holidays is null
            ? new HashSet<DateTime>()
            : holidays.Select(h => h.Date).ToHashSet();
        var dailyLimitMinutes = profile.DailyHoursLimit * MinutesPerHour;
        var weeklyLimitMinutes = profile.WeeklyHoursLimit * MinutesPerHour;
        var overtimeCapMinutes = profile.OvertimeCapPercent / 100d * weeklyLimitMinutes;
        var restDay = (DayOfWeek)profile.WeeklyRestDay;

        foreach (var employeeGroup in days.GroupBy(d => d.Employee.Id, StringComparer.Ordinal))
        {
            var employeeDays = employeeGroup
                .OrderBy(d => d.Day.Date)
                .ToList();
            var employeeId = employeeGroup.Key;

            foreach (var entry in employeeDays)
            {
                var day = entry.Day;
                var date = day.Date.Date;

                if (day.EffectiveTotalMinutes > dailyLimitMinutes)
                {
                    violations.Add(new LegalViolation(
                        LegalRule.DailyAmplitude,
                        LegalSeverity.Error,
                        employeeId,
                        date,
                        day.EffectiveTotalMinutes,
                        "legal.daily"));
                }

                if (day.DayOfWeek == restDay && day.ExtraWorkedMinutes > 0)
                {
                    violations.Add(new LegalViolation(
                        LegalRule.WeeklyRestWorked,
                        LegalSeverity.Warning,
                        employeeId,
                        date,
                        day.ExtraWorkedMinutes,
                        "legal.restDayWorked"));
                }

                if (holidayDates.Contains(date) && day.EffectiveTotalMinutes > 0)
                {
                    violations.Add(new LegalViolation(
                        LegalRule.HolidayWorked,
                        LegalSeverity.Info,
                        employeeId,
                        date,
                        day.EffectiveTotalMinutes,
                        "legal.holidayWorked"));
                }
            }

            foreach (var week in employeeDays.GroupBy(d => (
                         Year: ISOWeek.GetYear(d.Day.Date),
                         Week: ISOWeek.GetWeekOfYear(d.Day.Date))))
            {
                var lastWorkedDate = week.Max(d => d.Day.Date.Date);
                var weeklyMinutes = week.Sum(d => d.Day.EffectiveTotalMinutes);

                if (weeklyMinutes > weeklyLimitMinutes)
                {
                    violations.Add(new LegalViolation(
                        LegalRule.WeeklyHours,
                        LegalSeverity.Warning,
                        employeeId,
                        lastWorkedDate,
                        weeklyMinutes,
                        "legal.weekly"));
                }

                var weeklyExtra = week.Sum(d => d.Day.ExtraWorkedMinutes);
                if (weeklyExtra > overtimeCapMinutes)
                {
                    violations.Add(new LegalViolation(
                        LegalRule.OvertimeCap,
                        LegalSeverity.Warning,
                        employeeId,
                        lastWorkedDate,
                        weeklyExtra,
                        "legal.overtimeCap"));
                }
            }

            var worked = employeeDays
                .Where(d => d.Day.MorningIn.HasValue && d.Day.EveningOut.HasValue)
                .ToList();
            for (var index = 1; index < worked.Count; index++)
            {
                var previous = worked[index - 1].Day;
                var next = worked[index].Day;
                var rest = next.MorningIn!.Value - previous.EveningOut!.Value;

                if (rest < TimeSpan.FromHours(profile.MinRestBetweenShiftsHours))
                {
                    violations.Add(new LegalViolation(
                        LegalRule.RestBetweenShifts,
                        LegalSeverity.Info,
                        employeeId,
                        next.Date.Date,
                        rest.TotalHours,
                        "legal.restBetweenShifts"));
                }
            }
        }

        return violations
            .OrderByDescending(v => v.Severity)
            .ThenBy(v => v.EmployeeId, StringComparer.Ordinal)
            .ThenBy(v => v.Date ?? DateTime.MinValue)
            .ToList();
    }
}
