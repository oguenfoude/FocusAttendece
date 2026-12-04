using FocusPlus.Application.ViewModels;
using FocusPlus.Data;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;

namespace FocusPlus.Tests;

/// <summary>View-model level checks (no WPF): loading, filtering and counts on real data.</summary>
public sealed class ViewModelTests
{
    private static Employee AddEmployee(Application.AppHost host, string matricule, string pin, string departmentCode)
    {
        var department = host.Organization.GetDepartments().FirstOrDefault(d => d.Code == departmentCode);
        var employee = new Employee
        {
            Matricule = matricule,
            DevicePin = pin,
            FullNameAr = $"موظف {matricule}",
            FirstNameFr = "Test",
            LastNameFr = matricule,
            DepartmentId = department?.Id,
            WorkRuleId = host.Shifts.GetDefault().Id,
            ScheduledWorkDays = WeekDays.Administrative,
            HireDate = new DateTime(2024, 1, 1)
        };
        host.EmployeeRepo.Upsert(employee);
        return employee;
    }

    [Fact]
    public async Task EmployeesViewModel_LoadsDirectoryAndOptions()
    {
        await using var context = new TestHost();
        var host = context.Host;
        AddEmployee(host, "000801", "8001", "DRH");
        AddEmployee(host, "000802", "8002", "DFC");
        AddEmployee(host, "000803", "8003", "DGI");

        var vm = new EmployeesViewModel(host, new NullMessenger());
        await vm.RefreshAsync();

        Assert.Equal(3, vm.Employees.Count);
        Assert.True(vm.Departments.Count >= 10);
        Assert.True(vm.Devices.Count >= 1);
        Assert.True(vm.Shifts.Count >= 2);
        Assert.True(vm.DepartmentOptions.Count >= 10);
    }

    [Fact]
    public async Task EmployeesViewModel_SearchFiltersByNameAndMatricule()
    {
        await using var context = new TestHost();
        var host = context.Host;
        AddEmployee(host, "000811", "8011", "DRH");
        AddEmployee(host, "000812", "8012", "DFC");

        var vm = new EmployeesViewModel(host, new NullMessenger());
        await vm.RefreshAsync();

        vm.Search = "000811";
        Assert.Single(vm.Employees);

        vm.Search = "does-not-exist";
        Assert.Empty(vm.Employees);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(2, vm.Employees.Count);
    }

    [Fact]
    public async Task AttendanceViewModel_LoadsSheetsAndTotals()
    {
        await using var context = new TestHost();
        var host = context.Host;
        var employee = AddEmployee(host, "000821", "8021", "DRH");

        var today = DateTime.Today;
        var workday = today.AddDays(-(((int)today.DayOfWeek + 7) % 7)); // Sunday of the displayed week, always scheduled
        host.PunchRepo.InsertBatch(
        [
            MakePunch(employee, workday.AddHours(8)),
            MakePunch(employee, workday.AddHours(16).AddMinutes(30))
        ]);

        var vm = new AttendanceViewModel(host, new NullMessenger());
        await vm.RefreshAsync();
        vm.WeekCommand.Execute(null);

        Assert.Equal(7, vm.Rows.Count);
        Assert.Contains(vm.Rows, r => r.Date == workday && r.Model.Day.TotalNetMinutes == 450);
        Assert.Contains(vm.Rows, r => r.TotalText == "07:30");
        Assert.True(vm.Employees.Count >= 2);
    }

    [Fact]
    public async Task SettingsViewModel_LoadsRulesDepartmentsAndBackups()
    {
        await using var context = new TestHost();
        var vm = new SettingsViewModel(context.Host, new NullMessenger());
        await vm.RefreshAsync();

        Assert.Equal(2, vm.Rules.Count);
        Assert.True(vm.Departments.Count >= 10);
        Assert.True(vm.RuleOptions.Count >= 2);
        Assert.Single(vm.Operators);
        Assert.True(vm.ScanTimeout > 0);
        Assert.Contains($"v{Data.Database.CurrentSchemaVersion}", vm.DbSchema, StringComparison.Ordinal);
        Assert.True(vm.DbJournal.Length > 0);
    }

