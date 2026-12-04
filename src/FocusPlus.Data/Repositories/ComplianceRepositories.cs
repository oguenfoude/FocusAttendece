using Dapper;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Data.Repositories;

public sealed class LegalProfileRepository(IConnectionFactory factory) : RepositoryBase(factory)
{
    /// <summary>Stored profile for the single default row, or the built-in Algerian baseline when absent.</summary>
    public LegalProfile Get()
    {
        using var connection = Factory.Open();
        return connection.QuerySingleOrDefault<LegalProfile>(
            "SELECT * FROM LegalProfiles WHERE Id = @id;",
            new { id = LegalProfile.DefaultId }) ?? LegalProfile.CreateDefault();
    }

    public void Upsert(LegalProfile profile)
    {
        using var connection = Factory.Open();
        connection.Execute(
            """
            INSERT INTO LegalProfiles (Id, CountryCode, WeeklyHoursLimit, DailyHoursLimit, OvertimeMinMultiplier,
                                       NightMultiplier, HolidayMultiplier, RestDayMultiplier, CompensatoryRestRatio,
                                       WeeklyRestDay, AnnualLeaveDaysPerMonth, MaxAnnualLeaveDays, OvertimeCapPercent,
                                       MinRestBetweenShiftsHours, NightStartMin, NightEndMin, RawPunchRetentionMonths,
                                       BiometricRetentionDaysAfterExit, AnpdpDeclarationRef, AnpdpDeclaredAtUtc,
                                       DpoName, DpoContact, UpdatedAtUtc, UpdatedBy)
            VALUES (@Id, @CountryCode, @WeeklyHoursLimit, @DailyHoursLimit, @OvertimeMinMultiplier,
                    @NightMultiplier, @HolidayMultiplier, @RestDayMultiplier, @CompensatoryRestRatio,
                    @WeeklyRestDay, @AnnualLeaveDaysPerMonth, @MaxAnnualLeaveDays, @OvertimeCapPercent,
                    @MinRestBetweenShiftsHours, @NightStartMin, @NightEndMin, @RawPunchRetentionMonths,
                    @BiometricRetentionDaysAfterExit, @AnpdpDeclarationRef, @AnpdpDeclaredAtUtc,
                    @DpoName, @DpoContact, @UpdatedAtUtc, @UpdatedBy)
            ON CONFLICT(Id) DO UPDATE SET
                CountryCode = excluded.CountryCode, WeeklyHoursLimit = excluded.WeeklyHoursLimit,
                DailyHoursLimit = excluded.DailyHoursLimit,
                OvertimeMinMultiplier = excluded.OvertimeMinMultiplier,
                NightMultiplier = excluded.NightMultiplier, HolidayMultiplier = excluded.HolidayMultiplier,
                RestDayMultiplier = excluded.RestDayMultiplier,
                CompensatoryRestRatio = excluded.CompensatoryRestRatio,
                WeeklyRestDay = excluded.WeeklyRestDay,
                AnnualLeaveDaysPerMonth = excluded.AnnualLeaveDaysPerMonth,
                MaxAnnualLeaveDays = excluded.MaxAnnualLeaveDays,
                OvertimeCapPercent = excluded.OvertimeCapPercent,
                MinRestBetweenShiftsHours = excluded.MinRestBetweenShiftsHours,
                NightStartMin = excluded.NightStartMin, NightEndMin = excluded.NightEndMin,
                RawPunchRetentionMonths = excluded.RawPunchRetentionMonths,
                BiometricRetentionDaysAfterExit = excluded.BiometricRetentionDaysAfterExit,
                AnpdpDeclarationRef = excluded.AnpdpDeclarationRef,
                AnpdpDeclaredAtUtc = excluded.AnpdpDeclaredAtUtc,
                DpoName = excluded.DpoName, DpoContact = excluded.DpoContact,
                UpdatedAtUtc = excluded.UpdatedAtUtc, UpdatedBy = excluded.UpdatedBy;
            """,
            profile);
    }
}

public sealed class PublicHolidayRepository(IConnectionFactory factory) : RepositoryBase(factory)
{
    public IReadOnlyList<PublicHoliday> GetAll(string countryCode)
    {
        using var connection = Factory.Open();
        return connection.Query<PublicHoliday>(
            "SELECT * FROM PublicHolidays WHERE CountryCode = @countryCode ORDER BY HolidayDate;",
            new { countryCode }).ToList();
    }

    public PublicHoliday? Get(string id)
    {
        using var connection = Factory.Open();
        return connection.QuerySingleOrDefault<PublicHoliday>(
            "SELECT * FROM PublicHolidays WHERE Id = @id;",
            new { id });
    }

    public void Upsert(PublicHoliday holiday)
    {
        using var connection = Factory.Open();
        connection.Execute(
            """
            INSERT INTO PublicHolidays (Id, CountryCode, NameAr, NameFr, HolidayDate, IsRecurringYearly,
                                        IsPaid, CreatedAtUtc)
            VALUES (@Id, @CountryCode, @NameAr, @NameFr, @HolidayDate, @IsRecurringYearly, @IsPaid, @CreatedAtUtc)
            ON CONFLICT(Id) DO UPDATE SET
                CountryCode = excluded.CountryCode, NameAr = excluded.NameAr, NameFr = excluded.NameFr,
                HolidayDate = excluded.HolidayDate, IsRecurringYearly = excluded.IsRecurringYearly,
                IsPaid = excluded.IsPaid;
            """,
            holiday);
    }

    public void Delete(string id)
    {
        using var connection = Factory.Open();
        connection.Execute("DELETE FROM PublicHolidays WHERE Id = @id;", new { id });
    }

    /// <summary>
    /// True when the country already has a holiday on that calendar date. Recurring rows match by
    /// month/day; one-off rows match the exact stored date.
    /// </summary>
    public bool Exists(string countryCode, DateTime date, string? excludingId = null)
    {
        using var connection = Factory.Open();
        return connection.ExecuteScalar<int>(
            """
            SELECT COUNT(*) FROM PublicHolidays
             WHERE CountryCode = @countryCode
               AND (@excludingId IS NULL OR Id <> @excludingId)
               AND ((IsRecurringYearly = 1 AND strftime('%m-%d', HolidayDate) = strftime('%m-%d', @date))
                    OR (IsRecurringYearly = 0 AND date(HolidayDate) = date(@date)));
            """,
            new { countryCode, date, excludingId }) > 0;
    }
}

public sealed class SiteImportRepository(IConnectionFactory factory) : RepositoryBase(factory)
{
    public void Add(SiteImport import)
    {
        using var connection = Factory.Open();
        connection.Execute(
            """
            INSERT INTO SiteImports (Id, PackageId, SourceSiteCode, SourceSiteName, SourceCountry, SourceCity,
                                     ImportedAtUtc, ImportedBy, CountsJson, PackageSha256)
            VALUES (@Id, @PackageId, @SourceSiteCode, @SourceSiteName, @SourceCountry, @SourceCity,
                    @ImportedAtUtc, @ImportedBy, @CountsJson, @PackageSha256);
            """,
            import);
    }

    public IReadOnlyList<SiteImport> GetAll(int limit = 50)
    {
        using var connection = Factory.Open();
        return connection.Query<SiteImport>(
            "SELECT * FROM SiteImports ORDER BY ImportedAtUtc DESC LIMIT @limit;",
            new { limit }).ToList();
    }

    public bool Exists(string packageId)
    {
        using var connection = Factory.Open();
        return connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM SiteImports WHERE PackageId = @packageId;",
            new { packageId }) > 0;
    }
}
