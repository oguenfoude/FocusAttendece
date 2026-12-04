using System.Text;
using Dapper;
using FocusPlus.Application;
using FocusPlus.Data;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;
using Microsoft.Data.Sqlite;

namespace FocusPlus.Tests;

/// <summary>Schema v4: multi-site metadata, legal profiles, public holidays and consolidation imports.</summary>
public sealed class SiteAndLegalSchemaTests
{
    [Fact]
    public async Task FreshDatabase_SeedsMainSiteLegalProfileAndCivilHolidays()
    {
        await using var context = new TestHost();
        var info = context.Host.Db.GetInfo();

        Assert.Equal(4, Database.CurrentSchemaVersion);
        Assert.Equal(4, info.SchemaVersion);

        var sites = context.Host.Sites.GetAll();
        var main = Assert.Single(sites, s => s.SiteType == SiteType.MainSite);
        Assert.Equal("DZ", main.CountryCode);
        Assert.False(string.IsNullOrWhiteSpace(main.City));

        AssertDefaults(context.Host.LegalProfiles.Get());

        var holidays = context.Host.Holidays.GetAll("DZ");
        Assert.Equal(5, holidays.Count);
        Assert.All(holidays, h => Assert.True(h.IsRecurringYearly));
        Assert.All(holidays, h => Assert.True(h.IsPaid));

        // Recurring rows must match month/day in any year, one-off rows only their stored date.
        Assert.True(context.Host.Holidays.Exists("DZ", new DateTime(2031, 1, 1)));
        Assert.False(context.Host.Holidays.Exists("DZ", new DateTime(2031, 1, 2)));
    }

    [Fact]
    public async Task SiteImportRepository_RecordsPackagesOnce()
    {
        await using var context = new TestHost();

        var import = new SiteImport
        {
            PackageId = "pkg-001",
            SourceSiteCode = "AG-MSL",
            SourceSiteName = "Agence M'Sila",
            SourceCountry = "DZ",
            SourceCity = "M'Sila",
            ImportedBy = "tester",
            CountsJson = "{\"employees\":0}",
            PackageSha256 = "abc123"
        };
        context.Host.SiteImports.Add(import);

        Assert.True(context.Host.SiteImports.Exists("pkg-001"));
        Assert.False(context.Host.SiteImports.Exists("pkg-002"));
        var stored = Assert.Single(context.Host.SiteImports.GetAll());
        Assert.Equal(import.Id, stored.Id);
        Assert.Equal("abc123", stored.PackageSha256);
    }

    [Fact]
    public void V3Database_UpgradesToV4_PreservingData()
    {
        var root = Path.Combine(Path.GetTempPath(), "focus-schema-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var databasePath = Path.Combine(root, "focus-attendance.db");
        var database = new Database(databasePath);
        try
        {
            using (var connection = database.Open())
            {
                foreach (var script in LoadMigrationsThrough(3))
                {
                    connection.Execute(script);
                }

                connection.Execute("PRAGMA user_version = 3;");
                connection.Execute(
                    "INSERT INTO Sites (Id, Code, NameAr, NameFr, CreatedAtUtc) " +
                    "VALUES ('legacy-site', 'LEG', 'موقع', 'Site', '2026-01-01 00:00:00');");
                connection.Execute(
                    "INSERT INTO Employees (Id, Matricule, CreatedAtUtc, UpdatedAtUtc) " +
                    "VALUES ('legacy-emp', 'UP-1', '2026-01-01 00:00:00', '2026-01-01 00:00:00');");
                connection.Execute(
                    "INSERT INTO Punches (EmployeeId, DevicePin, PunchTimeUtc, PunchTimeLocal, DedupeKey, ReceivedAtUtc) " +
                    "VALUES ('legacy-emp', 'UP-1', '2026-02-01 08:00:00', '2026-02-01 09:00:00', 'v3-punch', '2026-02-01 08:00:01');");
            }

            database.Initialize();

            using var upgraded = database.Open();
            Assert.Equal(4, (int)upgraded.ExecuteScalar<long>("PRAGMA user_version;"));
            Assert.Equal(1, upgraded.ExecuteScalar<long>("SELECT COUNT(*) FROM Employees WHERE Matricule = 'UP-1';"));
            Assert.Equal(1, upgraded.ExecuteScalar<long>("SELECT COUNT(*) FROM Punches;"));
            Assert.Equal(0, upgraded.ExecuteScalar<long>("SELECT SiteType FROM Sites WHERE Id = 'legacy-site';"));
            Assert.Equal("M'Sila", upgraded.ExecuteScalar<string>("SELECT City FROM Sites WHERE Id = 'legacy-site';"));
            Assert.Equal("28", upgraded.ExecuteScalar<string>("SELECT WilayaCode FROM Sites WHERE Id = 'legacy-site';"));
            Assert.Null(upgraded.ExecuteScalar<string>("SELECT FormerMatricule FROM Employees WHERE Matricule = 'UP-1';"));
            Assert.Equal(1, upgraded.ExecuteScalar<long>("SELECT COUNT(*) FROM LegalProfiles;"));
        }
        finally
        {
            database.Dispose();
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // The SQLite pool can hold the file briefly; cleanup is best effort.
            }
            catch (UnauthorizedAccessException)
            {
                // Same.
            }
        }
    }

