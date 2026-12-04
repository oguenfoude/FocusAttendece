using System.Text.Json;
using Dapper;
using FocusPlus.Domain;
using FocusPlus.Domain.Consolidation;
using FocusPlus.Domain.Entities;
using FocusPlus.Data;
using FocusPlus.Data.Consolidation;

namespace FocusPlus.Tests;

/// <summary>Export/import of a branch snapshot: secret stripping, merge order, idempotency and collisions.</summary>
public sealed class ConsolidationStoreTests
{
    [Fact]
    public async Task Export_StripsSecrets_AndOrdersDeterministically()
    {
        await using var context = new TestHost();
        var source = SeedSourceBranch(context);
        var store = new ConsolidationStore(context.Host.Db);

        var first = store.Export(source.Site.Id, "1.1.0", null, null);
        var second = store.Export(source.Site.Id, "1.1.0", null, null);

        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));

        var device = Assert.Single(first.Devices);
        Assert.Equal(0, device.CommKey);
        Assert.Equal(string.Empty, device.IpAddress);
        Assert.Equal("SN-A", device.SerialNumber);
        Assert.False(device.IsEnabled);

        var employee = Assert.Single(first.Employees);
        Assert.Null(employee.DevicePassword);

        Assert.Equal(2, first.Punches.Count);
        Assert.Single(first.Adjustments);
        Assert.Equal("MSL-02", first.SourceSite.Code);
        Assert.Equal(first.Counts.Total, first.Counts.Sites + first.Counts.Departments + first.Counts.WorkRules
            + first.Counts.Employees + first.Counts.Devices + first.Counts.Punches
            + first.Counts.PunchLinks + first.Counts.Adjustments);
    }

    [Fact]
    public async Task Export_WindowUsesLocalCalendarDates_ForPunchesAndAdjustments()
    {
        await using var context = new TestHost();
        var source = SeedSourceBranch(context);
        var store = new ConsolidationStore(context.Host.Db);
        var localDay = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc);

        // Night-shift edge: stored on 2026-02-01 UTC, but worked on the local calendar day
        // requested by the operator. A UTC-date filter would lose this real scan.
        var edgeUtc = new DateTime(2026, 2, 1, 23, 30, 0, DateTimeKind.Utc);
        context.Host.PunchRepo.InsertBatch(
        [
            new Punch
            {
                EmployeeId = source.Employee.Id,
                DeviceId = source.Device.Id,
                DeviceSerial = "SN-A",
                DevicePin = "1001",
                PunchTimeUtc = edgeUtc,
                PunchTimeLocal = edgeUtc.AddHours(1),
                VerifyMode = 1,
                PunchState = 0,
                Source = PunchSource.Device,
                ReceivedAtUtc = edgeUtc.AddSeconds(5),
                DedupeKey = "SN-A|1001|2026-02-01T23:30:00Z"
            }
        ]);

        var included = store.Export(source.Site.Id, "1.1.0", localDay, localDay);
        Assert.Equal(3, included.Punches.Count);
        Assert.Contains(included.Punches, p => p.DedupeKey == "SN-A|1001|2026-02-01T23:30:00Z");
        Assert.Single(included.Adjustments);

        // Under the old UTC-date filter this punch belonged to 2026-02-01 and would have
        // been exported on the previous day instead of the day it was actually worked.
        var previousDay = store.Export(source.Site.Id, "1.1.0", localDay.AddDays(-1), localDay.AddDays(-1));
        Assert.Empty(previousDay.Punches);

        var nextDay = store.Export(source.Site.Id, "1.1.0", localDay.AddDays(1), localDay.AddDays(1));
        Assert.Empty(nextDay.Punches);
        Assert.Empty(nextDay.Adjustments);
    }

    [Fact]
    public async Task Apply_InsertsBranchData_IntoHq()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var result = new ConsolidationStore(target.Host.Db)
            .Apply(envelope, "pkg-branch", "sha-branch", "tester", commit: true);

        Assert.False(result.AlreadyImported);
        Assert.Equal(1, result.Inserted.Sites);
        Assert.Equal(1, result.Inserted.Employees);
        Assert.DoesNotContain(result.Conflicts, conflict => conflict.Entity == "Employee");

        var importedSite = Assert.Single(target.Host.Sites.GetAll(), site => site.Code == "MSL-02");
        Assert.Equal(SiteType.Branch, importedSite.SiteType);
        Assert.Equal("DZ", importedSite.CountryCode);
        Assert.Equal("M'Sila", importedSite.City);

        var importedEmployee = Assert.Single(
            target.Host.EmployeeRepo.GetAll(includeArchived: true),
            employee => employee.Matricule == "1001");
        Assert.Equal(importedSite.Id, importedEmployee.SiteId);
        Assert.Null(importedEmployee.DevicePassword);

        Assert.Equal(2, target.Host.PunchRepo.CountAll());

        var adjustments = target.Host.AdjustmentRepo.GetForEmployee(
            importedEmployee.Id,
            new DateTime(2026, 2, 1),
            new DateTime(2026, 2, 28));
        Assert.Single(adjustments);

        using var connection = target.Host.Db.Open();
        Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM pragma_foreign_key_check;"));
        Assert.Equal(1, connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM SiteImports WHERE PackageId = 'pkg-branch';"));
    }

    [Fact]
    public async Task Apply_IsIdempotent_ByPackageId()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var store = new ConsolidationStore(target.Host.Db);
        store.Apply(envelope, "pkg-once", "sha-once", "tester", commit: true);

        var before = TableCounts(target.Host.Db);
        var importsBefore = SiteImportCount(target.Host.Db);

        var second = store.Apply(envelope, "pkg-once", "sha-once", "tester", commit: true);

        Assert.True(second.AlreadyImported);
        Assert.Equal(0, second.Inserted.Total);
        Assert.Empty(second.Conflicts);
        Assert.Equal(before, TableCounts(target.Host.Db));
        Assert.Equal(importsBefore, SiteImportCount(target.Host.Db));
        Assert.True(store.IsImported("pkg-once"));
    }

    [Fact]
    public async Task Apply_DryRun_WritesNothing()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var store = new ConsolidationStore(target.Host.Db);

        var before = TableCounts(target.Host.Db);
        var importsBefore = SiteImportCount(target.Host.Db);

        var result = store.Apply(envelope, "pkg-dry", "sha-dry", "tester", commit: false);

        Assert.False(result.AlreadyImported);
        Assert.Equal(1, result.Inserted.Sites);
        Assert.Equal(2, result.Inserted.Punches);
        Assert.Equal(before, TableCounts(target.Host.Db));
        Assert.Equal(importsBefore, SiteImportCount(target.Host.Db));
        Assert.False(store.IsImported("pkg-dry"));
    }

    [Fact]
    public async Task Apply_RenamesCollidingMatricule_AndPreservesFormer()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var hq = Assert.Single(target.Host.Sites.GetAll());
        target.Host.EmployeeRepo.Upsert(new Employee
        {
            Matricule = "1001",
            FirstNameFr = "Karim",
            LastNameFr = "Haddad",
            FullNameAr = "كريم حداد",
            BirthDate = new DateTime(1985, 1, 1),
            SiteId = hq.Id
        });

        var result = new ConsolidationStore(target.Host.Db)
            .Apply(envelope, "pkg-rename-employee", "sha", "tester", commit: true);

        var renamed = Assert.Single(
            target.Host.EmployeeRepo.GetAll(includeArchived: true),
            employee => employee.Matricule == "MSL-02-1001");
        Assert.Equal("1001", renamed.FormerMatricule);
        Assert.Contains(result.Conflicts, conflict =>
            conflict.Entity == "Employee"
            && conflict.Key == "1001"
            && conflict.Action == "renamed"
            && conflict.Detail == "MSL-02-1001");
    }

    [Fact]
    public async Task Apply_RenamesCollidingDepartmentCode()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var hq = Assert.Single(target.Host.Sites.GetAll());
        target.Host.Departments.Upsert(new Department
        {
            Code = "SRV-01",
            NameAr = "مصلحة رئيسية",
            NameFr = "Service siège",
            SiteId = hq.Id
        });

        var result = new ConsolidationStore(target.Host.Db)
            .Apply(envelope, "pkg-rename-department", "sha", "tester", commit: true);

        var importedSite = Assert.Single(target.Host.Sites.GetAll(), site => site.Code == "MSL-02");
        var renamed = Assert.Single(
            target.Host.Departments.GetAll(includeArchived: true),
            department => department.Code == "MSL-02-SRV-01");
        Assert.Equal(importedSite.Id, renamed.SiteId);
        Assert.Contains(result.Conflicts, conflict =>
            conflict.Entity == "Department"
            && conflict.Key == "SRV-01"
            && conflict.Action == "renamed"
            && conflict.Detail == "MSL-02-SRV-01");
    }

    [Fact]
    public async Task Apply_SkipsDuplicateDeviceSerial()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var hq = Assert.Single(target.Host.Sites.GetAll());
        target.Host.DeviceRepo.Upsert(new Device
        {
            Name = "Terminal existant",
            IpAddress = "10.0.0.5",
            Port = 4370,
            SerialNumber = "SN-A",
            SiteId = hq.Id
        });

        var devicesBefore = DeviceCount(target.Host.Db);

        var result = new ConsolidationStore(target.Host.Db)
            .Apply(envelope, "pkg-device", "sha", "tester", commit: true);

        Assert.Equal(0, result.Inserted.Devices);
        Assert.Equal(1, result.Skipped.Devices);
        Assert.Equal(devicesBefore, DeviceCount(target.Host.Db));
        Assert.Equal("10.0.0.5", target.Host.DeviceRepo.GetBySerial("SN-A")!.IpAddress);
    }

    [Fact]
    public async Task Apply_DeduplicatesPunches_ByDedupeKey()
    {
        await using var sourceContext = new TestHost();
        var source = SeedSourceBranch(sourceContext);
        var envelope = new ConsolidationStore(sourceContext.Host.Db).Export(source.Site.Id, "1.1.0", null, null);

        await using var target = new TestHost();
        var store = new ConsolidationStore(target.Host.Db);

        var first = store.Apply(envelope, "pkg-punch-a", "sha-a", "tester", commit: true);
        Assert.Equal(2, first.Inserted.Punches);

        var punchCountAfterFirst = target.Host.PunchRepo.CountAll();

        var second = store.Apply(envelope, "pkg-punch-b", "sha-b", "tester", commit: true);

        Assert.Equal(0, second.Inserted.Punches);
        Assert.Equal(2, second.Skipped.Punches);
        Assert.Equal(punchCountAfterFirst, target.Host.PunchRepo.CountAll());
        Assert.Equal(2, target.Host.PunchRepo.CountAll());
    }

    // ---- fixtures -----------------------------------------------------------------------

    private sealed record SourceFixture(
        Site Site,
        Department Department,
        Employee Employee,
        Device Device,
        AttendanceAdjustment Adjustment);

    private static SourceFixture SeedSourceBranch(TestHost context)
    {
        var site = Assert.Single(context.Host.Sites.GetAll());
        site.Code = "MSL-02";
        site.SiteType = SiteType.Branch;
        site.CountryCode = "DZ";
        site.City = "M'Sila";
        context.Host.Sites.Upsert(site);

        var department = new Department
        {
            Code = "SRV-01",
            NameAr = "مصلحة الاختبار",
            NameFr = "Service Test",
            SiteId = site.Id
        };
        context.Host.Departments.Upsert(department);

        var employee = new Employee
        {
            Matricule = "1001",
            DevicePin = "1001",
            FirstNameFr = "Ali",
            LastNameFr = "Benali",
            FullNameAr = "علي بن علي",
            BirthDate = new DateTime(1990, 5, 4),
            SiteId = site.Id,
            DepartmentId = department.Id
        };
        context.Host.EmployeeRepo.Upsert(employee);

        var device = new Device
        {
            Name = "Terminal branche",
            IpAddress = "192.168.10.11",
            Port = 4370,
            CommKey = 12345,
            SerialNumber = "SN-A",
            ModelName = "ZK-F18",
            FirmwareVersion = "6.60",
            MacAddress = "00:17:61:AA:BB:CC",
            SiteId = site.Id,
            IsEnabled = true
        };
        context.Host.DeviceRepo.Upsert(device);

        var morning = new DateTime(2026, 2, 2, 8, 0, 0, DateTimeKind.Utc);
        context.Host.PunchRepo.InsertBatch(
        [
            new Punch
            {
                EmployeeId = employee.Id,
                DeviceId = device.Id,
                DeviceSerial = "SN-A",
                DevicePin = "1001",
                PunchTimeUtc = morning,
                PunchTimeLocal = morning.AddHours(1),
                VerifyMode = 1,
                PunchState = 0,
                Source = PunchSource.Device,
                ReceivedAtUtc = morning.AddSeconds(5),
                DedupeKey = "SN-A|1001|2026-02-02T08:00:00Z"
            },
            new Punch
            {
                EmployeeId = employee.Id,
                DeviceId = device.Id,
                DeviceSerial = "SN-A",
                DevicePin = "1001",
                PunchTimeUtc = morning.AddHours(9),
                PunchTimeLocal = morning.AddHours(10),
                VerifyMode = 1,
                PunchState = 1,
                Source = PunchSource.Device,
                ReceivedAtUtc = morning.AddHours(9).AddSeconds(5),
                DedupeKey = "SN-A|1001|2026-02-02T17:00:00Z"
            }
        ]);

        var adjustment = new AttendanceAdjustment
        {
            EmployeeId = employee.Id,
            WorkDate = morning.Date,
            Kind = AdjustmentKind.Mission,
            StartLocal = morning.AddHours(2),
            EndLocal = morning.AddHours(3),
            HoursCreditedMinutes = 60,
            Reference = "MIS-001",
            CreatedBy = "tester"
        };
        context.Host.AdjustmentRepo.Upsert(adjustment);

        return new SourceFixture(site, department, employee, device, adjustment);
    }

    private static (
        int Sites,
        int Departments,
        int WorkRules,
        int Employees,
        int Devices,
        int Punches,
        int PunchLinks,
        int Adjustments,
        int SiteImports) TableCounts(Database factory)
    {
        using var connection = factory.Open();
        return (
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Sites;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Departments;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM WorkRules;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Employees;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Devices;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Punches;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM PunchEmployeeLinks;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM AttendanceAdjustments;"),
            connection.ExecuteScalar<int>("SELECT COUNT(*) FROM SiteImports;"));
    }

    private static int SiteImportCount(Database factory)
    {
        using var connection = factory.Open();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM SiteImports;");
    }

    private static int DeviceCount(Database factory)
    {
        using var connection = factory.Open();
        return connection.ExecuteScalar<int>("SELECT COUNT(*) FROM Devices;");
    }
}
