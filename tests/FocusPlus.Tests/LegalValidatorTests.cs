using FocusPlus.Application;
using FocusPlus.Application.Services;
using FocusPlus.Domain;
using FocusPlus.Domain.Attendance;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Tests;

public sealed class LegalValidatorTests
{
    private static readonly DateTime Monday = new(2026, 11, 16);
    private static readonly DateTime Friday = new(2026, 11, 20);

    [Fact]
    public void FixedShift_AtTheDailyLimit_Passes_AndAboveIt_Fails()
    {
        var profile = LegalProfile.CreateDefault();

        var atLimit = FixedShift(20 * 60);
        Assert.DoesNotContain(
            LegalValidator.ValidateWorkRule(atLimit, profile),
            v => v.MessageKey == "legal.shiftAmplitude");

        var aboveLimit = FixedShift(21 * 60);
        var violation = Assert.Single(
            LegalValidator.ValidateWorkRule(aboveLimit, profile),
            v => v.Rule == LegalRule.DailyAmplitude && v.MessageKey == "legal.shiftAmplitude");
        Assert.Equal(LegalSeverity.Error, violation.Severity);
    }

    [Fact]
    public void FreeTime_SkipsAmplitudeAndLunchChecks()
    {
        var rule = WorkRule.CreateFreeTime();
        Assert.Equal(1439, rule.EveningEndMin);

        Assert.Empty(LegalValidator.ValidateWorkRule(rule, LegalProfile.CreateDefault()));
    }

    [Fact]
    public void LunchDeduction_AboveSixtyMinutes_IsRejected()
    {
        var rule = FixedShift(16 * 60 + 30, lunchDeduction: 90);

        var violation = Assert.Single(
            LegalValidator.ValidateWorkRule(rule, LegalProfile.CreateDefault()),
            v => v.MessageKey == "legal.breakTooLong");
        Assert.Equal(LegalSeverity.Error, violation.Severity);
    }

    [Fact]
    public void EmployeeMultiplierBelowProfile_IsOnlyAWarning()
    {
        var employee = new Employee { Id = "e1", Matricule = "1", OvertimeMultiplier = 1.0m };

        var violations = LegalValidator.ValidateEmployee(employee, LegalProfile.CreateDefault());

        var warning = Assert.Single(violations, v => v.Rule == LegalRule.OvertimeMultiplier);
        Assert.Equal(LegalSeverity.Warning, warning.Severity);
        Assert.Equal("legal.overtimeMultiplier", warning.MessageKey);
        Assert.DoesNotContain(violations, v => v.Severity == LegalSeverity.Error);
    }

    [Fact]
    public void ThirteenHourDay_IsADailyError()
    {
        var employee = new Employee { Id = "e1", Matricule = "1" };

        var violations = LegalValidator.ValidatePeriod(
            [Day(employee, Monday, effectiveMinutes: 13 * 60)],
            LegalProfile.CreateDefault());

        var violation = Assert.Single(violations, v => v.MessageKey == "legal.daily");
        Assert.Equal(LegalSeverity.Error, violation.Severity);
        Assert.Equal(Monday, violation.Date);
    }

    [Fact]
    public void WeekAboveFortyHours_IsAWeeklyWarning_OnTheLastWorkedDay()
    {
        var employee = new Employee { Id = "e1", Matricule = "1" };
        var days = Enumerable.Range(0, 5)
            .Select(offset => Day(employee, Monday.AddDays(offset), effectiveMinutes: 9 * 60))
            .ToList();

        var violations = LegalValidator.ValidatePeriod(days, LegalProfile.CreateDefault());

        var violation = Assert.Single(violations, v => v.MessageKey == "legal.weekly");
        Assert.Equal(LegalSeverity.Warning, violation.Severity);
        Assert.Equal(Friday, violation.Date);
        Assert.Equal(45 * 60, violation.Value);
    }

    [Fact]
    public void WeeklyExtraAboveTheCap_IsAnOvertimeCapWarning()
    {
        var employee = new Employee { Id = "e1", Matricule = "1" };
        var days = Enumerable.Range(0, 5)
            .Select(offset => Day(employee, Monday.AddDays(offset), effectiveMinutes: 8 * 60, extraMinutes: 108))
            .ToList();

        var violations = LegalValidator.ValidatePeriod(days, LegalProfile.CreateDefault());

        var violation = Assert.Single(violations, v => v.MessageKey == "legal.overtimeCap");
        Assert.Equal(LegalSeverity.Warning, violation.Severity);
        Assert.Equal(Friday, violation.Date);
    }

