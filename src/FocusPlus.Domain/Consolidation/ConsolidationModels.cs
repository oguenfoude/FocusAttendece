using FocusPlus.Domain.Entities;

namespace FocusPlus.Domain.Consolidation;

/// <summary>Number of rows per entity handled by one export or import.</summary>
public sealed record ConsolidationCounts(
    int Sites = 0,
    int Departments = 0,
    int WorkRules = 0,
    int Employees = 0,
    int Devices = 0,
    int Punches = 0,
    int PunchLinks = 0,
    int Adjustments = 0)
{
    public int Total => Sites + Departments + WorkRules + Employees + Devices + Punches + PunchLinks + Adjustments;
}

/// <summary>One merge decision that was not a plain insert (renamed code, skipped duplicate…).</summary>
public sealed record ConsolidationConflict(string Entity, string Key, string Action, string? Detail = null);

/// <summary>Raw scan carried inside a consolidation package. Punches stay immutable on import.</summary>
public sealed record PunchRecord(
    string DedupeKey,
    string? EmployeeSourceId,
    string? DeviceSerial,
    string DevicePin,
    DateTime PunchTimeUtc,
    DateTime PunchTimeLocal,
    int VerifyMode,
    int PunchState,
    int WorkCode,
    int Source,
    bool IsManual,
    DateTime ReceivedAtUtc,
    string? Note);

/// <summary>A late PIN resolution carried alongside the raw scans.</summary>
public sealed record PunchLinkRecord(
    string PunchDedupeKey,
    string EmployeeSourceId,
    string ResolvedBy,
    DateTime ResolvedAtUtc);

/// <summary>
/// A complete branch snapshot. Devices and employees inside it are already stripped of
/// secrets (COMM key, IP address, device password) by <c>ConsolidationStore.Export</c>.
/// </summary>
public sealed record ConsolidationEnvelope(
    int FormatVersion,
    DateTime CreatedAtUtc,
    string AppVersion,
    int SourceSchemaVersion,
    Site SourceSite,
    IReadOnlyList<Site> Sites,
    IReadOnlyList<Department> Departments,
    IReadOnlyList<WorkRule> WorkRules,
    IReadOnlyList<Employee> Employees,
    IReadOnlyList<Device> Devices,
    IReadOnlyList<PunchRecord> Punches,
    IReadOnlyList<PunchLinkRecord> PunchLinks,
    IReadOnlyList<AttendanceAdjustment> Adjustments)
{
    public ConsolidationCounts Counts => new(
        Sites.Count,
        Departments.Count,
        WorkRules.Count,
        Employees.Count,
        Devices.Count,
        Punches.Count,
        PunchLinks.Count,
        Adjustments.Count);
}

/// <summary>Outcome of one <c>ConsolidationStore.Apply</c> call, including the dry-run case.</summary>
public sealed record ConsolidationApplyResult(
    ConsolidationCounts Inserted,
    ConsolidationCounts Skipped,
    IReadOnlyList<ConsolidationConflict> Conflicts,
    bool AlreadyImported);