    [Fact]
    public async Task DevicesViewModel_LoadsRegisteredDevices()
    {
        await using var context = new TestHost();
        var host = context.Host;
        host.DeviceRepo.Upsert(new Device { Name = "A", IpAddress = "192.168.1.10", SerialNumber = "S1" });
        host.DeviceRepo.Upsert(new Device { Name = "B", IpAddress = "192.168.1.11", SerialNumber = "S2" });

        var vm = new DevicesViewModel(host, new NullMessenger());
        await vm.RefreshAsync();

        Assert.Equal(2, vm.Devices.Count);
        Assert.NotNull(vm.SelectedDevice);
        Assert.Contains("4370", vm.SdkStatus, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DevicesViewModel_ShowArchivedIncludesArchivedDevices()
    {
        await using var context = new TestHost();
        var host = context.Host;
        host.DeviceRepo.Upsert(new Device { Name = "A", IpAddress = "192.168.1.10", SerialNumber = "S1" });
        host.DeviceRepo.Upsert(new Device
        {
            Name = "B",
            IpAddress = "192.168.1.11",
            SerialNumber = "S2",
            IsArchived = true
        });

        var vm = new DevicesViewModel(host, new NullMessenger());
        await vm.RefreshAsync();

        Assert.False(vm.ShowArchived);
        Assert.Single(vm.Devices);

        var notified = new List<string?>();
        vm.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        vm.ShowArchived = true;

        Assert.Contains(nameof(DevicesViewModel.ShowArchived), notified);
        Assert.Equal(2, vm.Devices.Count);
    }

    [Fact]
    public async Task Login_WithMustChangePassword_DoesNotNavigate()
    {
        await using var context = new TestHost();
        var messenger = new NullMessenger();
        var vm = new LoginViewModel(context.Host, messenger);
        var navigated = 0;
        vm.SignedIn += () => navigated++;

        vm.Username = "admin";
        vm.Password = SeedData.InitialAdminPassword;
        vm.LoginCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBusy, TimeSpan.FromSeconds(10));

        Assert.Equal(0, navigated);
        Assert.True(vm.RequiresPasswordChange);
        Assert.False(vm.IsLoginFormVisible);
        Assert.True(context.Host.Session.IsSignedIn);
        Assert.True(context.Host.Session.MustChangePassword);
        Assert.Empty(messenger.Messages);
    }

    [Fact]
    public async Task ChangePassword_RejectsWeakOrMismatchedPassword()
    {
        await using var context = new TestHost();
        var messenger = new NullMessenger();
        var vm = new LoginViewModel(context.Host, messenger);
        var navigated = 0;
        vm.SignedIn += () => navigated++;

        vm.Username = "admin";
        vm.Password = SeedData.InitialAdminPassword;
        vm.LoginCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.RequiresPasswordChange, TimeSpan.FromSeconds(10));

        vm.NewPassword = "short";
        vm.ConfirmPassword = "short";
        vm.ChangePasswordCommand.Execute(null);
        Assert.NotNull(vm.ErrorText);
        Assert.Contains("8", vm.ErrorText!, StringComparison.Ordinal);
        Assert.True(vm.RequiresPasswordChange);
        Assert.Equal(0, navigated);

        vm.NewPassword = "NewPassword@2026";
        vm.ConfirmPassword = "NewPassword@2027";
        vm.ChangePasswordCommand.Execute(null);
        Assert.NotNull(vm.ErrorText);
        Assert.True(vm.RequiresPasswordChange);
        Assert.Equal(0, navigated);
        Assert.False(context.Host.Auth.Login("admin", "NewPassword@2026").Success);
        Assert.True(context.Host.Auth.Login("admin", SeedData.InitialAdminPassword).Success);
        Assert.NotEmpty(messenger.Messages);
    }

    [Fact]
    public async Task ChangePassword_SuccessNavigatesToShell()
    {
        await using var context = new TestHost();
        var messenger = new NullMessenger();
        var vm = new LoginViewModel(context.Host, messenger);
        var navigated = 0;
        vm.SignedIn += () => navigated++;

        vm.Username = "admin";
        vm.Password = SeedData.InitialAdminPassword;
        vm.LoginCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.RequiresPasswordChange, TimeSpan.FromSeconds(10));

        vm.NewPassword = "NewPassword@2026";
        vm.ConfirmPassword = "NewPassword@2026";
        vm.ChangePasswordCommand.Execute(null);
        await WaitUntilAsync(() => navigated == 1 && !vm.IsBusy, TimeSpan.FromSeconds(10));

        Assert.Equal(1, navigated);
        Assert.False(vm.RequiresPasswordChange);
        Assert.True(vm.IsLoginFormVisible);
        Assert.False(context.Host.Session.MustChangePassword);
        Assert.True(context.Host.Session.IsSignedIn);
        Assert.True(context.Host.Auth.Login("admin", "NewPassword@2026").Success);
        Assert.Contains(messenger.Messages, m => m.StartsWith("Success:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancelPasswordChange_ReturnsToCredentialForm()
    {
        await using var context = new TestHost();
        var vm = new LoginViewModel(context.Host, new NullMessenger());
        vm.Username = "admin";
        vm.Password = SeedData.InitialAdminPassword;
        vm.LoginCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsBusy && vm.RequiresPasswordChange, TimeSpan.FromSeconds(10));

        vm.CancelPasswordChangeCommand.Execute(null);

        Assert.False(vm.RequiresPasswordChange);
        Assert.True(vm.IsLoginFormVisible);
        Assert.False(context.Host.Session.IsSignedIn);
        Assert.False(context.Host.Session.MustChangePassword);
        Assert.Empty(vm.NewPassword);
    }

    [Fact]
    public async Task Login_WithoutPasswordChangeGate_Navigates()
    {
        await using var context = new TestHost();
        var vm = new LoginViewModel(context.Host, new NullMessenger());
        var navigated = 0;
        vm.SignedIn += () => navigated++;

        Assert.True(context.Host.Auth.CreateOperator("operator", "Operator@2026", "Opérateur", "system").Success);

        vm.Username = "operator";
        vm.Password = "Operator@2026";
        vm.LoginCommand.Execute(null);
        await WaitUntilAsync(() => navigated == 1 && !vm.IsBusy, TimeSpan.FromSeconds(10));

        Assert.Equal(1, navigated);
        Assert.False(vm.RequiresPasswordChange);
        Assert.True(vm.IsLoginFormVisible);
        Assert.False(context.Host.Session.MustChangePassword);
        Assert.True(context.Host.Session.IsSignedIn);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(condition());
    }

    private static Punch MakePunch(Employee employee, DateTime local) => new()
    {
        EmployeeId = employee.Id,
        DevicePin = employee.DevicePin!,
        DeviceSerial = "TEST",
        PunchTimeLocal = local,
        PunchTimeUtc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime(),
        DedupeKey = $"{employee.DevicePin}|{local:O}",
        Source = PunchSource.Device
    };
}