    [Fact]
    public void WorkOnTheWeeklyRestDay_IsFlagged()
    {
        var employee = new Employee { Id = "e1", Matricule = "1" };

        var violations = LegalValidator.ValidatePeriod(
            [Day(employee, Friday, effectiveMinutes: 60, extraMinutes: 60)],
            LegalProfile.CreateDefault());

        var violation = Assert.Single(violations, v => v.MessageKey == "legal.restDayWorked");
        Assert.Equal(LegalSeverity.Warning, violation.Severity);
        Assert.Equal(Friday, violation.Date);
    }

    [Fact]
    public void WorkOnAHoliday_IsInformational()
    {
        var employee = new Employee { Id = "e1", Matricule = "1" };
        var holiday = Monday;

        var violations = LegalValidator.ValidatePeriod(
            [Day(employee, Monday, effectiveMinutes: 300)],
            LegalProfile.CreateDefault(),
            new HashSet<DateTime> { holiday });

        var violation = Assert.Single(violations, v => v.MessageKey == "legal.holidayWorked");
        Assert.Equal(LegalSeverity.Info, violation.Severity);
        Assert.Equal(Monday, violation.Date);
    }

    [Fact]
    public void ShortRestBetweenShifts_IsInformational()
    {
        var employee = new Employee { Id = "e1", Matricule = "1" };
        var first = Day(employee, Monday, effectiveMinutes: 450,
            morningIn: Monday.AddHours(8), eveningOut: Monday.AddHours(22));
        var second = Day(employee, Monday.AddDays(1), effectiveMinutes: 450,
            morningIn: Monday.AddDays(1).AddHours(6), eveningOut: Monday.AddDays(1).AddHours(16));

        var violations = LegalValidator.ValidatePeriod([first, second], LegalProfile.CreateDefault());

        var violation = Assert.Single(violations, v => v.MessageKey == "legal.restBetweenShifts");
        Assert.Equal(LegalSeverity.Info, violation.Severity);
        Assert.Equal(8, violation.Value);
    }

    [Fact]
    public async Task WorkRuleGuard_RejectsInvalidFixedShift_AndAcceptsOfficialAndFreeTime()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var service = new WorkRuleService(host.WorkRules, host.Audit, host.LegalProfiles);

        var invalid = FixedShift(21 * 60);
        invalid.Code = "TOO-LONG";
        invalid.NameAr = "وردية طويلة";
        invalid.NameFr = "Poste trop long";
        var rejected = service.Save(invalid, "tester");
        Assert.False(rejected.Success);
        Assert.Equal(ErrorCodes.ValidationFailed, rejected.ErrorCode);
        Assert.Equal("legal.shiftAmplitude", rejected.Detail);

        var official = host.WorkRules.GetDefault();
        Assert.True(service.Save(official, "tester").Success);

        var freeTime = WorkRule.CreateFreeTime();
        freeTime.Id = Guid.NewGuid().ToString("N");
        freeTime.Code = "FREE-TIME-CUSTOM";
        freeTime.NameAr = "وقت حر مخصص";
        freeTime.NameFr = "Temps libre personnalisé";
        Assert.True(service.Save(freeTime, "tester").Success);
    }

    private static WorkRule FixedShift(int eveningEndMin, int lunchDeduction = 60) => new()
    {
        Code = "TEST",
        NameAr = "وردية اختبار",
        NameFr = "Poste de test",
        Mode = WorkMode.FixedShift,
        MorningStartMin = 8 * 60,
        LunchStartMin = 12 * 60,
        LunchEndMin = 13 * 60,
        EveningEndMin = eveningEndMin,
        MorningGraceMinutes = 15,
        AfternoonGraceMinutes = 15,
        EarlyLeaveGraceMinutes = 5,
        AutoDeductLunchBreak = true,
        LunchDeductionMinutes = lunchDeduction,
        AntiBounceMinutes = 3,
        StandardDailyTargetMinutes = 450
    };

    private static LegalDay Day(
        Employee employee,
        DateTime date,
        int effectiveMinutes,
        int extraMinutes = 0,
        DateTime? morningIn = null,
        DateTime? eveningOut = null) => new(employee, new AttendanceDayResult
        {
            Date = date,
            EffectiveTotalMinutes = effectiveMinutes,
            ExtraWorkedMinutes = extraMinutes,
            MorningIn = morningIn,
            EveningOut = eveningOut
        });
}