    [Fact]
    public async Task SaveSite_AcceptsANewMainSite_AfterThePreviousIsArchived()
    {
        await using var context = new TestHost();
        var main = Assert.Single(context.Host.Sites.GetAll(), s => s.SiteType == SiteType.MainSite);
        context.Host.Sites.Archive(main.Id, "retired", "tester");

        var replacement = new Site
        {
            Code = "MAIN-NEW",
            NameAr = "مقر جديد",
            NameFr = "Nouveau siège",
            CountryCode = "DZ",
            SiteType = SiteType.MainSite
        };
        var result = context.Host.Organization.SaveSite(replacement, "tester");

        Assert.True(result.Success, result.ErrorCode);
        Assert.Single(context.Host.Sites.GetAll(), s => s.SiteType == SiteType.MainSite);
    }

    [Fact]
    public async Task SaveSite_RejectsASecondMainSite_AndAcceptsABranch()
    {
        await using var context = new TestHost();

        var secondMain = new Site
        {
            Code = "MAIN-2",
            NameAr = "موقع رئيسي ثانٍ",
            NameFr = "Second site principal",
            CountryCode = "dz",
            SiteType = SiteType.MainSite
        };
        var rejected = context.Host.Organization.SaveSite(secondMain, "tester");
        Assert.False(rejected.Success);
        Assert.Equal(ErrorCodes.DuplicateMainSite, rejected.ErrorCode);

        var branch = new Site
        {
            Code = "BR-01",
            NameAr = "فرع أول",
            NameFr = "Première branche",
            CountryCode = "dz",
            SiteType = SiteType.Branch
        };
        var accepted = context.Host.Organization.SaveSite(branch, "tester");
        Assert.True(accepted.Success);
        Assert.Equal("DZ", context.Host.Sites.Get(branch.Id)!.CountryCode);
    }

    [Fact]
    public async Task SiteRepository_RoundTripsTheFiveNewColumns()
    {
        await using var context = new TestHost();
        var parent = Assert.Single(context.Host.Sites.GetAll());

        var branch = new Site
        {
            Code = "BR-02",
            NameAr = "فرع ثانٍ",
            NameFr = "Deuxième branche",
            CountryCode = "DZ",
            City = "Boughezoul",
            WilayaCode = "26",
            SiteType = SiteType.Branch,
            ParentSiteId = parent.Id
        };
        context.Host.Sites.Upsert(branch);

        var loaded = context.Host.Sites.Get(branch.Id);
        Assert.NotNull(loaded);
        Assert.Equal("DZ", loaded!.CountryCode);
        Assert.Equal("Boughezoul", loaded.City);
        Assert.Equal("26", loaded.WilayaCode);
        Assert.Equal(SiteType.Branch, loaded.SiteType);
        Assert.Equal(parent.Id, loaded.ParentSiteId);
        Assert.False(loaded.IsMainSite);
    }

