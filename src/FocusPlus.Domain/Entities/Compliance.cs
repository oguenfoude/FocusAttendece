namespace FocusPlus.Domain.Entities;

/// <summary>Country-level working-time and data-retention baseline (one row per country).</summary>
public sealed class LegalProfile
{
    public const string DefaultId = "default";

    public string Id { get; set; } = DefaultId;
    public string CountryCode { get; set; } = "DZ";

    public double WeeklyHoursLimit { get; set; }
    public double DailyHoursLimit { get; set; }

    /// <summary>Statutory overtime floor: Loi 90-11 art. 32 fixes at least 1.5x.</summary>
    public double OvertimeMinMultiplier { get; set; }

    /// <summary>Algerian law sets no night rate; 1.5 is a configurable default, not a legal claim.</summary>
    public double NightMultiplier { get; set; }

    /// <summary>Public holidays have no statutory premium in Algeria; 1.5 is a configurable default.</summary>
    public double HolidayMultiplier { get; set; }

    /// <summary>Weekly rest days have no statutory premium in Algeria; 1.5 is a configurable default.</summary>
    public double RestDayMultiplier { get; set; }

    /// <summary>1.0 encodes the equal-duration compensatory rest required for work on weekly rest days / holidays (Loi 90-11 art. 36).</summary>
    public double CompensatoryRestRatio { get; set; }

    public int WeeklyRestDay { get; set; }

    public double AnnualLeaveDaysPerMonth { get; set; }
    public double MaxAnnualLeaveDays { get; set; }
    public double OvertimeCapPercent { get; set; }
    public double MinRestBetweenShiftsHours { get; set; }

    /// <summary>Night window 21:00–05:00 (Loi 90-11 art. 27).</summary>
    public int NightStartMin { get; set; }

    public int NightEndMin { get; set; }

    /// <summary>Payroll audit retention policy, not a statutory number.</summary>
    public int RawPunchRetentionMonths { get; set; }

    /// <summary>0 = destroy biometric templates on exit (ANPDP: retain no longer than the employment relationship).</summary>
    public int BiometricRetentionDaysAfterExit { get; set; }

    public string? AnpdpDeclarationRef { get; set; }
    public DateTime? AnpdpDeclaredAtUtc { get; set; }
    public string? DpoName { get; set; }
    public string? DpoContact { get; set; }

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }

    public static LegalProfile CreateDefault() => new()
    {
        Id = DefaultId,
        CountryCode = "DZ",
        WeeklyHoursLimit = 40,
        DailyHoursLimit = 12,
        OvertimeMinMultiplier = 1.5,
        NightMultiplier = 1.5,
        HolidayMultiplier = 1.5,
        RestDayMultiplier = 1.5,
        CompensatoryRestRatio = 1.0,
        WeeklyRestDay = (int)DayOfWeek.Friday,
        AnnualLeaveDaysPerMonth = 2.5,
        MaxAnnualLeaveDays = 30,
        OvertimeCapPercent = 20,
        MinRestBetweenShiftsHours = 12,
        NightStartMin = 1260,
        NightEndMin = 300,
        RawPunchRetentionMonths = 60,
        BiometricRetentionDaysAfterExit = 0,
        AnpdpDeclarationRef = null,
        AnpdpDeclaredAtUtc = null,
        DpoName = null,
        DpoContact = null
    };
}

/// <summary>A public holiday for one country. Recurring rows match month/day in every year.</summary>
public sealed class PublicHoliday
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string CountryCode { get; set; } = "DZ";
    public string NameAr { get; set; } = string.Empty;
    public string NameFr { get; set; } = string.Empty;
    public DateTime HolidayDate { get; set; }
    public bool IsRecurringYearly { get; set; } = true;
    public bool IsPaid { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public bool FallsOn(DateTime date) =>
        IsRecurringYearly
            ? HolidayDate.Month == date.Month && HolidayDate.Day == date.Day
            : HolidayDate.Date == date.Date;
}

/// <summary>Audit record of one site consolidation package import.</summary>
public sealed class SiteImport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string PackageId { get; set; } = string.Empty;
    public string SourceSiteCode { get; set; } = string.Empty;
    public string SourceSiteName { get; set; } = string.Empty;
    public string SourceCountry { get; set; } = "DZ";
    public string? SourceCity { get; set; }
    public DateTime ImportedAtUtc { get; set; } = DateTime.UtcNow;
    public string ImportedBy { get; set; } = string.Empty;
    public string CountsJson { get; set; } = "{}";
    public string PackageSha256 { get; set; } = string.Empty;
}
