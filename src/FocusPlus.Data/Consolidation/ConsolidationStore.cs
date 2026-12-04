using System.Globalization;
using System.Text.Json;
using Dapper;
using FocusPlus.Domain.Consolidation;
using FocusPlus.Domain.Entities;
using Microsoft.Data.Sqlite;

namespace FocusPlus.Data.Consolidation;

/// <summary>
/// Reads and writes <c>.fpcpkg</c> snapshots. Export strips credentials; Apply merges a branch
/// into the main database in one transaction, never touches raw punches, and is idempotent per
/// package id and per natural key.
/// </summary>
public sealed class ConsolidationStore(IConnectionFactory factory)
{
    public const int CurrentFormatVersion = 1;

    // ---- Export -------------------------------------------------------------------------

    public ConsolidationEnvelope Export(string siteId, string appVersion, DateTime? fromUtc, DateTime? toUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(siteId);
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);

        using var connection = factory.Open();
        var site = connection.QuerySingleOrDefault<Site>("SELECT * FROM Sites WHERE Id = @siteId;", new { siteId })
            ?? throw new InvalidOperationException("site.notfound");

        var departments = connection.Query<Department>(
            "SELECT * FROM Departments WHERE SiteId = @siteId ORDER BY Code;", new { siteId }).ToList();

        var employees = connection.Query<Employee>(
            "SELECT * FROM Employees WHERE SiteId = @siteId ORDER BY Id;", new { siteId }).ToList();

        // Referenced rules + the default rule + every active rule, so the branch can always resolve a shift.
        var workRules = connection.Query<WorkRule>(
            """
            SELECT * FROM WorkRules
             WHERE Id IN (SELECT WorkRuleId FROM Employees WHERE SiteId = @siteId AND WorkRuleId IS NOT NULL)
                OR IsDefault = 1
                OR IsArchived = 0
             ORDER BY Code;
            """,
            new { siteId }).ToList();

        var devices = connection.Query<Device>(
            "SELECT * FROM Devices WHERE SiteId = @siteId ORDER BY SerialNumber, Id;", new { siteId }).ToList();

        var punchWhere =
            """
            (p.DeviceId IN (SELECT d.Id FROM Devices d WHERE d.SiteId = @siteId)
             OR p.EmployeeId IN (SELECT e.Id FROM Employees e WHERE e.SiteId = @siteId)
             OR EXISTS (SELECT 1 FROM PunchEmployeeLinks l
                          JOIN Employees le ON le.Id = l.EmployeeId
                         WHERE l.PunchId = CAST(p.Id AS TEXT) AND le.SiteId = @siteId))
            """;

        var punchFilter = string.Empty;
        var punchParameters = new DynamicParameters();
        punchParameters.Add("siteId", siteId);
        // The window is a pair of local calendar days, not UTC instants: a night-shift punch
        // can be stored on the previous UTC day. Filter punches by their local date exactly as
        // adjustments are filtered below, otherwise dated exports silently drop edge punches.
        if (fromUtc is { } from)
        {
            punchFilter += " AND date(p.PunchTimeLocal) >= date(@fromUtc)";
            punchParameters.Add("fromUtc", from);
        }

        if (toUtc is { } to)
        {
            punchFilter += " AND date(p.PunchTimeLocal) <= date(@toUtc)";
            punchParameters.Add("toUtc", to);
        }

        var punches = connection.Query<Punch>(
            $"SELECT p.* FROM Punches p WHERE {punchWhere}{punchFilter} ORDER BY p.DedupeKey;",
            punchParameters).ToList();

        var links = connection.Query<PunchLinkRow>(
            $"""
             SELECT p.DedupeKey AS PunchDedupeKey, l.EmployeeId AS EmployeeId, l.ResolvedBy AS ResolvedBy,
                    l.ResolvedAtUtc AS ResolvedAtUtc
               FROM PunchEmployeeLinks l
               JOIN Punches p ON CAST(p.Id AS TEXT) = l.PunchId
              WHERE {punchWhere}{punchFilter}
              ORDER BY p.DedupeKey;
             """,
            punchParameters).ToList();

        var adjustmentSql =
            """
            SELECT a.* FROM AttendanceAdjustments a
              JOIN Employees e ON e.Id = a.EmployeeId
             WHERE e.SiteId = @siteId
            """;
        var adjustmentParameters = new DynamicParameters();
        adjustmentParameters.Add("siteId", siteId);
        if (fromUtc is { } fromDate)
        {
            adjustmentSql += " AND date(a.WorkDate) >= date(@fromDate)";
            adjustmentParameters.Add("fromDate", fromDate.Date);
        }

        if (toUtc is { } toDate)
        {
            adjustmentSql += " AND date(a.WorkDate) <= date(@toDate)";
            adjustmentParameters.Add("toDate", toDate.Date);
        }

        adjustmentSql += " ORDER BY a.Id;";
        var adjustments = connection.Query<AttendanceAdjustment>(adjustmentSql, adjustmentParameters).ToList();

        // Secrets never leave the device that owns them.
        foreach (var device in devices)
        {
            device.IpAddress = string.Empty;
            device.CommKey = 0;
            device.IsEnabled = false;
        }

        foreach (var employee in employees)
        {
            employee.DevicePassword = null;
        }

        var punchRecords = punches
            .Select(p => new PunchRecord(
                p.DedupeKey,
                p.EmployeeId,
                p.DeviceSerial,
                p.DevicePin,
                p.PunchTimeUtc,
                p.PunchTimeLocal,
                p.VerifyMode,
                p.PunchState,
                p.WorkCode,
                (int)p.Source,
                p.IsManual,
                p.ReceivedAtUtc,
                p.Note))
            .ToList();