    [Fact]
    public async Task LegalProfileRepository_PersistsChangedValues()
    {
        await using var context = new TestHost();

        var profile = context.Host.LegalProfiles.Get();
        profile.WeeklyHoursLimit = 35;
        profile.DailyHoursLimit = 10;
        profile.NightMultiplier = 1.75;
        profile.CompensatoryRestRatio = 1.25;
        profile.RawPunchRetentionMonths = 36;
        profile.AnpdpDeclarationRef = "ANPDP-2026-001";
        profile.UpdatedBy = "tester";
        context.Host.LegalProfiles.Upsert(profile);

        var stored = context.Host.LegalProfiles.Get();
        Assert.Equal(35, stored.WeeklyHoursLimit);
        Assert.Equal(10, stored.DailyHoursLimit);
        Assert.Equal(1.75, stored.NightMultiplier);
        Assert.Equal(1.25, stored.CompensatoryRestRatio);
        Assert.Equal(36, stored.RawPunchRetentionMonths);
        Assert.Equal("ANPDP-2026-001", stored.AnpdpDeclarationRef);
        Assert.Equal("tester", stored.UpdatedBy);
    }

    [Fact]
    public void PublicHoliday_FallsOnMatchesRecurringAndRejectsOneOffOtherYears()
    {
        var recurring = new PublicHoliday
        {
            HolidayDate = new DateTime(2026, 1, 1),
            IsRecurringYearly = true
        };
        Assert.True(recurring.FallsOn(new DateTime(2030, 1, 1)));
        Assert.False(recurring.FallsOn(new DateTime(2030, 1, 2)));

        var oneOff = new PublicHoliday
        {
            HolidayDate = new DateTime(2026, 5, 1),
            IsRecurringYearly = false
        };
        Assert.True(oneOff.FallsOn(new DateTime(2026, 5, 1)));
        Assert.False(oneOff.FallsOn(new DateTime(2027, 5, 1)));
    }

    [Fact]
    public void LegalProfile_CreateDefault_EncodesTheAlgerianBaseline()
    {
        AssertDefaults(LegalProfile.CreateDefault());
    }

    private static void AssertDefaults(LegalProfile profile)
    {
        Assert.Equal("DZ", profile.CountryCode);
        Assert.Equal(40, profile.WeeklyHoursLimit);
        Assert.Equal(12, profile.DailyHoursLimit);
        Assert.Equal(1.5, profile.OvertimeMinMultiplier);
        Assert.Equal(1.5, profile.NightMultiplier);
        Assert.Equal(1.5, profile.HolidayMultiplier);
        Assert.Equal(1.5, profile.RestDayMultiplier);
        Assert.Equal(1.0, profile.CompensatoryRestRatio);
        Assert.Equal((int)DayOfWeek.Friday, profile.WeeklyRestDay);
        Assert.Equal(2.5, profile.AnnualLeaveDaysPerMonth);
        Assert.Equal(30, profile.MaxAnnualLeaveDays);
        Assert.Equal(20, profile.OvertimeCapPercent);
        Assert.Equal(12, profile.MinRestBetweenShiftsHours);
        Assert.Equal(1260, profile.NightStartMin);
        Assert.Equal(300, profile.NightEndMin);
        Assert.Equal(60, profile.RawPunchRetentionMonths);
        Assert.Equal(0, profile.BiometricRetentionDaysAfterExit);
        Assert.Null(profile.AnpdpDeclarationRef);
        Assert.Null(profile.AnpdpDeclaredAtUtc);
        Assert.Null(profile.DpoName);
        Assert.Null(profile.DpoContact);
    }

    private static List<string> LoadMigrationsThrough(int maxVersion)
    {
        var assembly = typeof(Database).Assembly;
        var resources = assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Migrations.", StringComparison.Ordinal)
                        && n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .Select(n => (Name: n, Version: NumericPrefix(n)))
            .Where(x => x.Version >= 1 && x.Version <= maxVersion)
            .OrderBy(x => x.Version)
            .ToList();

        var scripts = new List<string>(resources.Count);
        foreach (var resource in resources)
        {
            using var stream = assembly.GetManifestResourceStream(resource.Name)
                ?? throw new InvalidOperationException($"Embedded migration '{resource.Name}' is missing.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            scripts.Add(reader.ReadToEnd());
        }

        return scripts;
    }

    private static int NumericPrefix(string resourceName)
    {
        const string marker = ".Migrations.";
        var index = resourceName.IndexOf(marker, StringComparison.Ordinal);
        var file = index >= 0 ? resourceName[(index + marker.Length)..] : resourceName;
        var digits = new string(file.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var version) ? version : int.MaxValue;
    }
}
