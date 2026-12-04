using FocusPlus.Application;
using FocusPlus.Application.Services;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Tests;

public sealed class ComplianceServiceTests
{
    [Fact]
    public async Task LeaveBalance_AccruesCompletedMonths_AndSubtractsFullDayLeave()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var service = new ComplianceService(host);

        var employee = new Employee
        {
            Matricule = "LEAVE-1",
            FullNameAr = "موظف عطلة",
            HireDate = new DateTime(2025, 1, 1),
            WorkRuleId = host.Shifts.GetDefault().Id
        };
        host.EmployeeRepo.Upsert(employee);

        host.AdjustmentRepo.Upsert(new AttendanceAdjustment
        {
            EmployeeId = employee.Id,
            WorkDate = new DateTime(2025, 3, 1),
            Kind = AdjustmentKind.AnnualLeave
        });
        host.AdjustmentRepo.Upsert(new AttendanceAdjustment
        {
            EmployeeId = employee.Id,
            WorkDate = new DateTime(2025, 3, 2),
            Kind = AdjustmentKind.AnnualLeave
        });

        var balance = service.GetLeaveBalance(employee.Id, new DateTime(2025, 7, 1));

        Assert.Equal(6, balance.MonthsWorked);
        Assert.Equal(15, balance.AccruedDays);
        Assert.Equal(2, balance.TakenDays);
        Assert.Equal(13, balance.BalanceDays);
        Assert.Equal(30, balance.CapDays);
    }

    [Fact]
    public async Task SaveProfile_AcceptsStricterCap_AndNamesTheInvalidField()
    {
        await using var context = new TestHost();
        var service = new ComplianceService(context.Host);

        var profile = service.GetProfile();
        profile.MaxAnnualLeaveDays = 24;
        var accepted = service.SaveProfile(profile, "tester");
        Assert.True(accepted.Success, accepted.Detail);
        Assert.Equal(24, service.GetProfile().MaxAnnualLeaveDays);

        var invalid = service.GetProfile();
        invalid.DailyHoursLimit = 24;
        var rejected = service.SaveProfile(invalid, "tester");
        Assert.Equal(ErrorCodes.InvalidRange, rejected.ErrorCode);
        Assert.Equal("DailyHoursLimit", rejected.Detail);
    }

    [Fact]
    public async Task SaveProfile_RejectsOutOfRangeHours_AndPersistsValidOnes()
    {
        await using var context = new TestHost();
        var service = new ComplianceService(context.Host);

        var profile = service.GetProfile();
        profile.DailyHoursLimit = 24;
        var rejected = service.SaveProfile(profile, "tester");
        Assert.False(rejected.Success);
        Assert.Equal(ErrorCodes.InvalidRange, rejected.ErrorCode);

        profile.DailyHoursLimit = 12;
        var accepted = service.SaveProfile(profile, "tester");
        Assert.True(accepted.Success);
        Assert.Equal(12, service.GetProfile().DailyHoursLimit);
        Assert.Equal("tester", service.GetProfile().UpdatedBy);
    }

    [Fact]
    public async Task SaveHoliday_RejectsDuplicateDate_AcceptsDistinct_AndDeletes()
    {
        await using var context = new TestHost();
        var service = new ComplianceService(context.Host);

        var first = new PublicHoliday
        {
            CountryCode = "DZ",
            NameAr = "عطلة اختبار",
            NameFr = "Fête de test",
            HolidayDate = new DateTime(2026, 12, 31),
            IsRecurringYearly = false
        };
        Assert.True(service.SaveHoliday(first, "tester").Success);

        var duplicate = new PublicHoliday
        {
            CountryCode = "DZ",
            NameAr = "مكرر",
            NameFr = "Doublon",
            HolidayDate = new DateTime(2026, 12, 31),
            IsRecurringYearly = false
        };
        var rejected = service.SaveHoliday(duplicate, "tester");
        Assert.False(rejected.Success);
        Assert.Equal(ErrorCodes.DuplicateCode, rejected.ErrorCode);

        var distinct = new PublicHoliday
        {
            CountryCode = "DZ",
            NameAr = "عطلة ثانية",
            NameFr = "Deuxième fête",
            HolidayDate = new DateTime(2027, 1, 2),
            IsRecurringYearly = false
        };
        Assert.True(service.SaveHoliday(distinct, "tester").Success);

        Assert.True(service.DeleteHoliday(first.Id, "tester").Success);
        Assert.DoesNotContain(service.GetHolidays(), h => h.Id == first.Id);
        Assert.Contains(service.GetHolidays(), h => h.Id == distinct.Id);
    }

    [Fact]
    public async Task Snapshot_OnAFreshHost_IsEmptyAndUndeclared()
    {
        await using var context = new TestHost();
        var service = new ComplianceService(context.Host);

        var snapshot = service.GetSnapshot();

        Assert.False(string.IsNullOrWhiteSpace(snapshot.ControllerName));
        Assert.Equal(0, snapshot.Employees);
        Assert.Equal(0, snapshot.ArchivedEmployees);
        Assert.Equal(0, snapshot.Punches);
        Assert.Equal(0, snapshot.Devices);
        Assert.Equal(0, snapshot.Adjustments);
        Assert.Equal(0, snapshot.BiometricTemplates);
        Assert.Equal(0, snapshot.PunchesBeyondRetention);
        Assert.Null(snapshot.OldestPunchUtc);
        Assert.False(snapshot.AnpdpDeclared);
    }

    [Fact]
    public async Task Snapshot_CountsRealData_AndFlagsPunchesBeyondRetention()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var service = new ComplianceService(host);

        var employee = new Employee
        {
            Matricule = "SNAP-1",
            DevicePin = "9001",
            FullNameAr = "موظف إحصاء",
            FpCount = 2,
            FaceCount = 1
        };
        host.EmployeeRepo.Upsert(employee);

        var device = new Device { Name = "Terminal", IpAddress = "10.0.0.1", SerialNumber = "SNAP-SERIAL" };
        host.DeviceRepo.Upsert(device);

        var old = DateTime.UtcNow.AddMonths(-100);
        var recent = DateTime.UtcNow.AddDays(-1);
        host.PunchRepo.InsertBatch(
        [
            MakePunch("9001", old, "SNAP-SERIAL"),
            MakePunch("9001", recent, "SNAP-SERIAL")
        ]);

        var snapshot = service.GetSnapshot();

        Assert.Equal(1, snapshot.Employees);
        Assert.Equal(0, snapshot.ArchivedEmployees);
        Assert.Equal(2, snapshot.Punches);
        Assert.Equal(1, snapshot.Devices);
        Assert.Equal(3, snapshot.BiometricTemplates);
        Assert.Equal(1, snapshot.PunchesBeyondRetention);
        Assert.NotNull(snapshot.OldestPunchUtc);
    }

    [Fact]
    public async Task ExportRegisterCsv_WritesBomFreeUtf8_WithTheDeclarationSection()
    {
        await using var context = new TestHost();
        var service = new ComplianceService(context.Host);
        var path = Path.Combine(context.DataDirectory, "compliance-register.csv");

        var returned = service.ExportRegisterCsv(path, arabic: false, "tester");

        Assert.Equal(Path.GetFullPath(path), returned);
        Assert.True(File.Exists(path));

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "Compliance CSV must not start with a UTF-8 BOM.");
        Assert.Equal((byte)'S', bytes[0]);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("Section;Field;Value", text);
        Assert.Contains("ANPDP", text);
        Assert.Contains("Declaration status", text);
    }

    private static Punch MakePunch(string pin, DateTime utc, string serial) => new()
    {
        DevicePin = pin,
        DeviceSerial = serial,
        PunchTimeUtc = DateTime.SpecifyKind(utc, DateTimeKind.Utc),
        PunchTimeLocal = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime(),
        DedupeKey = DeviceService.BuildDedupeKey(serial, pin, utc),
        Source = PunchSource.Device
    };
}