        var linkRecords = links
            .Select(l => new PunchLinkRecord(l.PunchDedupeKey, l.EmployeeId, l.ResolvedBy, l.ResolvedAtUtc))
            .ToList();

        var schemaVersion = (int)connection.ExecuteScalar<long>("PRAGMA user_version;");
        var createdAtUtc = SnapshotTimestamp(site, departments, workRules, employees, devices, punches, links, adjustments);

        return new ConsolidationEnvelope(
            CurrentFormatVersion,
            createdAtUtc,
            appVersion,
            schemaVersion,
            site,
            [site],
            departments,
            workRules,
            employees,
            devices,
            punchRecords,
            linkRecords,
            adjustments);
    }

    /// <summary>
    /// Deterministic snapshot watermark: the newest timestamp present in the exported rows, never
    /// the wall clock, so two exports of unchanged data serialise byte-identically.
    /// </summary>
    private static DateTime SnapshotTimestamp(
        Site site,
        IReadOnlyCollection<Department> departments,
        IReadOnlyCollection<WorkRule> workRules,
        IReadOnlyCollection<Employee> employees,
        IReadOnlyCollection<Device> devices,
        IReadOnlyCollection<Punch> punches,
        IReadOnlyCollection<PunchLinkRow> links,
        IReadOnlyCollection<AttendanceAdjustment> adjustments)
    {
        var timestamps = new List<DateTime> { site.CreatedAtUtc };
        timestamps.AddRange(departments.Select(d => d.CreatedAtUtc));
        timestamps.AddRange(workRules.Select(r => r.CreatedAtUtc));
        timestamps.AddRange(employees.Select(e => e.CreatedAtUtc));
        timestamps.AddRange(employees.Select(e => e.UpdatedAtUtc));
        timestamps.AddRange(devices.Select(d => d.CreatedAtUtc));
        timestamps.AddRange(devices.Select(d => d.UpdatedAtUtc));
        timestamps.AddRange(punches.Select(p => p.ReceivedAtUtc));
        timestamps.AddRange(links.Select(l => l.ResolvedAtUtc));
        timestamps.AddRange(adjustments.Select(a => a.CreatedAtUtc));
        return timestamps.Max();
    }

    // ---- Apply --------------------------------------------------------------------------

    public ConsolidationApplyResult Apply(
        ConsolidationEnvelope envelope,
        string packageId,
        string packageSha256,
        string actor,
        bool commit)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageSha256);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ValidateEnvelope(envelope);

        var sourceSite = envelope.SourceSite;

        using var connection = factory.Open();
        using var transaction = connection.BeginTransaction();

        try
        {
            var alreadyImported = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM SiteImports WHERE PackageId = @packageId;",
                new { packageId },
                transaction) > 0;
            if (alreadyImported)
            {
                transaction.Rollback();
                return new ConsolidationApplyResult(
                    new ConsolidationCounts(),
                    new ConsolidationCounts(),
                    Array.Empty<ConsolidationConflict>(),
                    AlreadyImported: true);
            }

            var conflicts = new List<ConsolidationConflict>();
            var siteMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var ruleMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var departmentMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var deviceMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var serialDeviceMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var employeeMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var punchIdByKey = new Dictionary<string, long>(StringComparer.Ordinal);

            var insertedSites = 0;
            var insertedDepartments = 0;
            var insertedWorkRules = 0;
            var insertedEmployees = 0;
            var insertedDevices = 0;
            var insertedPunches = 0;
            var insertedPunchLinks = 0;
            var insertedAdjustments = 0;

            var skippedSites = 0;
            var skippedDepartments = 0;
            var skippedWorkRules = 0;
            var skippedEmployees = 0;
            var skippedDevices = 0;
            var skippedPunches = 0;
            var skippedPunchLinks = 0;
            var skippedAdjustments = 0;

            // 1. Site — code is the merge key; an existing site keeps its metadata untouched.
            var localSite = connection.QuerySingleOrDefault<Site>(
                "SELECT * FROM Sites WHERE Code = @Code LIMIT 1;",
                new { sourceSite.Code },
                transaction);
            string localSiteId;
            if (localSite is not null)
            {
                localSiteId = localSite.Id;
                skippedSites++;
            }
            else
            {
                localSiteId = string.IsNullOrWhiteSpace(sourceSite.Id) || IdTaken(connection, transaction, "Sites", sourceSite.Id)
                    ? Guid.NewGuid().ToString("N")
                    : sourceSite.Id;

                string? parentSiteId = sourceSite.ParentSiteId;
                if (!string.IsNullOrWhiteSpace(parentSiteId) && !SiteExists(connection, transaction, parentSiteId))
                {
                    parentSiteId = null;
                }

                var siteType = sourceSite.SiteType;
                if (siteType == FocusPlus.Domain.SiteType.MainSite
                    && connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Sites WHERE SiteType = 0 AND IsArchived = 0;", transaction: transaction) > 0)
                {
                    // A consolidation package must never introduce a second main site.
                    siteType = FocusPlus.Domain.SiteType.Branch;
                }

                connection.Execute(
                    SiteInsertSql,
                    new Site
                    {
                        Id = localSiteId,
                        Code = sourceSite.Code,
                        NameAr = sourceSite.NameAr,
                        NameFr = sourceSite.NameFr,
                        Address = sourceSite.Address,
                        CountryCode = sourceSite.CountryCode,
                        City = sourceSite.City,
                        WilayaCode = sourceSite.WilayaCode,
                        SiteType = siteType,
                        ParentSiteId = parentSiteId,
                        IsArchived = sourceSite.IsArchived,
                        ArchivedAtUtc = sourceSite.ArchivedAtUtc,
                        ArchiveReason = sourceSite.ArchiveReason,
                        ArchivedBy = sourceSite.ArchivedBy,
                        CreatedAtUtc = sourceSite.CreatedAtUtc
                    },
                    transaction);
                insertedSites++;
            }

            siteMap[sourceSite.Id] = localSiteId;

            // 2. Work rules — code is globally unique.
            var localDefaultExists = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM WorkRules WHERE IsDefault = 1 AND IsArchived = 0;",
                transaction: transaction) > 0;
            foreach (var rule in envelope.WorkRules)
            {
                var existing = connection.QuerySingleOrDefault<WorkRule>(
                    "SELECT * FROM WorkRules WHERE Code = @Code LIMIT 1;",
                    new { rule.Code },
                    transaction);
                if (existing is not null)
                {
                    ruleMap[rule.Id] = existing.Id;
                    skippedWorkRules++;
                    continue;
                }

                var localId = string.IsNullOrWhiteSpace(rule.Id) || IdTaken(connection, transaction, "WorkRules", rule.Id)
                    ? Guid.NewGuid().ToString("N")
                    : rule.Id;

                connection.Execute(
                    WorkRuleInsertSql,
                    new WorkRule
                    {
                        Id = localId,
                        Code = rule.Code,
                        NameAr = rule.NameAr,
                        NameFr = rule.NameFr,
                        Mode = rule.Mode,
                        MorningStartMin = rule.MorningStartMin,
                        LunchStartMin = rule.LunchStartMin,
                        LunchEndMin = rule.LunchEndMin,
                        EveningEndMin = rule.EveningEndMin,
                        MorningGraceMinutes = rule.MorningGraceMinutes,
                        AfternoonGraceMinutes = rule.AfternoonGraceMinutes,
                        EarlyLeaveGraceMinutes = rule.EarlyLeaveGraceMinutes,
                        AutoDeductLunchBreak = rule.AutoDeductLunchBreak,
                        LunchDeductionMinutes = rule.LunchDeductionMinutes,
                        AntiBounceMinutes = rule.AntiBounceMinutes,
                        StandardDailyTargetMinutes = rule.StandardDailyTargetMinutes,
                        IsDefault = rule.IsDefault && !localDefaultExists,
                        IsArchived = rule.IsArchived,
                        ArchivedAtUtc = rule.ArchivedAtUtc,
                        ArchiveReason = rule.ArchiveReason,
                        ArchivedBy = rule.ArchivedBy,
                        CreatedAtUtc = rule.CreatedAtUtc
                    },
                    transaction);
                ruleMap[rule.Id] = localId;
                insertedWorkRules++;
            }

            // 3. Departments — code is globally unique; a cross-site collision is namespaced.
            var insertedDepartmentsForParentFixup = new List<(string LocalId, string? SourceParentId)>();
            foreach (var department in envelope.Departments)
            {
                var existing = connection.QuerySingleOrDefault<Department>(
                    "SELECT * FROM Departments WHERE Code = @Code LIMIT 1;",
                    new { department.Code },
                    transaction);

                if (existing is not null && string.Equals(existing.SiteId, localSiteId, StringComparison.Ordinal))
                {
                    departmentMap[department.Id] = existing.Id;
                    skippedDepartments++;
                    continue;
                }

                if (existing is not null)
                {
                    // Same code, other site: keep both by prefixing with the branch code (replay-safe).
                    var baseCode = $"{sourceSite.Code}-{department.Code}";
                    var replay = connection.QuerySingleOrDefault<Department>(
                        "SELECT * FROM Departments WHERE Code = @Code LIMIT 1;",
                        new { Code = baseCode },
                        transaction);
                    if (replay is not null && string.Equals(replay.SiteId, localSiteId, StringComparison.Ordinal))
                    {
                        departmentMap[department.Id] = replay.Id;
                        skippedDepartments++;
                        continue;
                    }

                    var renamedCode = UniqueCode(connection, transaction, "Departments", baseCode);
                    var renamedId = InsertDepartment(connection, transaction, department, renamedCode, localSiteId, ruleMap);
                    departmentMap[department.Id] = renamedId;
                    insertedDepartmentsForParentFixup.Add((renamedId, department.ParentDepartmentId));
                    conflicts.Add(new ConsolidationConflict("Department", department.Code, "renamed", renamedCode));
                    insertedDepartments++;
                    continue;
                }

                var localId = InsertDepartment(connection, transaction, department, department.Code, localSiteId, ruleMap);
                departmentMap[department.Id] = localId;
                insertedDepartmentsForParentFixup.Add((localId, department.ParentDepartmentId));
                insertedDepartments++;
            }

            // Parent links are applied after every department exists, so ordering never breaks the FK.
            foreach (var (localId, sourceParentId) in insertedDepartmentsForParentFixup)
            {
                if (string.IsNullOrWhiteSpace(sourceParentId)
                    || !departmentMap.TryGetValue(sourceParentId, out var localParentId)
                    || string.Equals(localParentId, localId, StringComparison.Ordinal))
                {
                    continue;
                }

                connection.Execute(
                    "UPDATE Departments SET ParentDepartmentId = @localParentId WHERE Id = @localId;",
                    new { localParentId, localId },
                    transaction);
            }

            // 4. Devices — serial first, then endpoint; imported rows are stored disabled.
            foreach (var device in envelope.Devices)
            {
                var serial = string.IsNullOrWhiteSpace(device.SerialNumber) ? null : device.SerialNumber.Trim();
                Device? existing = null;
                if (serial is not null)
                {
                    existing = connection.QuerySingleOrDefault<Device>(
                        "SELECT * FROM Devices WHERE SerialNumber = @serial LIMIT 1;",
                        new { serial },
                        transaction);
                }

                if (existing is null && serial is null && !string.IsNullOrWhiteSpace(device.IpAddress))
                {
                    existing = connection.QuerySingleOrDefault<Device>(
                        """
                        SELECT * FROM Devices
                         WHERE IpAddress = @ipAddress AND Port = @port AND IsArchived = 0 AND IsImported = 0
                         LIMIT 1;
                        """,
                        new { ipAddress = device.IpAddress, device.Port },
                        transaction);
                }

                if (existing is not null)
                {
                    deviceMap[device.Id] = existing.Id;
                    if (serial is not null)
                    {
                        serialDeviceMap[serial] = existing.Id;
                    }

                    skippedDevices++;
                    continue;
                }

                var localId = string.IsNullOrWhiteSpace(device.Id) || IdTaken(connection, transaction, "Devices", device.Id)
                    ? Guid.NewGuid().ToString("N")
                    : device.Id;
                var row = new Device
                {
                    Id = localId,
                    Name = device.Name,
                    IpAddress = device.IpAddress ?? string.Empty,
                    Port = device.Port,
                    CommKey = device.CommKey,
                    SerialNumber = serial,
                    ModelName = device.ModelName,
                    FirmwareVersion = device.FirmwareVersion,
                    MacAddress = device.MacAddress,
                    Platform = device.Platform,
                    SiteId = localSiteId,
                    IsImported = true,
                    DeviceClock = device.DeviceClock,
                    LastSeenUtc = device.LastSeenUtc,
                    LastSyncUtc = device.LastSyncUtc,
                    LastPullUtc = device.LastPullUtc,
                    UserCount = device.UserCount,
                    FingerCount = device.FingerCount,
                    FaceCount = device.FaceCount,
                    PunchCount = device.PunchCount,
                    IsEnabled = false,
                    Note = device.Note,
                    IsArchived = device.IsArchived,
                    ArchivedAtUtc = device.ArchivedAtUtc,
                    ArchiveReason = device.ArchiveReason,
                    ArchivedBy = device.ArchivedBy,
                    CreatedAtUtc = device.CreatedAtUtc,
                    UpdatedAtUtc = device.UpdatedAtUtc
                };
                connection.Execute(DeviceInsertSql, row, transaction);
                deviceMap[device.Id] = localId;
                if (serial is not null)
                {
                    serialDeviceMap[serial] = localId;
                }

                insertedDevices++;
            }

            // 5. Employees — id, then (site, matricule), then a same-person global matricule match.
            foreach (var employee in envelope.Employees)
            {
                var local = FindEmployee(connection, transaction, employee, localSiteId);
                var departmentId = Remap(employee.DepartmentId, departmentMap);
                var workRuleId = Remap(employee.WorkRuleId, ruleMap);
                var primaryDeviceId = Remap(employee.PrimaryDeviceId, deviceMap);

                if (local is not null)
                {
                    if (!string.IsNullOrWhiteSpace(employee.Id))
                    {
                        employeeMap[employee.Id] = local.Id;
                    }

                    if (employee.UpdatedAtUtc > local.UpdatedAtUtc)
                    {
                        var targetMatricule = employee.Matricule;
                        if (!string.Equals(targetMatricule, local.Matricule, StringComparison.Ordinal)
                            && MatriculeTaken(connection, transaction, targetMatricule, local.Id))
                        {
                            targetMatricule = UniqueCode(connection, transaction, "Employees", targetMatricule);
                            conflicts.Add(new ConsolidationConflict("Employee", employee.Matricule, "renamed", targetMatricule));
                        }

                        var row = BuildEmployeeRow(employee, local.Id, targetMatricule, employee.FormerMatricule,
                            localSiteId, departmentId, workRuleId, primaryDeviceId);
                        connection.Execute(EmployeeUpdateSql, row, transaction);
                        insertedEmployees++;
                    }
                    else
                    {
                        skippedEmployees++;
                    }

                    continue;
                }

                var matricule = employee.Matricule;
                var formerMatricule = employee.FormerMatricule;
                if (MatriculeTaken(connection, transaction, matricule, null))
                {
                    var renamed = UniqueCode(connection, transaction, "Employees", $"{sourceSite.Code}-{matricule}");
                    formerMatricule = matricule;
                    conflicts.Add(new ConsolidationConflict("Employee", matricule, "renamed", renamed));
                    matricule = renamed;
                }

                var newId = string.IsNullOrWhiteSpace(employee.Id) || IdTaken(connection, transaction, "Employees", employee.Id)
                    ? Guid.NewGuid().ToString("N")
                    : employee.Id;
                var insertedRow = BuildEmployeeRow(employee, newId, matricule, formerMatricule,
                    localSiteId, departmentId, workRuleId, primaryDeviceId);
                connection.Execute(EmployeeInsertSql, insertedRow, transaction);
                if (!string.IsNullOrWhiteSpace(employee.Id))
                {
                    employeeMap[employee.Id] = newId;
                }

                insertedEmployees++;
            }

            // 6. Punches — insert-only, deduplicated by DedupeKey. Never updated, never deleted.
            foreach (var punch in envelope.Punches)
            {
                var employeeId = Remap(punch.EmployeeSourceId, employeeMap);
                string? deviceId = null;
                if (!string.IsNullOrWhiteSpace(punch.DeviceSerial)
                    && serialDeviceMap.TryGetValue(punch.DeviceSerial, out var mappedDeviceId))
                {
                    deviceId = mappedDeviceId;
                }

                var affected = connection.Execute(
                    PunchInsertSql,
                    new
                    {
                        EmployeeId = employeeId,
                        DeviceId = deviceId,
                        punch.DeviceSerial,
                        punch.DevicePin,
                        punch.PunchTimeUtc,
                        punch.PunchTimeLocal,
                        punch.VerifyMode,
                        punch.PunchState,
                        punch.WorkCode,
                        punch.Source,
                        punch.IsManual,
                        punch.DedupeKey,
                        punch.ReceivedAtUtc,
                        punch.Note
                    },
                    transaction);

                var punchId = connection.ExecuteScalar<long>(
                    "SELECT Id FROM Punches WHERE DedupeKey = @DedupeKey;",
                    new { punch.DedupeKey },
                    transaction);
                punchIdByKey[punch.DedupeKey] = punchId;
                if (affected == 1)
                {
                    insertedPunches++;
                }
                else
                {
                    skippedPunches++;
                }
            }

            // 7. Late PIN resolutions — only when both the punch and the employee resolved.
            foreach (var link in envelope.PunchLinks)
            {
                if (!punchIdByKey.TryGetValue(link.PunchDedupeKey, out var punchId)
                    || !employeeMap.TryGetValue(link.EmployeeSourceId, out var employeeId))
                {
                    skippedPunchLinks++;
                    continue;
                }

                var affected = connection.Execute(
                    PunchLinkInsertSql,
                    new
                    {
                        PunchId = punchId.ToString(CultureInfo.InvariantCulture),
                        EmployeeId = employeeId,
                        link.ResolvedBy,
                        link.ResolvedAtUtc
                    },
                    transaction);
                if (affected == 1)
                {
                    insertedPunchLinks++;
                }
                else
                {
                    skippedPunchLinks++;
                }
            }

            // 8. Adjustments — matched by id, never rewritten.
            foreach (var adjustment in envelope.Adjustments)
            {
                var exists = connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM AttendanceAdjustments WHERE Id = @Id;",
                    new { adjustment.Id },
                    transaction) > 0;
                if (exists)
                {
                    skippedAdjustments++;
                    continue;
                }

                var employeeId = Remap(adjustment.EmployeeId, employeeMap);
                if (employeeId is null)
                {
                    skippedAdjustments++;
                    continue;
                }

                connection.Execute(
                    AdjustmentInsertSql,
                    new AttendanceAdjustment
                    {
                        Id = adjustment.Id,
                        EmployeeId = employeeId,
                        WorkDate = adjustment.WorkDate,
                        Kind = adjustment.Kind,
                        StartLocal = adjustment.StartLocal,
                        EndLocal = adjustment.EndLocal,
                        HoursCreditedMinutes = adjustment.HoursCreditedMinutes,
                        Reference = adjustment.Reference,
                        Note = adjustment.Note,
                        CreatedBy = adjustment.CreatedBy,
                        IsArchived = adjustment.IsArchived,
                        ArchivedAtUtc = adjustment.ArchivedAtUtc,
                        ArchiveReason = adjustment.ArchiveReason,
                        ArchivedBy = adjustment.ArchivedBy,
                        CreatedAtUtc = adjustment.CreatedAtUtc
                    },
                    transaction);
                insertedAdjustments++;
            }

            var inserted = new ConsolidationCounts(
                insertedSites,
                insertedDepartments,
                insertedWorkRules,
                insertedEmployees,
                insertedDevices,
                insertedPunches,
                insertedPunchLinks,
                insertedAdjustments);
            var skipped = new ConsolidationCounts(
                skippedSites,
                skippedDepartments,
                skippedWorkRules,
                skippedEmployees,
                skippedDevices,
                skippedPunches,
                skippedPunchLinks,
                skippedAdjustments);

            connection.Execute(
                SiteImportInsertSql,
                new SiteImport
                {
                    Id = Guid.NewGuid().ToString("N"),
                    PackageId = packageId,
                    SourceSiteCode = sourceSite.Code,
                    SourceSiteName = !string.IsNullOrWhiteSpace(sourceSite.NameFr) ? sourceSite.NameFr : sourceSite.NameAr,
                    SourceCountry = sourceSite.CountryCode,
                    SourceCity = sourceSite.City,
                    ImportedAtUtc = DateTime.UtcNow,
                    ImportedBy = actor,
                    CountsJson = JsonSerializer.Serialize(inserted),
                    PackageSha256 = packageSha256
                },
                transaction);

            if (commit)
            {
                transaction.Commit();
            }
            else
            {
                transaction.Rollback();
            }

            return new ConsolidationApplyResult(inserted, skipped, conflicts, AlreadyImported: false);
        }
        catch
        {
            try
            {
                transaction.Rollback();
            }
            catch (InvalidOperationException)
            {
                // The transaction was already completed; the original exception is the one that matters.
            }

            throw;
        }
    }

    public bool IsImported(string packageId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        using var connection = factory.Open();
        return connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM SiteImports WHERE PackageId = @packageId;",
            new { packageId }) > 0;
    }

    public IReadOnlyList<SiteImport> History(int limit = 50)
    {
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "limit must be between 1 and 500.");
        }

        using var connection = factory.Open();
        return connection.Query<SiteImport>(
            "SELECT * FROM SiteImports ORDER BY ImportedAtUtc DESC, Id DESC LIMIT @limit;",
            new { limit }).ToList();
    }

    // ---- Helpers ------------------------------------------------------------------------

    private static void ValidateEnvelope(ConsolidationEnvelope envelope)
    {
        if (envelope.FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidOperationException("package.format");
        }

        if (envelope.SourceSite is null || string.IsNullOrWhiteSpace(envelope.SourceSite.Code))
        {
            throw new InvalidOperationException("package.site");
        }

        if (envelope.Sites is null || envelope.Departments is null || envelope.WorkRules is null
            || envelope.Employees is null || envelope.Devices is null || envelope.Punches is null
            || envelope.PunchLinks is null || envelope.Adjustments is null)
        {
            throw new InvalidOperationException("package.collection");
        }
    }

    private static string InsertDepartment(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Department source,
        string code,
        string siteId,
        IReadOnlyDictionary<string, string> ruleMap)
    {
        var localId = Guid.NewGuid().ToString("N");
        var row = new Department
        {
            Id = localId,
            Code = code,
            NameAr = source.NameAr,
            NameFr = source.NameFr,
            SiteId = siteId,
            ParentDepartmentId = null,
            DefaultWorkRuleId = Remap(source.DefaultWorkRuleId, ruleMap),
            ManagerNameAr = source.ManagerNameAr,
            ManagerNameFr = source.ManagerNameFr,
            IsArchived = source.IsArchived,
            ArchivedAtUtc = source.ArchivedAtUtc,
            ArchiveReason = source.ArchiveReason,
            ArchivedBy = source.ArchivedBy,
            CreatedAtUtc = source.CreatedAtUtc
        };
        connection.Execute(DepartmentInsertSql, row, transaction);
        return localId;
    }

    private static Employee? FindEmployee(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Employee source,
        string siteId)
    {
        Employee? local = null;
        if (!string.IsNullOrWhiteSpace(source.Id))
        {
            local = connection.QuerySingleOrDefault<Employee>(
                "SELECT * FROM Employees WHERE Id = @id;", new { id = source.Id }, transaction);
        }

        if (local is null)
        {
            local = connection.QuerySingleOrDefault<Employee>(
                "SELECT * FROM Employees WHERE SiteId = @siteId AND Matricule = @matricule LIMIT 1;",
                new { siteId, matricule = source.Matricule },
                transaction);
        }

        if (local is null)
        {
            var candidates = connection.Query<Employee>(
                "SELECT * FROM Employees WHERE Matricule = @matricule;",
                new { matricule = source.Matricule },
                transaction);
            local = candidates.FirstOrDefault(candidate => SamePerson(candidate, source));
        }

        return local;
    }

    private static bool SamePerson(Employee local, Employee source)
    {
        if (!Nullable.Equals(local.BirthDate, source.BirthDate))
        {
            return false;
        }

        var localAr = local.FullNameAr?.Trim();
        var sourceAr = source.FullNameAr?.Trim();
        var arMatch = !string.IsNullOrEmpty(localAr) && !string.IsNullOrEmpty(sourceAr)
            && string.Equals(localAr, sourceAr, StringComparison.OrdinalIgnoreCase);

        var localFr = JoinName(local.FirstNameFr, local.LastNameFr);
        var sourceFr = JoinName(source.FirstNameFr, source.LastNameFr);
        var frMatch = localFr.Length > 0 && sourceFr.Length > 0
            && string.Equals(localFr, sourceFr, StringComparison.OrdinalIgnoreCase);

        return arMatch || frMatch;
    }

    private static string JoinName(string? firstName, string? lastName) =>
        string.Join(' ', new[] { firstName, lastName }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim()));

    private static Employee BuildEmployeeRow(
        Employee source,
        string id,
        string matricule,
        string? formerMatricule,
        string siteId,
        string? departmentId,
        string? workRuleId,
        string? primaryDeviceId) => new()
    {
        Id = id,
        Matricule = matricule,
        FormerMatricule = formerMatricule,
        DevicePin = source.DevicePin,
        FullNameAr = source.FullNameAr,
        FirstNameFr = source.FirstNameFr,
        LastNameFr = source.LastNameFr,
        SiteId = siteId,
        DepartmentId = departmentId,
        JobTitleAr = source.JobTitleAr,
        JobTitleFr = source.JobTitleFr,
        Phone = source.Phone,
        BirthDate = source.BirthDate,
        HireDate = source.HireDate,
        EndDate = source.EndDate,
        WorkRuleId = workRuleId,
        ScheduledWorkDays = source.ScheduledWorkDays,
        BaseSalaryDzd = source.BaseSalaryDzd,
        DailyRateDzd = source.DailyRateDzd,
        HourlyRateDzd = source.HourlyRateDzd,
        OvertimeMultiplier = source.OvertimeMultiplier,
        PaymentAccount = source.PaymentAccount,
        PrimaryDeviceId = primaryDeviceId,
        DevicePrivilege = source.DevicePrivilege,
        CardNumber = source.CardNumber,
        DevicePassword = null,
        FpCount = source.FpCount,
        FaceCount = source.FaceCount,
        StatusNote = source.StatusNote,
        IsArchived = source.IsArchived,
        ArchivedAtUtc = source.ArchivedAtUtc,
        ArchiveReason = source.ArchiveReason,
        ArchivedBy = source.ArchivedBy,
        CreatedAtUtc = source.CreatedAtUtc,
        UpdatedAtUtc = source.UpdatedAtUtc
    };

    private static string? Remap(string? sourceId, IReadOnlyDictionary<string, string> map) =>
        !string.IsNullOrWhiteSpace(sourceId) && map.TryGetValue(sourceId, out var localId) ? localId : null;

    private static bool MatriculeTaken(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string matricule,
        string? excludingId) =>
        connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM Employees WHERE Matricule = @matricule AND (@excludingId IS NULL OR Id <> @excludingId);",
            new { matricule, excludingId },
            transaction) > 0;

    private static bool IdTaken(SqliteConnection connection, SqliteTransaction transaction, string table, string id)
    {
        var sql = table switch
        {
            "Sites" => "SELECT COUNT(*) FROM Sites WHERE Id = @id;",
            "WorkRules" => "SELECT COUNT(*) FROM WorkRules WHERE Id = @id;",
            "Employees" => "SELECT COUNT(*) FROM Employees WHERE Id = @id;",
            "Devices" => "SELECT COUNT(*) FROM Devices WHERE Id = @id;",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Unsupported table.")
        };
        return connection.ExecuteScalar<int>(sql, new { id }, transaction) > 0;
    }

    private static bool SiteExists(SqliteConnection connection, SqliteTransaction transaction, string id) =>
        connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Sites WHERE Id = @id;", new { id }, transaction) > 0;

    private static string UniqueCode(SqliteConnection connection, SqliteTransaction transaction, string table, string baseCode)
    {
        var candidate = baseCode;
        var suffix = 2;
        while (CodeTaken(connection, transaction, table, candidate))
        {
            candidate = $"{baseCode}-{suffix}";
            suffix++;
        }

        return candidate;
    }

    private static bool CodeTaken(SqliteConnection connection, SqliteTransaction transaction, string table, string code)
    {
        var sql = table switch
        {
            "Departments" => "SELECT COUNT(*) FROM Departments WHERE Code = @code;",
            "Employees" => "SELECT COUNT(*) FROM Employees WHERE Matricule = @code;",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "Unsupported table.")
        };
        return connection.ExecuteScalar<int>(sql, new { code }, transaction) > 0;
    }

    private sealed class PunchLinkRow
    {
        public string PunchDedupeKey { get; set; } = string.Empty;
        public string EmployeeId { get; set; } = string.Empty;
        public string ResolvedBy { get; set; } = string.Empty;
        public DateTime ResolvedAtUtc { get; set; }
    }

    private const string SiteInsertSql =
        """
        INSERT INTO Sites (Id, Code, NameAr, NameFr, Address, CountryCode, City, WilayaCode, SiteType,
                           ParentSiteId, IsArchived, ArchivedAtUtc, ArchiveReason, ArchivedBy, CreatedAtUtc)
        VALUES (@Id, @Code, @NameAr, @NameFr, @Address, @CountryCode, @City, @WilayaCode, @SiteType,
                @ParentSiteId, @IsArchived, @ArchivedAtUtc, @ArchiveReason, @ArchivedBy, @CreatedAtUtc);
        """;

    private const string WorkRuleInsertSql =
        """
        INSERT INTO WorkRules (Id, Code, NameAr, NameFr, Mode, MorningStartMin, LunchStartMin, LunchEndMin,
                               EveningEndMin, MorningGraceMinutes, AfternoonGraceMinutes, EarlyLeaveGraceMinutes,
                               AutoDeductLunchBreak, LunchDeductionMinutes, AntiBounceMinutes,
                               StandardDailyTargetMinutes, IsDefault, IsArchived, ArchivedAtUtc, ArchiveReason,
                               ArchivedBy, CreatedAtUtc)
        VALUES (@Id, @Code, @NameAr, @NameFr, @Mode, @MorningStartMin, @LunchStartMin, @LunchEndMin,
                @EveningEndMin, @MorningGraceMinutes, @AfternoonGraceMinutes, @EarlyLeaveGraceMinutes,
                @AutoDeductLunchBreak, @LunchDeductionMinutes, @AntiBounceMinutes,
                @StandardDailyTargetMinutes, @IsDefault, @IsArchived, @ArchivedAtUtc, @ArchiveReason,
                @ArchivedBy, @CreatedAtUtc);
        """;

    private const string DepartmentInsertSql =
        """
        INSERT INTO Departments (Id, Code, NameAr, NameFr, SiteId, ParentDepartmentId, DefaultWorkRuleId,
                                 ManagerNameAr, ManagerNameFr, IsArchived, ArchivedAtUtc, ArchiveReason,
                                 ArchivedBy, CreatedAtUtc)
        VALUES (@Id, @Code, @NameAr, @NameFr, @SiteId, @ParentDepartmentId, @DefaultWorkRuleId,
                @ManagerNameAr, @ManagerNameFr, @IsArchived, @ArchivedAtUtc, @ArchiveReason,
                @ArchivedBy, @CreatedAtUtc);
        """;

    private const string DeviceInsertSql =
        """
        INSERT INTO Devices (Id, Name, IpAddress, Port, CommKey, SerialNumber, ModelName, FirmwareVersion,
                             MacAddress, Platform, SiteId, IsImported, DeviceClock, LastSeenUtc, LastSyncUtc,
                             LastPullUtc, UserCount, FingerCount, FaceCount, PunchCount, IsEnabled, Note,
                             IsArchived, ArchivedAtUtc, ArchiveReason, ArchivedBy, CreatedAtUtc, UpdatedAtUtc)
        VALUES (@Id, @Name, @IpAddress, @Port, @CommKey, @SerialNumber, @ModelName, @FirmwareVersion,
                @MacAddress, @Platform, @SiteId, @IsImported, @DeviceClock, @LastSeenUtc, @LastSyncUtc,
                @LastPullUtc, @UserCount, @FingerCount, @FaceCount, @PunchCount, @IsEnabled, @Note,
                @IsArchived, @ArchivedAtUtc, @ArchiveReason, @ArchivedBy, @CreatedAtUtc, @UpdatedAtUtc);
        """;

    private const string EmployeeInsertSql =
        """
        INSERT INTO Employees (Id, Matricule, FormerMatricule, DevicePin, FullNameAr, FirstNameFr, LastNameFr,
                               SiteId, DepartmentId, JobTitleAr, JobTitleFr, Phone, BirthDate, HireDate, EndDate,
                               WorkRuleId, ScheduledWorkDays, BaseSalaryDzd, DailyRateDzd, HourlyRateDzd,
                               OvertimeMultiplier, PaymentAccount, PrimaryDeviceId, DevicePrivilege, CardNumber,
                               DevicePassword, FpCount, FaceCount, StatusNote, IsArchived, ArchivedAtUtc,
                               ArchiveReason, ArchivedBy, CreatedAtUtc, UpdatedAtUtc)
        VALUES (@Id, @Matricule, @FormerMatricule, @DevicePin, @FullNameAr, @FirstNameFr, @LastNameFr,
                @SiteId, @DepartmentId, @JobTitleAr, @JobTitleFr, @Phone, @BirthDate, @HireDate, @EndDate,
                @WorkRuleId, @ScheduledWorkDays, @BaseSalaryDzd, @DailyRateDzd, @HourlyRateDzd,
                @OvertimeMultiplier, @PaymentAccount, @PrimaryDeviceId, @DevicePrivilege, @CardNumber,
                @DevicePassword, @FpCount, @FaceCount, @StatusNote, @IsArchived, @ArchivedAtUtc,
                @ArchiveReason, @ArchivedBy, @CreatedAtUtc, @UpdatedAtUtc);
        """;

    private const string EmployeeUpdateSql =
        """
        UPDATE Employees SET
            Matricule = @Matricule, FormerMatricule = @FormerMatricule, DevicePin = @DevicePin,
            FullNameAr = @FullNameAr, FirstNameFr = @FirstNameFr, LastNameFr = @LastNameFr,
            SiteId = @SiteId, DepartmentId = @DepartmentId, JobTitleAr = @JobTitleAr, JobTitleFr = @JobTitleFr,
            Phone = @Phone, BirthDate = @BirthDate, HireDate = @HireDate, EndDate = @EndDate,
            WorkRuleId = @WorkRuleId, ScheduledWorkDays = @ScheduledWorkDays, BaseSalaryDzd = @BaseSalaryDzd,
            DailyRateDzd = @DailyRateDzd, HourlyRateDzd = @HourlyRateDzd,
            OvertimeMultiplier = @OvertimeMultiplier, PaymentAccount = @PaymentAccount,
            PrimaryDeviceId = @PrimaryDeviceId, DevicePrivilege = @DevicePrivilege, CardNumber = @CardNumber,
            DevicePassword = NULL, FpCount = @FpCount, FaceCount = @FaceCount, StatusNote = @StatusNote,
            IsArchived = @IsArchived, ArchivedAtUtc = @ArchivedAtUtc, ArchiveReason = @ArchiveReason,
            ArchivedBy = @ArchivedBy, UpdatedAtUtc = @UpdatedAtUtc
        WHERE Id = @Id;
        """;

    private const string PunchInsertSql =
        """
        INSERT OR IGNORE INTO Punches (EmployeeId, DeviceId, DeviceSerial, DevicePin, PunchTimeUtc, PunchTimeLocal,
                                       VerifyMode, PunchState, WorkCode, Source, IsManual, DedupeKey, ReceivedAtUtc, Note)
        VALUES (@EmployeeId, @DeviceId, @DeviceSerial, @DevicePin, @PunchTimeUtc, @PunchTimeLocal,
                @VerifyMode, @PunchState, @WorkCode, @Source, @IsManual, @DedupeKey, @ReceivedAtUtc, @Note);
        """;

    private const string PunchLinkInsertSql =
        """
        INSERT OR IGNORE INTO PunchEmployeeLinks (PunchId, EmployeeId, ResolvedBy, ResolvedAtUtc)
        VALUES (@PunchId, @EmployeeId, @ResolvedBy, @ResolvedAtUtc);
        """;

    private const string AdjustmentInsertSql =
        """
        INSERT INTO AttendanceAdjustments (Id, EmployeeId, WorkDate, Kind, StartLocal, EndLocal,
                                           HoursCreditedMinutes, Reference, Note, CreatedBy, IsArchived,
                                           ArchivedAtUtc, ArchiveReason, ArchivedBy, CreatedAtUtc)
        VALUES (@Id, @EmployeeId, @WorkDate, @Kind, @StartLocal, @EndLocal,
                @HoursCreditedMinutes, @Reference, @Note, @CreatedBy, @IsArchived,
                @ArchivedAtUtc, @ArchiveReason, @ArchivedBy, @CreatedAtUtc);
        """;

    private const string SiteImportInsertSql =
        """
        INSERT INTO SiteImports (Id, PackageId, SourceSiteCode, SourceSiteName, SourceCountry, SourceCity,
                                 ImportedAtUtc, ImportedBy, CountsJson, PackageSha256)
        VALUES (@Id, @PackageId, @SourceSiteCode, @SourceSiteName, @SourceCountry, @SourceCity,
                @ImportedAtUtc, @ImportedBy, @CountsJson, @PackageSha256);
        """;
}
