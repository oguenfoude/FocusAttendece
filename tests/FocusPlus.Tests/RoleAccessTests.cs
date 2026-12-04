using FocusPlus.Application;
using FocusPlus.Application.Security;
using FocusPlus.Application.ViewModels;
using FocusPlus.Data;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Tests;

/// <summary>
/// Role matrix: the seeded SuperAdmin passes every permission, an Operator passes exactly the
/// daily attendance-desk list, and a denied action changes nothing (no backup file, no user row).
/// </summary>
public sealed class RoleAccessTests
{
    /// <summary>The complete Operator allow-list, in the order documented in docs/ROLES.md.</summary>
    private static readonly Permission[] OperatorAllowed =
    [
        Permission.ViewDashboard,
        Permission.ViewAttendance,
        Permission.ViewEmployees,
        Permission.ViewDevices,
        Permission.ManageEmployees,
        Permission.ManageAttendance,
        Permission.ExportData,
        Permission.PullPunches,
        Permission.ChangeOwnPassword,
        Permission.ManagePreferences
    ];

    private static AppUser SignIn(AppHost host, string username, string password)
    {
        var result = host.Auth.Login(username, password);
        Assert.True(result.Success, $"Login for '{username}' failed: {result.Error}");
        Assert.NotNull(result.User);
        host.Session.SignIn(result.User!);
        return result.User!;
    }

    private static void SignInAdmin(AppHost host) =>
        SignIn(host, "admin", SeedData.InitialAdminPassword);

    private static int BackupFileCount(AppHost host) =>
        Directory.Exists(host.Db.BackupDirectory)
            ? Directory.GetFiles(host.Db.BackupDirectory).Length
            : 0;

    [Fact]
    public async Task SuperAdmin_CanEveryPermission()
    {
        await using var context = new TestHost();
        var host = context.Host;
        SignInAdmin(host);

        Assert.True(host.Access.IsSuperAdmin);
        foreach (var permission in Enum.GetValues<Permission>())
        {
            Assert.True(host.Access.Can(permission), $"SuperAdmin was denied {permission}.");
            Assert.True(host.Access.Ensure(permission).Success, $"Ensure({permission}) failed for SuperAdmin.");
        }
    }

    [Fact]
    public async Task Operator_PassesExactlyTheDeskMatrix()
    {
        await using var context = new TestHost();
        var host = context.Host;

        Assert.True(host.Auth.CreateOperator("op_roles", "Operator@2026", "Op", "admin").Success);
        var user = SignIn(host, "op_roles", "Operator@2026");

        Assert.False(host.Access.IsSuperAdmin);
        Assert.Equal(UserRole.Operator, user.Role);

        var allowed = new List<Permission>();
        foreach (var permission in Enum.GetValues<Permission>())
        {
            if (host.Access.Can(permission))
            {
                allowed.Add(permission);
            }
        }

        Assert.Equal(OperatorAllowed.OrderBy(p => p), allowed.OrderBy(p => p));

        foreach (var permission in OperatorAllowed)
        {
            Assert.True(host.Access.Can(permission), $"Operator should be allowed {permission}.");
        }

        foreach (var permission in Enum.GetValues<Permission>().Except(OperatorAllowed))
        {
            Assert.False(host.Access.Can(permission), $"Operator should be denied {permission}.");
            Assert.Equal(ErrorCodes.Forbidden, host.Access.Ensure(permission).ErrorCode);
        }
    }

    [Fact]
    public async Task Operator_DeniedCommands_AreDisabledAndDeskCommandsAreEnabled()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var messenger = new NullMessenger();

        Assert.True(host.Auth.CreateOperator("op_roles", "Operator@2026", "Op", "admin").Success);
        SignIn(host, "op_roles", "Operator@2026");

        var settings = new SettingsViewModel(host, messenger);
        Assert.False(settings.RestoreBackupCommand.CanExecute(null));
        Assert.False(settings.BackupNowCommand.CanExecute(null));
        Assert.False(settings.CreateOperatorCommand.CanExecute(null));
        Assert.False(settings.NewRuleCommand.CanExecute(null));
        Assert.False(settings.SaveRuleCommand.CanExecute(null));
        Assert.False(settings.CanManageBackups);
        Assert.False(settings.CanRestoreBackups);
        Assert.False(settings.CanManageRules);
        Assert.False(settings.CanManageDepartments);
        Assert.False(settings.CanManageOperators);
        Assert.False(settings.CanManageBranding);

        // The desk path stays open: daily exceptions are the Operator's core job.
        host.EmployeeRepo.Upsert(new Employee
        {
            Matricule = "000900",
            DevicePin = "9001",
            FullNameAr = "موظف الأدوار",
            FirstNameFr = "Role",
            LastNameFr = "Operator",
            WorkRuleId = host.Shifts.GetDefault().Id,
            ScheduledWorkDays = WeekDays.Administrative,
            HireDate = new DateTime(2026, 1, 1)
        });

