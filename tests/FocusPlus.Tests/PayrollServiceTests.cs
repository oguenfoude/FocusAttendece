using System.Text;
using FocusPlus.Application;
using FocusPlus.Application.Services;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;
using FocusPlus.Domain.Payroll;

namespace FocusPlus.Tests;

public sealed class PayrollServiceTests
{
    private static readonly DateTime Sunday = new(2026, 11, 15);
    private static readonly DateTime Monday = Sunday.AddDays(1);
    private static readonly DateTime Tuesday = Sunday.AddDays(2);
    private static readonly DateTime Wednesday = Sunday.AddDays(3);
    private static readonly DateTime Thursday = Sunday.AddDays(4);
    private static readonly DateTime Friday = Sunday.AddDays(5);
    private static readonly DateTime Saturday = Sunday.AddDays(6);

    [Fact]
    public async Task Calculate_FullWeek_MatchesAttendanceMinutes()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-001", "9101");

        AddDay(host, employee, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));
        AddDay(host, employee, Monday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));
        AddDay(host, employee, Tuesday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));
        AddDay(host, employee, Wednesday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));
        AddDay(host, employee, Thursday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));

        var sheet = new PayrollService(host).Calculate(new PayrollQuery { From = Sunday, To = Thursday });

        var line = Assert.Single(sheet.Lines);
        Assert.Equal(2250, line.RegularMinutes);
        Assert.Equal(0, line.OvertimeMinutes);
        Assert.Equal(18750.00m, line.BasePay);
        Assert.Equal(0.00m, line.OvertimePay);
        Assert.Equal(18750.00m, line.NetPay);
        Assert.Equal(1, sheet.EmployeeCount);
    }

    [Fact]
    public async Task Calculate_AppliesOvertimeMultiplierFloor()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-002", "9102", overtimeMultiplier: 1.0m);

        AddDay(host, employee, Saturday, new TimeSpan(9, 0, 0), new TimeSpan(13, 0, 0));

        var line = Assert.Single(new PayrollService(host)
            .Calculate(new PayrollQuery { From = Saturday, To = Saturday }).Lines);

        Assert.Equal(240, line.OvertimeMinutes);
        Assert.Equal(1.5m, line.EffectiveOvertimeMultiplier);
        Assert.Equal(3000.00m, line.OvertimePay);
        Assert.Equal(3000.00m, line.NetPay);
    }

    [Fact]
    public async Task Calculate_PaysExitPermit_AndDoesNotDeductIt()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-003", "9103");

        AddDay(host, employee, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0));
        Assert.True(host.Attendance.AddException(
            employee.Id,
            AdjustmentKind.ExitPermit,
            Sunday,
            Sunday.AddHours(14),
            Sunday.AddHours(16),
            120,
            "BP-001",
            "Exit permit",
            "tester").Success);

        var line = Assert.Single(new PayrollService(host)
            .Calculate(new PayrollQuery { From = Sunday, To = Sunday }).Lines);

        Assert.Equal(120, line.ExitPermitMinutes);
        Assert.Equal(3000.00m, line.BasePay);
        Assert.Equal(0.00m, line.LateEarlyDeduction);
        Assert.Equal(3000.00m, line.NetPay);
    }

    [Fact]
    public async Task Calculate_CountsMissionAndLeaveBreakdown()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-004", "9104");

        Assert.True(host.Attendance.AddException(
            employee.Id,
            AdjustmentKind.Mission,
            Monday,
            Monday.AddHours(8),
            Monday.AddHours(11),
            0,
            "OM-001",
            "Mission",
            "tester").Success);
        Assert.True(host.Attendance.AddException(
            employee.Id,
            AdjustmentKind.AnnualLeave,
            Tuesday,
            null,
            null,
            0,
            "CA-001",
            "Annual leave",
            "tester").Success);

        var line = Assert.Single(new PayrollService(host)
            .Calculate(new PayrollQuery { From = Monday, To = Tuesday }).Lines);

        Assert.Equal(180, line.MissionMinutes);
        Assert.Equal(450, line.LeaveMinutes);
        Assert.Equal(5250.00m, line.BasePay);
    }

    [Fact]
    public async Task Calculate_DeductsLateAndEarly()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-005", "9105");

        AddDay(host, employee, Sunday, new TimeSpan(8, 20, 0), new TimeSpan(16, 0, 0));

        var line = Assert.Single(new PayrollService(host)
            .Calculate(new PayrollQuery { From = Sunday, To = Sunday }).Lines);

        Assert.Equal(400, line.RegularMinutes);
        Assert.Equal(5, line.LateMinutes);
        Assert.Equal(25, line.EarlyLeaveMinutes);
        Assert.Equal(250.00m, line.LateEarlyDeduction);
        Assert.Equal(3333.33m, line.BasePay);
        Assert.Equal(3083.33m, line.NetPay);
    }

    [Fact]
    public async Task Calculate_RestDayUsesRestDayMultiplier()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-006", "9106", overtimeMultiplier: 1.0m);

        AddDay(host, employee, Friday, new TimeSpan(9, 0, 0), new TimeSpan(13, 0, 0));

        var line = Assert.Single(new PayrollService(host)
            .Calculate(new PayrollQuery { From = Friday, To = Friday }).Lines);

        Assert.Equal(1, line.RestDaysWorked);
        Assert.Equal(240, line.RestDayOvertimeMinutes);
        Assert.Equal(3000.00m, line.OvertimePay);
    }

    [Fact]
    public async Task Calculate_HolidayWork_UsesHolidayMultiplier_OnAllEffectiveMinutes()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-007", "9107");

        host.Holidays.Upsert(new PublicHoliday
        {
            CountryCode = "DZ",
            NameAr = "عطلة اختبار",
            NameFr = "Fête de test",
            HolidayDate = Wednesday,
            IsRecurringYearly = false,
            IsPaid = true
        });
        AddDay(host, employee, Wednesday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));

        var line = Assert.Single(new PayrollService(host)
            .Calculate(new PayrollQuery { From = Wednesday, To = Wednesday }).Lines);

        Assert.Equal(450, line.HolidayWorkedMinutes);
        Assert.Equal(3750.00m, line.BasePay);
        Assert.Equal(1875.00m, line.OvertimePay);
        Assert.Equal(5625.00m, line.NetPay);
    }

    [Fact]
    public async Task Calculate_FiltersBySiteAndCity()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var firstSite = AddSite(host, "PAY-S1", "Site Un", "M'Sila");
        var secondSite = AddSite(host, "PAY-S2", "Site Deux", "Bou Saada");
        var first = AddEmployee(host, "PAY-008", "9108", firstSite.Id);
        var second = AddEmployee(host, "PAY-009", "9109", secondSite.Id);

        AddDay(host, first, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(16, 30, 0));
        AddDay(host, second, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(16, 30, 0));

        var service = new PayrollService(host);
        var bySite = service.Calculate(new PayrollQuery { From = Sunday, To = Sunday, SiteId = firstSite.Id });
        Assert.Equal(first.Id, Assert.Single(bySite.Lines).Employee.Id);

        var byCity = service.Calculate(new PayrollQuery { From = Sunday, To = Sunday, City = "M'Sila" });
        Assert.Equal(first.Id, Assert.Single(byCity.Lines).Employee.Id);
    }

    [Fact]
    public async Task Calculate_IgnoresArchivedByDefault()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-010", "9110");

        AddDay(host, employee, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(16, 30, 0));
        host.EmployeeRepo.Archive(employee.Id, "test", "tester");

        var sheet = new PayrollService(host).Calculate(new PayrollQuery { From = Sunday, To = Thursday });
        Assert.Empty(sheet.Lines);
    }

    [Fact]
    public async Task Validate_ReportsDailyAndWeeklyBreaches()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-011", "9111");

        AddDay(host, employee, Monday, new TimeSpan(5, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(19, 0, 0));
        AddDay(host, employee, Tuesday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(17, 0, 0));
        AddDay(host, employee, Wednesday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(17, 0, 0));
        AddDay(host, employee, Thursday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(17, 0, 0));
        AddDay(host, employee, Friday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(17, 0, 0));

        var violations = new PayrollService(host)
            .Validate(new PayrollQuery { From = Monday, To = Friday });

        Assert.Contains(violations, v => v.MessageKey == "payroll.dailyLimit" && v.Date?.Date == Monday);
        Assert.Contains(violations, v => v.MessageKey == "payroll.weekly");
    }

    [Fact]
    public async Task ExportCsv_HasNoBom_UsesSemicolons_AndTotals()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-012", "9112");
        AddDay(host, employee, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), new TimeSpan(16, 30, 0));

        var sheet = new PayrollService(host).Calculate(new PayrollQuery { From = Sunday, To = Sunday });
        var path = Path.Combine(context.DataDirectory, "payroll.csv");
        new PayrollService(host).ExportCsv(sheet, path, arabic: false);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.False(
            bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "Payroll CSV must not start with a UTF-8 BOM.");

        var csv = new UTF8Encoding(false).GetString(bytes);
        Assert.Contains(";", csv);
        Assert.Contains("TOTAL;;;;", csv);
        Assert.Contains("\r\n", csv);
    }

    [Fact]
    public async Task ExportHtml_IsPrintable_AndRtlWhenArabic()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "PAY-013", "9113");
        AddDay(host, employee, Sunday, new TimeSpan(8, 0, 0), new TimeSpan(16, 30, 0));

        var sheet = new PayrollService(host).Calculate(new PayrollQuery { From = Sunday, To = Sunday });
        var path = Path.Combine(context.DataDirectory, "payroll.html");
        new PayrollService(host).ExportHtml(sheet, path, arabic: true);

        var html = await File.ReadAllTextAsync(path);
        Assert.Contains("dir=\"rtl\"", html);
        Assert.Contains("<table", html);
        Assert.Contains("كشف الأجور", html);
    }

    private static Employee AddEmployee(
        AppHost host,
        string matricule,
        string pin,
        string? siteId = null,
        decimal overtimeMultiplier = 1.0m)
    {
        var employee = new Employee
        {
            Matricule = matricule,
            DevicePin = pin,
            FullNameAr = "موظف أجور",
            FirstNameFr = "Payroll",
            LastNameFr = matricule,
            SiteId = siteId,
            WorkRuleId = host.Shifts.GetDefault().Id,
            ScheduledWorkDays = WeekDays.Administrative,
            HireDate = new DateTime(2026, 1, 1),
            HourlyRateDzd = 500m,
            OvertimeMultiplier = overtimeMultiplier
        };
        host.EmployeeRepo.Upsert(employee);
        return employee;
    }

    private static Site AddSite(AppHost host, string code, string name, string city)
    {
        var site = new Site
        {
            Code = code,
            NameAr = name,
            NameFr = name,
            CountryCode = "DZ",
            City = city,
            SiteType = SiteType.Branch
        };
        host.Sites.Upsert(site);
        return site;
    }

    private static void AddDay(AppHost host, Employee employee, DateTime date, params TimeSpan[] times)
    {
        host.PunchRepo.InsertBatch(times
            .Select(time => MakePunch(employee.DevicePin!, date.Date + time, employee.Id))
            .ToList());
    }

    private static Punch MakePunch(string pin, DateTime local, string employeeId)
    {
        var utc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
        return new Punch
        {
            EmployeeId = employeeId,
            DevicePin = pin,
            DeviceSerial = "PAYROLL-SERIAL",
            PunchTimeLocal = local,
            PunchTimeUtc = utc,
            DedupeKey = DeviceService.BuildDedupeKey("PAYROLL-SERIAL", pin, utc),
            Source = PunchSource.Device
        };
    }
}
