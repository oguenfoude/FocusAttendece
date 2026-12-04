using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FocusPlus.Application;
using FocusPlus.Application.Services;
using FocusPlus.Data;
using FocusPlus.Data.Consolidation;
using FocusPlus.Domain;
using FocusPlus.Domain.Consolidation;
using FocusPlus.Domain.Entities;
using Dapper;

namespace FocusPlus.Tests;

/// <summary>Encrypted .fpcpkg container: format, atomic export, secret stripping, import and failures.</summary>
public sealed class PackageServiceTests
{
    private const string Passphrase = "correct-horse-battery";

    [Fact]
    public async Task Export_ThenInspect_RoundTripsEnvelope()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));

        var exported = service.Export(envelope, Passphrase, path);
        Assert.True(exported.Success, exported.Detail);
        var info = Assert.IsType<PackageInfo>(exported.Value);

        var inspected = service.Inspect(path, Passphrase);
        Assert.True(inspected.Success, inspected.Detail);
        var roundTripped = Assert.IsType<PackageInfo>(inspected.Value);

        Assert.Equal(info.PackageId, roundTripped.PackageId);
        Assert.Equal(envelope.Counts, roundTripped.Counts);
        Assert.Equal(1, roundTripped.FormatVersion);
        Assert.Equal("MSL-02", roundTripped.SourceSiteCode);
    }

    [Fact]
    public async Task Export_IsDeterministic_InPackageId_ButNotBytes()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var firstPath = temp.File("first.fpcpkg");
        var secondPath = temp.File("second.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));

        var first = service.Export(envelope, Passphrase, firstPath);
        var second = service.Export(envelope, Passphrase, secondPath);

        Assert.True(first.Success, first.Detail);
        Assert.True(second.Success, second.Detail);
        Assert.Equal(first.Value!.PackageId, second.Value!.PackageId);
        Assert.NotEqual(first.Value.PackageSha256, second.Value.PackageSha256);
        Assert.Equal("FPCPKG1", Encoding.ASCII.GetString(File.ReadAllBytes(firstPath), 0, 7));
        Assert.Equal("FPCPKG1", Encoding.ASCII.GetString(File.ReadAllBytes(secondPath), 0, 7));
    }

    [Fact]
    public async Task Export_StripsSecrets()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));

        var exported = service.Export(envelope, Passphrase, path);
        Assert.True(exported.Success, exported.Detail);

        await using var target = new TestHost();
        var imported = new PackageService(new ConsolidationStore(target.Host.Db))
            .Import(path, Passphrase, "tester", commit: true);

        Assert.True(imported.Success, imported.Detail);

        var device = Assert.Single(target.Host.DeviceRepo.GetAll(includeArchived: true));
        Assert.Equal(0, device.CommKey);
        Assert.Equal(string.Empty, device.IpAddress);

        var employee = Assert.Single(target.Host.EmployeeRepo.GetAll(includeArchived: true));
        Assert.Null(employee.DevicePassword);
    }

    [Fact]
    public async Task Inspect_WrongPassphrase_ReturnsPackageWrongPassphrase()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        Assert.True(service.Export(envelope, Passphrase, path).Success);

        var inspected = service.Inspect(path, "definitely-wrong-passphrase");

        Assert.False(inspected.Success);
        Assert.Equal(ErrorCodes.PackageWrongPassphrase, inspected.ErrorCode);
    }

    [Fact]
    public async Task Inspect_TamperedCiphertext_ReturnsPackageWrongPassphrase()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        Assert.True(service.Export(envelope, Passphrase, path).Success);

        var bytes = File.ReadAllBytes(path);
        var ciphertextLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(43, 4));
        var offset = 47 + (int)(ciphertextLength / 2);
        bytes[offset] ^= 0xFF;
        File.WriteAllBytes(path, bytes);

        var inspected = service.Inspect(path, Passphrase);

        Assert.False(inspected.Success);
        Assert.Equal(ErrorCodes.PackageWrongPassphrase, inspected.ErrorCode);
    }

    [Fact]
    public async Task Inspect_TruncatedFile_ReturnsPackageInvalid()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        Assert.True(service.Export(envelope, Passphrase, path).Success);

        File.WriteAllBytes(path, File.ReadAllBytes(path)[..40]);

        var inspected = service.Inspect(path, Passphrase);

        Assert.False(inspected.Success);
        Assert.Equal(ErrorCodes.PackageInvalid, inspected.ErrorCode);
    }

    [Fact]
    public async Task Inspect_BadMagic_ReturnsPackageInvalid()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        Assert.True(service.Export(envelope, Passphrase, path).Success);

        var bytes = File.ReadAllBytes(path);
        bytes[0] = (byte)'X';
        File.WriteAllBytes(path, bytes);

        var inspected = service.Inspect(path, Passphrase);

        Assert.False(inspected.Success);
        Assert.Equal(ErrorCodes.PackageInvalid, inspected.ErrorCode);
    }

    [Fact]
    public async Task Export_RejectsShortPassphrase()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));

        var exported = service.Export(envelope, "1234567", path);

        Assert.False(exported.Success);
        Assert.Equal(ErrorCodes.ValidationFailed, exported.ErrorCode);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Import_CommitsIntoEmptyHost()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var exported = new PackageService(new ConsolidationStore(source.Host.Db))
            .Export(envelope, Passphrase, path);
        Assert.True(exported.Success, exported.Detail);

        await using var target = new TestHost();
        var store = new ConsolidationStore(target.Host.Db);
        var before = TableCounts(target.Host.Db);

        var imported = new PackageService(store).Import(path, Passphrase, "tester", commit: true);

        Assert.True(imported.Success, imported.Detail);
        Assert.False(imported.Value!.AlreadyImported);
        Assert.Equal(1, imported.Value.Inserted.Sites);
        Assert.Equal(2, imported.Value.Inserted.Punches);

        var after = TableCounts(target.Host.Db);
        Assert.True(after.Employees > before.Employees);
        Assert.True(after.Punches > before.Punches);
        Assert.Equal(before.SiteImports + 1, after.SiteImports);

        var siteImport = Assert.Single(target.Host.SiteImports.GetAll());
        Assert.Equal(exported.Value!.PackageId, siteImport.PackageId);
        Assert.Equal(exported.Value.PackageSha256, siteImport.PackageSha256);

        Assert.Equal(2, target.Host.PunchRepo.CountAll());
        Assert.Single(target.Host.EmployeeRepo.GetAll(includeArchived: true));
    }

    [Fact]
    public async Task Import_DryRun_WritesNothing()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        var exported = service.Export(envelope, Passphrase, path);
        Assert.True(exported.Success, exported.Detail);

        await using var target = new TestHost();
        var store = new ConsolidationStore(target.Host.Db);
        var before = TableCounts(target.Host.Db);

        var imported = new PackageService(store).Import(path, Passphrase, "tester", commit: false);

        Assert.True(imported.Success, imported.Detail);
        Assert.Equal(1, imported.Value!.Inserted.Sites);
        Assert.Equal(before, TableCounts(target.Host.Db));
        Assert.Empty(target.Host.SiteImports.GetAll());
        Assert.False(store.IsImported(exported.Value!.PackageId));
    }

    [Fact]
    public async Task Import_MapsDatabaseFailures_ToPackageInvalid_AndRollsBack()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        var broken = envelope with
        {
            Adjustments =
            [
                new AttendanceAdjustment
                {
                    Id = null!,
                    EmployeeId = envelope.Employees[0].Id,
                    WorkDate = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc),
                    Kind = AdjustmentKind.OtherLeave,
                    HoursCreditedMinutes = 60
                }
            ]
        };

        using var temp = new TempDirectory();
        var path = temp.File("broken.fpcpkg");
        var exported = new PackageService(new ConsolidationStore(source.Host.Db))
            .Export(broken, Passphrase, path);
        Assert.True(exported.Success, exported.Detail);

        await using var target = new TestHost();
        var before = TableCounts(target.Host.Db);
        var imported = new PackageService(new ConsolidationStore(target.Host.Db))
            .Import(path, Passphrase, "tester", commit: true);

        Assert.False(imported.Success);
        Assert.Equal(ErrorCodes.PackageInvalid, imported.ErrorCode);
        Assert.Equal(before, TableCounts(target.Host.Db));
    }

    [Fact]
    public async Task Import_Twice_IsIdempotent()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        Assert.True(service.Export(envelope, Passphrase, path).Success);

        await using var target = new TestHost();
        var targetService = new PackageService(new ConsolidationStore(target.Host.Db));

        var first = targetService.Import(path, Passphrase, "tester", commit: true);
        Assert.True(first.Success, first.Detail);
        Assert.False(first.Value!.AlreadyImported);

        var countsAfterFirst = TableCounts(target.Host.Db);

        var second = targetService.Import(path, Passphrase, "tester", commit: true);

        Assert.True(second.Success, second.Detail);
        Assert.True(second.Value!.AlreadyImported);
        Assert.Equal(0, second.Value.Inserted.Total);
        Assert.Equal(countsAfterFirst, TableCounts(target.Host.Db));
    }

    [Fact]
    public async Task Export_UnicodePassphrase_RoundTrips()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));
        const string unicodePassphrase = "كلمةالسر🔐🔑";

        var exported = service.Export(envelope, unicodePassphrase, path);
        Assert.True(exported.Success, exported.Detail);

        var inspected = service.Inspect(path, unicodePassphrase);

        Assert.True(inspected.Success, inspected.Detail);
        Assert.Equal(exported.Value!.PackageId, inspected.Value!.PackageId);
    }

    [Fact]
    public async Task Export_OverwritesExistingFile_Atomically()
    {
        await using var source = new TestHost();
        var envelope = BuildBranchEnvelope(source);
        using var temp = new TempDirectory();
        var path = temp.File("branch.fpcpkg");
        var service = new PackageService(new ConsolidationStore(source.Host.Db));

        var first = service.Export(envelope, Passphrase, path);
        Assert.True(first.Success, first.Detail);
        var second = service.Export(envelope, Passphrase, path);

        Assert.True(second.Success, second.Detail);
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(first.Value!.PackageId, second.Value!.PackageId);
        Assert.True(service.Inspect(path, Passphrase).Success);
    }

    // ---- fixtures -----------------------------------------------------------------------

    private static ConsolidationEnvelope BuildBranchEnvelope(TestHost context)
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
            BirthDate = new DateTime(1990, 5, 4, 0, 0, 0, DateTimeKind.Utc),
            SiteId = site.Id,
            DepartmentId = department.Id,
            DevicePassword = "secret"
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

        return new ConsolidationStore(context.Host.Db).Export(site.Id, "1.1.0", null, null);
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "focus-package-tests",
                Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best effort; the OS reclaims the temp folder.
            }
            catch (UnauthorizedAccessException)
            {
                // Same.
            }
        }
    }
}