        var attendance = new AttendanceViewModel(host, messenger);
        await attendance.RefreshAsync();
        attendance.SelectedRow = attendance.Rows.FirstOrDefault();
        Assert.NotNull(attendance.SelectedRow);
        Assert.True(attendance.AddExceptionCommand.CanExecute(null));

        host.DeviceRepo.Upsert(new Device
        {
            Name = "Desk terminal",
            IpAddress = "192.168.1.90",
            SerialNumber = "ROLE-900"
        });

        var devices = new DevicesViewModel(host, messenger);
        await devices.RefreshAsync();
        Assert.NotNull(devices.SelectedDevice);
        Assert.True(devices.PullCommand.CanExecute(null));
        Assert.False(devices.AddByIpCommand.CanExecute(null));
        Assert.False(devices.SaveDeviceCommand.CanExecute(null));
        Assert.False(devices.ImportAllUsersCommand.CanExecute(null));
    }

    [Fact]
    public async Task Operator_DeniedRestore_IsForbiddenAndChangesNothing()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var messenger = new NullMessenger();

        SignInAdmin(host);
        var backup = host.Settings.CreateBackup("admin");
        Assert.True(backup.Success, $"Backup creation failed: {backup.ErrorCode} {backup.ErrorMessage}");

        var filesBefore = BackupFileCount(host);

        Assert.True(host.Auth.CreateOperator("op_roles", "Operator@2026", "Op", "admin").Success);
        SignIn(host, "op_roles", "Operator@2026");
        var usersBefore = host.Users.Count();

        // Service-level guard.
        var guard = host.Access.Ensure(Permission.RestoreBackups);
        Assert.False(guard.Success);
        Assert.Equal(ErrorCodes.Forbidden, guard.ErrorCode);

        // Command path: the operator can see the backup list, selects a restorable file, is denied.
        var settings = new SettingsViewModel(host, messenger);
        await settings.RefreshAsync();
        settings.SelectedBackup = settings.Backups.FirstOrDefault(b => b.CanRestore);
        Assert.NotNull(settings.SelectedBackup);
        Assert.False(settings.RestoreBackupCommand.CanExecute(null));

        var result = await settings.RestoreSelectedBackupAsync();
        Assert.False(result.Success);
        Assert.Equal(ErrorCodes.Forbidden, result.ErrorCode);
        Assert.NotEmpty(messenger.Messages);
        Assert.Contains(messenger.Messages, m => m.StartsWith("Warning:", StringComparison.Ordinal));

        Assert.Equal(filesBefore, BackupFileCount(host));
        Assert.Equal(usersBefore, host.Users.Count());
    }

    [Fact]
    public async Task SuperAdmin_CommandsAreEnabled_AndCanCreateAnOperator()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var messenger = new NullMessenger();

        SignInAdmin(host);
        Assert.True(host.Settings.CreateBackup("admin").Success);

        var settings = new SettingsViewModel(host, messenger);
        await settings.RefreshAsync();
        settings.SelectedBackup = settings.Backups.FirstOrDefault(b => b.CanRestore);
        Assert.NotNull(settings.SelectedBackup);

        Assert.True(settings.BackupNowCommand.CanExecute(null));
        Assert.True(settings.RestoreBackupCommand.CanExecute(null));
        Assert.True(settings.CreateOperatorCommand.CanExecute(null));
        Assert.True(settings.OpenBackupFolderCommand.CanExecute(null));
        Assert.True(settings.CanManageBackups);
        Assert.True(settings.CanRestoreBackups);
        Assert.True(settings.CanManageRules);
        Assert.True(settings.CanManageDepartments);
        Assert.True(settings.CanManageOperators);
        Assert.True(settings.CanManageBranding);

        settings.NewRuleCommand.Execute(null);
        Assert.NotNull(settings.RuleEditor);
        Assert.True(settings.SaveRuleCommand.CanExecute(null));

        settings.OperatorUsername = "op_admin_created";
        settings.OperatorPassword = "Operator@2026";
        settings.OperatorDisplayName = "Created by admin";
        var created = await settings.CreateOperatorAsync();

        Assert.True(created.Success, $"CreateOperator failed: {created.ErrorCode} {created.Detail}");
        var stored = host.Users.GetByUsername("op_admin_created");
        Assert.NotNull(stored);
        Assert.Equal(UserRole.Operator, stored!.Role);
        Assert.Contains(messenger.Messages, m => m.StartsWith("Success:", StringComparison.Ordinal));
    }
}
