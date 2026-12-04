using FocusPlus.Application.Security;
using FocusPlus.Application.Services;
using FocusPlus.Data;
using FocusPlus.Data.Consolidation;
using FocusPlus.Data.Repositories;
using FocusPlus.Hardware;
using Microsoft.Data.Sqlite;

namespace FocusPlus.Application;

/// <summary>
/// Composition root: owns the SQLite database, every repository and service, and the background
/// device monitor. Created once at startup; also used directly by the automated tests.
/// </summary>
public sealed class AppHost : IAsyncDisposable
{
    public AppHost(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = Path.GetFullPath(dataDirectory);
        System.IO.Directory.CreateDirectory(DataDirectory);

        Db = new Database(Path.Combine(DataDirectory, "focus-attendance.db"));
        Logger = new AppLogger(Path.Combine(DataDirectory, "Logs"));
        Access = new AccessService(Session);

        Sites = new SiteRepository(Db);
        Departments = new DepartmentRepository(Db);
        LegalProfiles = new LegalProfileRepository(Db);
        Holidays = new PublicHolidayRepository(Db);
        SiteImports = new SiteImportRepository(Db);
        WorkRules = new WorkRuleRepository(Db);
        EmployeeRepo = new EmployeeRepository(Db);
        DeviceRepo = new DeviceRepository(Db);
        PunchRepo = new PunchRepository(Db);
        AdjustmentRepo = new AttendanceAdjustmentRepository(Db);
        Audit = new AuditRepository(Db);
        HardwareLogs = new HardwareOperationLogRepository(Db);
        Users = new AppUserRepository(Db);
        Preferences = new SettingsRepository(Db);

        Backups = new BackupService(Db, logError: Logger.Error);
        Logger.Info("ZKTeco engine: native port-4370 protocol (cross-platform, no vendor SDK).");
        Hardware = new ZkHardwareService();

        Auth = new AuthService(Users, Audit);
        Organization = new OrganizationService(Sites, Departments, Audit);
        Shifts = new WorkRuleService(WorkRules, Audit, LegalProfiles);
        EmployeeDirectory = new EmployeeService(EmployeeRepo, Departments, WorkRules, DeviceRepo, Audit, HardwareLogs, Hardware);
        Devices = new DeviceService(DeviceRepo, EmployeeRepo, PunchRepo, Audit, HardwareLogs, Hardware, Logger);
        Attendance = new AttendanceService(EmployeeRepo, Departments, WorkRules, PunchRepo, AdjustmentRepo, DeviceRepo, Audit);
        Dashboard = new DashboardService(Attendance, Devices, PunchRepo, Departments, WorkRules, EmployeeRepo);
        Settings = new SettingsService(Db, Backups, Preferences, Users, Auth, Audit);
        Monitor = new DeviceMonitorService(Devices, Logger);
        BackupScheduler = new BackupSchedulerService(Backups, Logger);
        Consolidation = new ConsolidationStore(Db);
        Packages = new PackageService(Consolidation);
        Payroll = new PayrollService(this);

        // A restore replaces the live database file, so both background loops are suspended for
        // the swap and resumed afterwards (see the handlers below).
        Backups.BeforeDatabaseSwap = SuspendForDatabaseSwap;
        Backups.AfterDatabaseSwap = ResumeAfterDatabaseSwap;
    }

    private static readonly TimeSpan RestoreStopTimeout = TimeSpan.FromSeconds(10);
    private readonly object _restoreGate = new();
    private bool _swapSuspended;
    private bool _monitorWasRunning;
    private bool _schedulerWasRunning;
    private bool _disposed;

    public string DataDirectory { get; }

    public Database Db { get; }

    public AppLogger Logger { get; }

    public AppSession Session { get; } = new();

    /// <summary>Role gate shared by every view-model; built from the live <see cref="Session"/>.</summary>
    public AccessService Access { get; }

    public SiteRepository Sites { get; }

    public DepartmentRepository Departments { get; }

    public LegalProfileRepository LegalProfiles { get; }

    public PublicHolidayRepository Holidays { get; }

    public SiteImportRepository SiteImports { get; }

    public WorkRuleRepository WorkRules { get; }

    public EmployeeRepository EmployeeRepo { get; }

    public DeviceRepository DeviceRepo { get; }

    public PunchRepository PunchRepo { get; }

    public AttendanceAdjustmentRepository AdjustmentRepo { get; }

    public AuditRepository Audit { get; }

    public HardwareOperationLogRepository HardwareLogs { get; }

    public AppUserRepository Users { get; }

    public SettingsRepository Preferences { get; }

    public BackupService Backups { get; }

    public ZkHardwareService Hardware { get; }

    public AuthService Auth { get; }

    public OrganizationService Organization { get; }

    public WorkRuleService Shifts { get; }

    public EmployeeService EmployeeDirectory { get; }

    public DeviceService Devices { get; }

