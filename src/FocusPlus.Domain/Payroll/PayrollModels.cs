using FocusPlus.Domain.Entities;

namespace FocusPlus.Domain.Payroll;

/// <summary>Selection and period for a payroll run. The attendance engine owns all minute maths.</summary>
public sealed record PayrollQuery
{
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public string? SiteId { get; init; }
    public SiteType? SiteType { get; init; }
    public string? CountryCode { get; init; }
    public string? City { get; init; }
    public string? DepartmentId { get; init; }
    public string? EmployeeId { get; init; }
}

/// <summary>One employee's payroll line: aggregates plus the exact money breakdown.</summary>
public sealed record PayrollLine(
    Employee Employee, Site? Site, Department? Department, WorkRule? Rule,
    int ScheduledDays, int WorkedDays, int AbsentDays, int RestDaysWorked,
    int RegularMinutes, int OvertimeMinutes, int RestDayOvertimeMinutes,
    int MissionMinutes, int LeaveMinutes, int HolidayWorkedMinutes, int ExitPermitMinutes,
    int LateMinutes, int EarlyLeaveMinutes, int NightMinutes,
    decimal HourlyRate, decimal EffectiveOvertimeMultiplier,
    decimal BasePay, decimal OvertimePay, decimal LateEarlyDeduction, decimal NetPay);

/// <summary>A complete payroll run, totals computed from the rounded line values.</summary>
public sealed record PayrollSheet(
    IReadOnlyList<PayrollLine> Lines,
    DateTime From, DateTime To,
    decimal TotalBasePay, decimal TotalOvertimePay, decimal TotalDeductions, decimal TotalNetPay,
    int EmployeeCount);

/// <summary>A payroll audit finding. <see cref="MessageKey"/> is a stable localisation key.</summary>
public sealed record PayrollViolation(string EmployeeId, DateTime? Date, string MessageKey, double Value);
