using FocusPlus.Application;
using FocusPlus.Application.Services;
using FocusPlus.Data;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;
using Microsoft.Data.Sqlite;
using Dapper;

namespace FocusPlus.Tests;

public sealed class DatabaseAndSeedTests
{
    [Fact]
    public async Task FreshDatabase_ContainsNoFakeOperationalData()
    {
        await using var context = new TestHost();
        var info = context.Host.Db.GetInfo();

        Assert.Equal(0, info.Employees);
        Assert.Equal(0, info.Devices);
        Assert.Equal(0, info.Punches);
        Assert.Empty(context.Host.EmployeeRepo.GetAll(includeArchived: true));
        Assert.Empty(context.Host.DeviceRepo.GetAll(includeArchived: true));
        Assert.Empty(context.Host.PunchRepo.GetByRange(DateTime.Today.AddYears(-5), DateTime.Today.AddYears(1)));
    }

    [Fact]
    public async Task FreshDatabase_SeedsOnlyTheRealOrgBaseline()
    {
        await using var context = new TestHost();
        var departments = context.Host.Organization.GetDepartments();
        var rules = context.Host.Shifts.GetRules();
        var sites = context.Host.Organization.GetSites();
        var users = context.Host.Users.GetAll();

        Assert.Single(sites);
        Assert.Contains("M'Sila", sites[0].NameFr);
        Assert.True(departments.Count >= 10);
        Assert.Equal(2, rules.Count);
        Assert.Single(users);
        Assert.Equal("admin", users[0].Username);
        Assert.Equal(UserRole.SuperAdmin, users[0].Role);

        Assert.Contains(departments, d => d.Code == "DRH");
        Assert.Contains(departments, d => d.Code == "DFC");
        Assert.Contains(departments, d => d.Code == "DGI");
        Assert.Contains(departments, d => d.Code == "DMO");
        Assert.Contains(departments, d => d.Code == "DPF");
        Assert.Contains(departments, d => d.Code == "CI");
        Assert.All(departments, d => Assert.False(string.IsNullOrWhiteSpace(d.NameAr)));
        Assert.All(departments, d => Assert.False(string.IsNullOrWhiteSpace(d.NameFr)));
        Assert.Contains(departments, d => d.NameAr.Contains("الموارد البشرية", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Database_UsesWalJournalMode()
    {
        await using var context = new TestHost();
        var info = context.Host.Db.GetInfo();

        Assert.True(info.IsWal, $"journal_mode was {info.JournalMode}");
        Assert.True(info.SchemaVersion >= 1);
        Assert.True(context.Host.Db.IsHealthy(out var message), message);
    }

    [Fact]
    public async Task OfficialShift_MatchesTheOpgiAdministrativeHours()
    {
        await using var context = new TestHost();
        var rule = context.Host.Shifts.GetDefault();

        Assert.Equal(WorkRule.OfficialCode, rule.Code);
        Assert.Equal(8 * 60, rule.MorningStartMin);
        Assert.Equal(12 * 60, rule.LunchStartMin);
        Assert.Equal(13 * 60, rule.LunchEndMin);
        Assert.Equal(16 * 60 + 30, rule.EveningEndMin);
        Assert.Equal(15, rule.MorningGraceMinutes);
        Assert.Equal(15, rule.AfternoonGraceMinutes);
        Assert.Equal(5, rule.EarlyLeaveGraceMinutes);
        Assert.True(rule.AutoDeductLunchBreak);
        Assert.Equal(60, rule.LunchDeductionMinutes);
        Assert.Equal(3, rule.AntiBounceMinutes);
        Assert.Equal(450, rule.StandardDailyTargetMinutes);
        Assert.True(rule.IsDefault);
    }

    [Fact]
    public async Task SeededAdmin_CanAuthenticate_AndWrongPasswordFails()
    {
        await using var context = new TestHost();
        var good = context.Host.Auth.Login("admin", SeedData.InitialAdminPassword);
        var bad = context.Host.Auth.Login("admin", "wrong-password");

        Assert.True(good.Success);
        Assert.NotNull(good.User);
        Assert.False(bad.Success);
        Assert.Equal(ErrorCodes.InvalidCredentials, bad.Error);
    }

    [Fact]
    public async Task Login_IsCaseInsensitiveOnUsername()
    {
        await using var context = new TestHost();
        var result = context.Host.Auth.Login("ADMIN", SeedData.InitialAdminPassword);
        Assert.True(result.Success);
    }

    [Fact]
    public async Task PasswordChange_RequiresTheCurrentPassword()
    {
        await using var context = new TestHost();
        var user = context.Host.Auth.Login("admin", SeedData.InitialAdminPassword).User!;

        var wrong = context.Host.Auth.ChangePassword(user, "nope", "NewPassword@2026");
        Assert.False(wrong.Success);

        var tooShort = context.Host.Auth.ChangePassword(user, SeedData.InitialAdminPassword, "short");
        Assert.False(tooShort.Success);

        var ok = context.Host.Auth.ChangePassword(user, SeedData.InitialAdminPassword, "NewPassword@2026");
        Assert.True(ok.Success);
        Assert.True(context.Host.Auth.Login("admin", "NewPassword@2026").Success);
        Assert.False(context.Host.Auth.Login("admin", SeedData.InitialAdminPassword).Success);
    }

    [Fact]
    public async Task SoftArchive_NeverDeletesTheRow()
    {
        await using var context = new TestHost();
        var employee = NewEmployee("000001", "1001");
        context.Host.EmployeeRepo.Upsert(employee);

        context.Host.EmployeeRepo.Archive(employee.Id, "test", "tester");

        var archived = context.Host.EmployeeRepo.Get(employee.Id);
        Assert.NotNull(archived);
        Assert.True(archived!.IsArchived);
        Assert.NotNull(archived.ArchivedAtUtc);
        Assert.Equal("test", archived.ArchiveReason);
        Assert.Equal("tester", archived.ArchivedBy);
        Assert.Empty(context.Host.EmployeeRepo.GetAll());

        context.Host.EmployeeRepo.Restore(employee.Id, "tester");
        Assert.False(context.Host.EmployeeRepo.Get(employee.Id)!.IsArchived);
        Assert.Single(context.Host.EmployeeRepo.GetAll());
    }

    [Fact]
    public async Task DuplicateDeviceSerial_IsRejectedByTheDatabase()
    {
        await using var context = new TestHost();
        context.Host.DeviceRepo.Upsert(new Device { Name = "A", IpAddress = "192.168.1.10", SerialNumber = "SER-001" });

        var duplicate = new Device { Name = "B", IpAddress = "192.168.1.11", SerialNumber = "SER-001" };
        Assert.Throws<SqliteException>(() => context.Host.DeviceRepo.Upsert(duplicate));
    }

    [Fact]
    public async Task DuplicateEndpoint_IsRejectedWhileActive()
    {
        await using var context = new TestHost();
        context.Host.DeviceRepo.Upsert(new Device { Name = "A", IpAddress = "192.168.1.10", Port = 4370 });

        Assert.Throws<SqliteException>(() =>
            context.Host.DeviceRepo.Upsert(new Device { Name = "B", IpAddress = "192.168.1.10", Port = 4370 }));
    }

    [Fact]
    public async Task Punches_AreStrictlyDeduplicated()
    {
        await using var context = new TestHost();
        var punch = NewDevicePunch("1001", new DateTime(2026, 11, 15, 8, 0, 0));

        var first = context.Host.PunchRepo.InsertBatch([punch]);
        var second = context.Host.PunchRepo.InsertBatch([punch]);

        Assert.Equal(1, first);
        Assert.Equal(0, second);
        Assert.Equal(1, context.Host.PunchRepo.CountAll());
    }

    [Fact]
    public async Task Punches_AreInsertOnly_UpdateAndDeleteAbort()
    {
        await using var context = new TestHost();
        var punch = NewDevicePunch("1001", new DateTime(2026, 11, 15, 8, 0, 0));
        Assert.Equal(1, context.Host.PunchRepo.InsertBatch([punch]));

        using var connection = context.Host.Db.Open();

        var update = Assert.Throws<SqliteException>(() =>
        {
            connection.Execute("UPDATE Punches SET DevicePin = '9999';");
        });
        Assert.Contains("punches.immutable", update.Message, StringComparison.Ordinal);

        var delete = Assert.Throws<SqliteException>(() =>
        {
            connection.Execute("DELETE FROM Punches;");
        });
        Assert.Contains("punches.immutable", delete.Message, StringComparison.Ordinal);

        var stored = Assert.Single(context.Host.PunchRepo.GetByRange(
            new DateTime(2026, 11, 1), new DateTime(2026, 12, 1)));
        Assert.Equal("1001", stored.DevicePin);
        Assert.Equal(1, context.Host.PunchRepo.CountAll());
    }

    [Fact]
    public void FreshDatabase_IsAtSchemaVersion4()
    {
        using var temp = new TempDatabase();
        temp.Db.Initialize();

        using var connection = temp.Db.Open();
        Assert.Equal(4, (int)connection.ExecuteScalar<long>("PRAGMA user_version;"));
        Assert.Equal(4, Database.CurrentSchemaVersion);
        Assert.Equal(1, connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'PunchEmployeeLinks';"));
        Assert.Equal(2, connection.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' " +
            "AND name IN ('TR_Employees_LinkPunches_Insert', 'TR_Employees_LinkPunches_UpdatePin');"));
    }

    [Fact]
    public void V1Database_UpgradedByInitialize_RejectsPunchMutations()
    {
        using var temp = new TempDatabase();

        // Rebuild a legacy v1 file exactly as it can exist in the field: schema 001, no immutability triggers.
        using (var legacy = temp.Db.Open())
        {
            legacy.Execute(LoadMigrationScript("001_initial.sql"));
            legacy.Execute("DROP TRIGGER IF EXISTS TR_Punches_NoUpdate; DROP TRIGGER IF EXISTS TR_Punches_NoDelete;");
            legacy.Execute("PRAGMA user_version = 1;");
            legacy.Execute(
                "INSERT INTO Punches (DevicePin, PunchTimeUtc, PunchTimeLocal, DedupeKey, ReceivedAtUtc) " +
                "VALUES ('1001', '2026-11-15T07:00:00Z', '2026-11-15 08:00:00', 'v1-legacy', '2026-11-15T07:00:01Z');");

            Assert.Equal(1, (int)legacy.ExecuteScalar<long>("PRAGMA user_version;"));
            // The gap being closed: a v1 file without the triggers happily rewrites a raw scan.
            legacy.Execute("UPDATE Punches SET DevicePin = 'PRE-UPGRADE';");
        }

        temp.Db.Initialize();

        using var upgraded = temp.Db.Open();
        Assert.Equal(Database.CurrentSchemaVersion, (int)upgraded.ExecuteScalar<long>("PRAGMA user_version;"));
        Assert.Equal("PRE-UPGRADE", upgraded.ExecuteScalar<string>("SELECT DevicePin FROM Punches;"));

        var update = Assert.Throws<SqliteException>(() => upgraded.Execute("UPDATE Punches SET DevicePin = '9999';"));
        Assert.Contains("punches.immutable", update.Message, StringComparison.Ordinal);

        var delete = Assert.Throws<SqliteException>(() => upgraded.Execute("DELETE FROM Punches;"));
        Assert.Contains("punches.immutable", delete.Message, StringComparison.Ordinal);

        Assert.Equal(1, upgraded.ExecuteScalar<long>("SELECT COUNT(*) FROM Punches;"));
        Assert.Equal("PRE-UPGRADE", upgraded.ExecuteScalar<string>("SELECT DevicePin FROM Punches;"));
    }

    [Fact]
    public void V2Database_UpgradeApplies003_AndBackfillsLinks()
    {
        using var temp = new TempDatabase();

        // Rebuild a field v2 file: full schema plus immutability triggers, with an employee
        // and an already-stored punch that never got an EmployeeId because it arrived first.
        using (var legacy = temp.Db.Open())
        {
            legacy.Execute(LoadMigrationScript("001_initial.sql"));
            legacy.Execute(LoadMigrationScript("002_punch_immutability.sql"));
            legacy.Execute("PRAGMA user_version = 2;");
            legacy.Execute(
                "INSERT INTO Employees (Id, Matricule, DevicePin, CreatedAtUtc, UpdatedAtUtc) " +
                "VALUES ('legacy-emp', '000900', '1001', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');");
            legacy.Execute(
                "INSERT INTO Punches (DevicePin, PunchTimeUtc, PunchTimeLocal, DedupeKey, ReceivedAtUtc) " +
                "VALUES ('1001', '2026-11-15T07:00:00Z', '2026-11-15 08:00:00', 'v2-link', '2026-11-15T07:00:01Z');");
        }

        temp.Db.Initialize();

        using var upgraded = temp.Db.Open();
        Assert.Equal(4, (int)upgraded.ExecuteScalar<long>("PRAGMA user_version;"));
        Assert.Equal("legacy-emp", upgraded.ExecuteScalar<string>("SELECT EmployeeId FROM PunchEmployeeLinks;"));
        Assert.Equal(1, upgraded.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM PunchEmployeeLinks WHERE PunchId = CAST((SELECT Id FROM Punches) AS TEXT);"));
        Assert.Null(upgraded.ExecuteScalar<string>("SELECT EmployeeId FROM Punches;"));
    }

    [Fact]
    public async Task EmployeeRepin_LinksPreviouslyUnresolvedPunches()
    {
        await using var context = new TestHost();
        var employee = NewEmployee("000901", "1100");
        context.Host.EmployeeRepo.Upsert(employee);

        var local = new DateTime(2026, 11, 15, 8, 0, 0);
        context.Host.PunchRepo.InsertBatch([NewDevicePunch("2002", local)]);
        Assert.Contains("2002", context.Host.PunchRepo.GetUnresolvedPins());

        employee.DevicePin = "2002";
        context.Host.EmployeeRepo.Upsert(employee);

        Assert.Empty(context.Host.PunchRepo.GetUnresolvedPins());
        var punch = Assert.Single(context.Host.PunchRepo.GetForEmployee(employee.Id, local.Date, local.Date.AddDays(1)));
        Assert.Equal("2002", punch.DevicePin);

        using var connection = context.Host.Db.Open();
        Assert.Null(connection.ExecuteScalar<string>("SELECT EmployeeId FROM Punches;"));
    }

    [Fact]
    public void PunchImmutabilityMigration_CanBeAppliedTwice()
    {
        using var temp = new TempDatabase();
        temp.Db.Initialize();

        var script = LoadMigrationScript("002_punch_immutability.sql");
        using (var connection = temp.Db.Open())
        {
            connection.Execute(script);
            connection.Execute(script);

            Assert.Equal(1, connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'TR_Punches_NoUpdate';"));
            Assert.Equal(1, connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'TR_Punches_NoDelete';"));
        }

        // A second startup must also be a no-op rather than a re-run or a failure.
        temp.Db.Initialize();

        using var again = temp.Db.Open();
        Assert.Equal(Database.CurrentSchemaVersion, (int)again.ExecuteScalar<long>("PRAGMA user_version;"));
    }

    [Fact]
    public async Task Punches_ResolveEmployeeAtInsertTime_AndRepullIsInert()
    {
        await using var context = new TestHost();
        var employee = NewEmployee("000500", "1001");
        context.Host.EmployeeRepo.Upsert(employee);

        var local = new DateTime(2026, 11, 15, 8, 0, 0);
        Assert.Equal(1, context.Host.PunchRepo.InsertBatch([NewDevicePunch("1001", local)]));

        var inserted = Assert.Single(context.Host.PunchRepo.GetByRange(local.Date, local.Date.AddDays(1)));
        Assert.Equal(employee.Id, inserted.EmployeeId);

        // A second pull of the same terminal record must neither duplicate nor rewrite the stored row.
        var repull = NewDevicePunch("1001", local);
        repull.EmployeeId = null;
        Assert.Equal(0, context.Host.PunchRepo.InsertBatch([repull]));

        var afterRepull = Assert.Single(context.Host.PunchRepo.GetByRange(local.Date, local.Date.AddDays(1)));
        Assert.Equal(inserted.Id, afterRepull.Id);
        Assert.Equal(employee.Id, afterRepull.EmployeeId);
        Assert.Equal(1, context.Host.PunchRepo.CountAll());
    }

    [Fact]
    public async Task Backup_CreatesAVerifiedCopy()
    {
        await using var context = new TestHost();
        var backup = context.Host.Backups.CreateBackup("test");

        Assert.True(File.Exists(backup.Path));
        Assert.True(backup.SizeBytes > 0);
        Assert.Single(context.Host.Backups.ListBackups());
    }

    [Fact]
    public async Task Settings_RoundTripAndAreSeededWithArabicAndWal()
    {
        await using var context = new TestHost();
        Assert.Equal("ar", context.Host.Settings.GetLanguage());
        Assert.Equal("Light", context.Host.Settings.GetTheme());

        context.Host.Settings.SetLanguage("fr");
        context.Host.Settings.SetMonitorIntervalSeconds(45);

        Assert.Equal("fr", context.Host.Settings.GetLanguage());
        Assert.Equal(45, context.Host.Settings.GetMonitorIntervalSeconds());
    }

    [Fact]
    public async Task AuditLog_RecordsSensitiveActions()
    {
        await using var context = new TestHost();
        context.Host.Auth.Login("admin", SeedData.InitialAdminPassword);

        var entries = context.Host.Audit.Recent(10);
        Assert.Contains(entries, e => e.Action == "login.success");
    }

    private static string LoadMigrationScript(string fileName)
    {
        var assembly = typeof(Database).Assembly;
        var resource = assembly.GetManifestResourceNames()
            .Single(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));

        using var stream = assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded migration '{fileName}' is missing.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class TempDatabase : IDisposable
    {
        public TempDatabase()
        {
            DataDirectory = Path.Combine(Path.GetTempPath(), "focus-attendance-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(DataDirectory);
            Db = new Database(Path.Combine(DataDirectory, "focus.db"));
        }

        public string DataDirectory { get; }

        public Database Db { get; }

        public void Dispose()
        {
            Db.Dispose();
            try
            {
                System.IO.Directory.Delete(DataDirectory, recursive: true);
            }
            catch (IOException)
            {
                // SQLite pool may still hold the file; cleanup is best effort in tests.
            }
            catch (UnauthorizedAccessException)
            {
                // Same: cleanup is best effort in tests.
            }
        }
    }

    private static Punch NewDevicePunch(string pin, DateTime local, string serial = "SER-001")
    {
        var utc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
        return new Punch
        {
            DevicePin = pin,
            DeviceSerial = serial,
            PunchTimeLocal = local,
            PunchTimeUtc = utc,
            DedupeKey = DeviceService.BuildDedupeKey(serial, pin, utc),
            Source = PunchSource.Device
        };
    }

    private static Employee NewEmployee(string matricule, string pin) => new()
    {
        Matricule = matricule,
        DevicePin = pin,
        FullNameAr = "موظف تجريبي",
        FirstNameFr = "Test",
        LastNameFr = "Employee",
        HireDate = new DateTime(2026, 1, 1)
    };
}