    public AttendanceService Attendance { get; }

    public DashboardService Dashboard { get; }

    public SettingsService Settings { get; }

    public DeviceMonitorService Monitor { get; }

    public BackupSchedulerService BackupScheduler { get; }

    /// <summary>Deterministic `.fpcpkg` export and transactional merge store.</summary>
    public ConsolidationStore Consolidation { get; }

    /// <summary>AES-256-GCM package container around <see cref="Consolidation"/>.</summary>
    public PackageService Packages { get; }

    /// <summary>Payroll priced from the verified attendance sheet.</summary>
    public PayrollService Payroll { get; }

    public static string DefaultDataDirectory
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FocusPlus");
            }

            if (OperatingSystem.IsMacOS())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library", "Application Support", "FocusPlus");
            }

            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var root = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
                : xdg;
            return Path.Combine(root, "FocusPlus");
        }
    }

    /// <summary>
    /// Takes a pre-migration backup when the database already exists, creates the schema,
    /// seeds the OPGI baseline and starts the 4-hour rolling backup loop.
    /// </summary>
    public void Initialize(bool createStartupBackup = true)
    {
        var existed = File.Exists(Db.DatabasePath);
        if (existed && createStartupBackup)
        {
            try
            {
                var backup = Backups.CreateBackup("startup");
                Logger.Info($"Pre-migration backup: {backup.Path}");
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                Logger.Error("Pre-migration backup failed.", ex);
            }
        }

        Db.Initialize();

        Session.IsArabic = Settings.GetLanguage() != "fr";
        Monitor.IntervalSeconds = Settings.GetMonitorIntervalSeconds();
        Logger.Info($"Database ready at {Db.DatabasePath} (schema v{Db.GetInfo().SchemaVersion}).");
    }

    public void StartBackgroundServices()
    {
        try
        {
            BackupScheduler.DailyTime = Settings.GetDailyBackupTime();
            BackupScheduler.KeepDays = Settings.GetBackupKeepDays();
            BackupScheduler.KeepMonthly = Settings.GetBackupKeepMonthly();
        }
        catch (SqliteException ex)
        {
            Logger.Error("The stored backup policy could not be read; scheduler defaults are used.", ex);
        }

        Monitor.Start();
        BackupScheduler.Start();
    }

    public void StartMonitoring() => StartBackgroundServices();

    /// <summary>
    /// BackupService hook: stops both background loops before the live database file is replaced.
    /// Runs on the restore thread and never throws; a loop that cannot stop in time is logged and
    /// the restore still proceeds.
    /// </summary>
    private void SuspendForDatabaseSwap()
    {
        bool monitor;
        bool scheduler;
        lock (_restoreGate)
        {
            if (_swapSuspended)
            {
                return;
            }

            _swapSuspended = true;
            _monitorWasRunning = Monitor.IsRunning;
            _schedulerWasRunning = BackupScheduler.IsRunning;
            monitor = _monitorWasRunning;
            scheduler = _schedulerWasRunning;
        }

        StopForRestore(BackupScheduler.StopAsync, "backup scheduler", scheduler);
        StopForRestore(Monitor.StopAsync, "device monitor", monitor);
    }

    /// <summary>
    /// BackupService hook: restarts the loops that were running before the swap, whether the
    /// restore succeeded or failed. Never throws.
    /// </summary>
    private void ResumeAfterDatabaseSwap()
    {
        bool monitor;
        bool scheduler;
        lock (_restoreGate)
        {
            if (!_swapSuspended)
            {
                return;
            }

            _swapSuspended = false;
            monitor = _monitorWasRunning;
            scheduler = _schedulerWasRunning;
        }

        StartForRestore(BackupScheduler.Start, "backup scheduler", scheduler);
        StartForRestore(Monitor.Start, "device monitor", monitor);
    }

    private void StopForRestore(Func<Task> stop, string name, bool wasRunning)
    {
        if (!wasRunning)
        {
            return;
        }

        try
        {
            // Bounded wait: the loop may be inside a backup that is itself blocked on the restore gate.
            if (!stop().Wait(RestoreStopTimeout))
            {
                Logger.Error($"The {name} did not stop within {RestoreStopTimeout.TotalSeconds:0}s before the database swap.");
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"The {name} could not be stopped before the database swap.", ex);
        }
    }

    private void StartForRestore(Action start, string name, bool wasRunning)
    {
        if (!wasRunning)
        {
            return;
        }

        try
        {
            start();
        }
        catch (Exception ex)
        {
            Logger.Error($"The {name} could not be restarted after the database restore.", ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Backups.BeforeDatabaseSwap = static () => { };
        Backups.AfterDatabaseSwap = static () => { };

        await BackupScheduler.StopAsync().ConfigureAwait(false);
        await Monitor.StopAsync().ConfigureAwait(false);
        Backups.Dispose();
        Db.Dispose();
    }
}
