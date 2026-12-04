using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Dapper;
using FocusPlus.Application;
using FocusPlus.Application.Services;
using FocusPlus.Domain;
using FocusPlus.Domain.Entities;
using FocusPlus.Hardware;
using Xunit.Abstractions;

namespace FocusPlus.Tests;

/// <summary>
/// One deterministic operator journey on a fresh database: login gate, operator creation,
/// employee creation, real device-protocol pull (loopback fake terminal), seven-day attendance,
/// manual completion, leave, exports, daily backup and the audit trail.
/// </summary>
public sealed class EndToEndFlowTests(ITestOutputHelper output)
{
    private static readonly DateTime Sunday = new(2026, 1, 4);
    private static readonly DateTime Saturday = Sunday.AddDays(6);

    private readonly List<string> _failures = [];
    private readonly HashSet<int> _failedSteps = [];

    [Fact]
    public async Task FullOperatorJourney_OnFreshDatabase()
    {
        Assert.Equal(DayOfWeek.Sunday, Sunday.DayOfWeek);
        Assert.Equal(DayOfWeek.Saturday, Saturday.DayOfWeek);
        for (var index = 0; index < 7; index++)
        {
            Assert.Equal((DayOfWeek)index, Sunday.AddDays(index).DayOfWeek);
        }

        var scans = BuildWeekScans();
        using var terminal = new FakePunchTerminal(scans, "1001");
        await using var context = new TestHost();
        var host = context.Host;

        // 1. Login gate: first-run password change.
        var adminLogin = host.Auth.Login("admin", "Admin@2026");
        Require(adminLogin.Success && adminLogin.User is not null, "seed admin login must succeed");
        var admin = adminLogin.User!;
        CheckTrue(1, "admin starts with MustChangePassword", admin.MustChangePassword);

        var changed = host.Auth.ChangePassword(admin, "Admin@2026", "NewPass@2026");
        Require(changed.Success, $"admin password change failed: {changed.ErrorCode}");
        CheckTrue(1, "MustChangePassword cleared", !admin.MustChangePassword);

        var relogin = host.Auth.Login("admin", "NewPass@2026");
        CheckTrue(1, "re-login with new password succeeds", relogin.Success);
        CheckTrue(1, "re-login user has MustChangePassword false", relogin.User is { MustChangePassword: false });
        CheckTrue(1, "old password is rejected", !host.Auth.Login("admin", "Admin@2026").Success);

        // 2. Operator account and role.
        var createdOperator = host.Auth.CreateOperator("op1", "Operator@2026", "Operateur E2E", "admin");
        Require(createdOperator.Success, $"operator creation failed: {createdOperator.ErrorCode}");
        var operatorLogin = host.Auth.Login("op1", "Operator@2026");
        Require(operatorLogin.Success && operatorLogin.User is not null, "operator login must succeed");
        CheckEq(2, "operator role", UserRole.Operator, operatorLogin.User!.Role);

        // 3. Employee with a real hourly rate.
        var employee = new Employee
        {
            Matricule = "E2E-001",
            DevicePin = "1001",
            FullNameAr = "موظف اختبار",
            FirstNameFr = "E2E",
            LastNameFr = "Employee",
            HireDate = new DateTime(2026, 1, 1),
            WorkRuleId = host.Shifts.GetDefault().Id,
            ScheduledWorkDays = WeekDays.Administrative,
            HourlyRateDzd = 500m,
            OvertimeMultiplier = 1.25m
        };
        var savedEmployee = host.EmployeeDirectory.Save(employee, "op1");
        Require(savedEmployee.Success, $"employee save failed: {savedEmployee.ErrorCode}");

        // 4. Register the terminal through the service, then pull through the real protocol.
        var (deviceResult, device) = host.Devices.AddFromScan(
            new DiscoveredDevice
            {
                IpAddress = "127.0.0.1",
                Port = terminal.Port,
                Responded = true,
                Status = DiscoveryStatus.Verified,
                Snapshot = new DeviceSnapshot
                {
                    IpAddress = "127.0.0.1",
                    Port = terminal.Port,
                    SerialNumber = "E2E-SN-1",
                    ModelName = "UF100 Plus-S",
                    FirmwareVersion = "6.60.1.0",
                    Platform = "ZEM560",
                    DeviceClock = Sunday.AddHours(7),
                    PunchCount = scans.Count,
                    LatencyMs = 1
                }
            },
            "E2E Terminal",
            0,
            "op1");
        Require(deviceResult.Success && device is not null, $"device registration failed: {deviceResult.ErrorCode}");

        var firstPull = await host.Devices.PullPunchesAsync(device!.Id, "op1");
        Require(firstPull.Success, $"first pull failed: {firstPull.Message}");
        CheckEq(4, "first pull fetched", scans.Count, firstPull.Fetched);
        CheckEq(4, "first pull inserted", scans.Count, firstPull.Inserted);

        var secondPull = await host.Devices.PullPunchesAsync(device.Id, "op1");
        CheckTrue(4, "second pull succeeds", secondPull.Success, secondPull.Message);
        CheckEq(4, "second pull inserted", 0, secondPull.Inserted);

        // 5. Seven-day attendance contract.
        var week = host.Attendance.GetSheet(new AttendanceQuery
        {
            From = Sunday,
            To = Saturday,
            EmployeeId = employee.Id
        });

        CheckEq(5, "seven day rows", 7, week.Rows.Count);
        PrintWeek("WEEK AFTER DEVICE PULL", week);

        var expected = new[]
        {
            new ExpectedDay(Sunday, "07:55,12:05,12:55,16:35", AttendanceStatus.Present, 460, 10, 0, 0),
            new ExpectedDay(Sunday.AddDays(1), "08:10,16:40", AttendanceStatus.Present, 440, 10, 0, 0),
            new ExpectedDay(Sunday.AddDays(2), "08:00", AttendanceStatus.MissingOutScan, 0, 0, 0, 0),
            new ExpectedDay(Sunday.AddDays(3), "08:00,12:00,13:00", AttendanceStatus.MissingOutScan, 240, 0, 0, 0),
            new ExpectedDay(Sunday.AddDays(4), "08:20,16:00", AttendanceStatus.LateAndEarlyLeave, 400, 0, 5, 25),
            new ExpectedDay(Sunday.AddDays(5), "09:00,13:00", AttendanceStatus.ExtraDay, 0, 240, 0, 0),
            new ExpectedDay(Saturday, string.Empty, AttendanceStatus.RestDay, 0, 0, 0, 0)
        };

        foreach (var contract in expected)
        {
            var row = week.Rows.SingleOrDefault(r => r.Day.Date == contract.Date);
            if (row is null)
            {
                AddFailure(5, $"missing row for {contract.Date:yyyy-MM-dd}");
                continue;
            }

            var day = row.Day;
            CheckEq(5, $"{contract.Date:yyyy-MM-dd} scans", contract.Scans, ScanList(host, employee.Id, contract.Date));
            CheckEq(5, $"{contract.Date:yyyy-MM-dd} status", contract.Status, day.Status);
            CheckEq(5, $"{contract.Date:yyyy-MM-dd} regular", contract.Regular, day.RegularWorkedMinutes);
            CheckEq(5, $"{contract.Date:yyyy-MM-dd} extra", contract.Extra, day.ExtraWorkedMinutes);
            CheckEq(5, $"{contract.Date:yyyy-MM-dd} late", contract.Late, day.LateMinutes);
            CheckEq(5, $"{contract.Date:yyyy-MM-dd} early", contract.Early, day.EarlyLeaveMinutes);
        }

        var sunday = week.Rows.Single(r => r.Day.Date == Sunday).Day;
        var monday = week.Rows.Single(r => r.Day.Date == Sunday.AddDays(1)).Day;
        CheckEq(5, "Sunday break minutes", 0, sunday.BreakMinutes);
        CheckEq(5, "Monday break minutes", 60, monday.BreakMinutes);
        CheckTrue(5, "Sunday earned amount is non-zero", sunday.EarnedAmountDzd > 0m, sunday.EarnedAmountDzd.ToString(CultureInfo.InvariantCulture));

        // 6. Manual completion of Tuesday's missing out-scan.
        var tuesday = Sunday.AddDays(2);
        var manual = host.Attendance.AddManualPunch(employee.Id, tuesday, new TimeSpan(17, 0, 0), "missing out-scan verified", "op1");
        Require(manual.Success, $"manual punch failed: {manual.ErrorCode}");

        var tuesdayDetail = host.Attendance.GetDayDetail(employee.Id, tuesday);
        Require(tuesdayDetail is not null, "Tuesday detail missing after manual punch");
        CheckEq(6, "Tuesday status after manual punch", AttendanceStatus.Present, tuesdayDetail!.Result.Status);
        CheckTrue(6, "Tuesday regular minutes are non-zero", tuesdayDetail.Result.RegularWorkedMinutes > 0, tuesdayDetail.Result.RegularWorkedMinutes.ToString(CultureInfo.InvariantCulture));

        // 7. Full-day annual leave for a second employee.
        var leaveEmployee = new Employee
        {
            Matricule = "E2E-002",
            DevicePin = "1002",
            FullNameAr = "موظفة اختبار",
            FirstNameFr = "E2E",
            LastNameFr = "Leave",
            HireDate = new DateTime(2026, 1, 1),
            WorkRuleId = host.Shifts.GetDefault().Id,
            ScheduledWorkDays = WeekDays.Administrative,
            HourlyRateDzd = 500m
        };
        var savedLeaveEmployee = host.EmployeeDirectory.Save(leaveEmployee, "op1");
        Require(savedLeaveEmployee.Success, $"leave employee save failed: {savedLeaveEmployee.ErrorCode}");

        var wednesday = Sunday.AddDays(3);
        var leave = host.Attendance.AddException(
            leaveEmployee.Id,
            AdjustmentKind.AnnualLeave,
            wednesday,
            null,
            null,
            0,
            "CA-2026-01",
            "Full-day annual leave",
            "op1");
        Require(leave.Success, $"leave adjustment failed: {leave.ErrorCode}");

        var leaveSheet = host.Attendance.GetSheet(new AttendanceQuery
        {
            From = wednesday,
            To = wednesday,
            EmployeeId = leaveEmployee.Id
        });
        var leaveRow = leaveSheet.Rows.SingleOrDefault();
        Require(leaveRow is not null, "leave row missing");
        CheckEq(7, "leave status", AttendanceStatus.Leave, leaveRow!.Day.Status);
        CheckEq(7, "leave credited minutes", 450, leaveRow.Day.CreditedMinutes);
        CheckEq(7, "leave effective minutes", 450, leaveRow.Day.EffectiveTotalMinutes);

        var finalWeek = host.Attendance.GetSheet(new AttendanceQuery
        {
            From = Sunday,
            To = Saturday,
            EmployeeId = employee.Id
        });
        PrintWeek("WEEK AFTER MANUAL COMPLETION", finalWeek);

        // 8. CSV and printable HTML exports.
        var csvPath = Path.Combine(context.DataDirectory, "e2e-sheet.csv");
        var htmlPath = Path.Combine(context.DataDirectory, "e2e-sheet.html");
        host.Attendance.ExportCsv(finalWeek, csvPath, arabic: false);
        host.Attendance.ExportHtmlReport(finalWeek, htmlPath, arabic: true);

        CheckTrue(8, "CSV file exists", File.Exists(csvPath), csvPath);
        CheckTrue(8, "HTML file exists", File.Exists(htmlPath), htmlPath);

        var csv = await File.ReadAllTextAsync(csvPath);
        CheckTrue(8, "CSV contains the matricule", csv.Contains("E2E-001", StringComparison.Ordinal));

        var csvBytes = await File.ReadAllBytesAsync(csvPath);
        var hasBom = csvBytes.Length >= 3 && csvBytes[0] == 0xEF && csvBytes[1] == 0xBB && csvBytes[2] == 0xBF;
        CheckTrue(8, "CSV has no UTF-8 BOM", !hasBom,
            hasBom ? "first bytes are EF BB BF" : "first bytes are clean");

        var html = await File.ReadAllTextAsync(htmlPath);
        CheckTrue(8, "HTML contains a table", html.Contains("<table", StringComparison.Ordinal));
        CheckTrue(8, "HTML contains the matricule", html.Contains("E2E-001", StringComparison.Ordinal));

        // 9. Daily backup is idempotent for the local date.
        var firstBackup = host.Backups.CreateDailyBackup();
        CheckTrue(9, "first daily backup succeeds", firstBackup.Success, firstBackup.ErrorMessage ?? firstBackup.ErrorCode ?? string.Empty);
        if (firstBackup.Path is not null)
        {
            CheckTrue(9, "daily backup file exists", File.Exists(firstBackup.Path), firstBackup.Path);
        }
        else
        {
            AddFailure(9, "daily backup returned no path");
        }

        var secondBackup = host.Backups.CreateDailyBackup();
        CheckTrue(9, "second daily backup succeeds", secondBackup.Success, secondBackup.ErrorMessage ?? secondBackup.ErrorCode ?? string.Empty);
        CheckTrue(9, "second daily backup reports already existed", secondBackup.AlreadyExisted);

        var localDate = host.Backups.LocalNow().Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using (var connection = host.Db.Open())
        {
            var dailyRows = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM Backups WHERE Kind = 0 AND DailyKey = @dailyKey;",
                new { dailyKey = localDate });
            CheckEq(9, "one daily backup row for the local date", 1, dailyRows);
        }

        // 10. Audit trail covers every sensitive step.
        var actions = host.Audit.Recent(500).Select(entry => entry.Action).ToHashSet(StringComparer.Ordinal);
        foreach (var action in new[]
                 {
                     "login.success",
                     "operator.created",
                     "employee.created",
                     "device.punches.pulled",
                     "adjustment.manualpunch",
                     "backup.created"
                 })
        {
            CheckTrue(10, $"audit action '{action}' exists", actions.Contains(action));
        }

        for (var step = 1; step <= 10; step++)
        {
            output.WriteLine($"STEP {step}: {(_failedSteps.Contains(step) ? "FAIL" : "PASS")}");
        }

        Assert.True(_failures.Count == 0,
            "End-to-end contract deltas:" + Environment.NewLine + string.Join(Environment.NewLine, _failures));
    }

    private static List<DateTime> BuildWeekScans() =>
    [
        // Sunday
        new DateTime(2026, 1, 4, 7, 55, 0),
        new DateTime(2026, 1, 4, 12, 5, 0),
        new DateTime(2026, 1, 4, 12, 55, 0),
        new DateTime(2026, 1, 4, 16, 35, 0),
        // Monday
        new DateTime(2026, 1, 5, 8, 10, 0),
        new DateTime(2026, 1, 5, 16, 40, 0),
        // Tuesday
        new DateTime(2026, 1, 6, 8, 0, 0),
        // Wednesday
        new DateTime(2026, 1, 7, 8, 0, 0),
        new DateTime(2026, 1, 7, 12, 0, 0),
        new DateTime(2026, 1, 7, 13, 0, 0),
        // Thursday
        new DateTime(2026, 1, 8, 8, 20, 0),
        new DateTime(2026, 1, 8, 16, 0, 0),
        // Friday
        new DateTime(2026, 1, 9, 9, 0, 0),
        new DateTime(2026, 1, 9, 13, 0, 0)
        // Saturday: no scan
    ];

    private static string ScanList(AppHost host, string employeeId, DateTime date) =>
        string.Join(",", host.PunchRepo.GetForEmployee(employeeId, date, date.AddDays(1))
            .Select(punch => punch.PunchTimeLocal.ToString("HH:mm", CultureInfo.InvariantCulture)));

    private void PrintWeek(string title, AttendanceSheet sheet)
    {
        var builder = new StringBuilder();
        builder.AppendLine(title);
        builder.AppendLine("| Date | Day | Scans | Status | Regular | Extra | Late | Early | Break | Net |");
        builder.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var row in sheet.Rows)
        {
            var day = row.Day;
            builder.Append("| ").Append(day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.Date.DayOfWeek)
                .Append(" | ").Append(day.RawScanCount.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.Status)
                .Append(" | ").Append(day.RegularWorkedMinutes.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.ExtraWorkedMinutes.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.LateMinutes.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.EarlyLeaveMinutes.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.BreakMinutes.ToString(CultureInfo.InvariantCulture))
                .Append(" | ").Append(day.TotalNetMinutes.ToString(CultureInfo.InvariantCulture))
                .AppendLine(" |");
        }

        output.WriteLine(builder.ToString());
    }

    private static void Require(bool condition, string message)
    {
        Assert.True(condition, message);
    }

    private void CheckEq<T>(int step, string label, T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            AddFailure(step, $"{label}: expected '{expected}', actual '{actual}'");
        }
    }

    private void CheckTrue(int step, string label, bool condition, string? detail = null)
    {
        if (!condition)
        {
            AddFailure(step, detail is null ? label : $"{label} ({detail})");
        }
    }

    private void AddFailure(int step, string message)
    {
        _failedSteps.Add(step);
        _failures.Add($"[Step {step}] {message}");
    }

    private sealed record ExpectedDay(
        DateTime Date,
        string Scans,
        AttendanceStatus Status,
        int Regular,
        int Extra,
        int Late,
        int Early);

    /// <summary>
    /// Loopback ZKTeco terminal: serves the real CMD_CONNECT / CMD_GET_FREE_SIZES /
    /// CMD_PREPARE_BUFFER / CMD_READ_BUFFER exchange so DeviceService exercises its production
    /// pull path. No external network and no socket leaves 127.0.0.1.
    /// </summary>
    private sealed class FakePunchTerminal : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Thread _acceptThread;
        private readonly object _clientsLock = new();
        private readonly List<TcpClient> _clients = [];
        private readonly byte[] _attendance;
        private readonly byte[] _sizes;

        public FakePunchTerminal(IReadOnlyList<DateTime> punches, string pin)
        {
            _attendance = BuildAttendanceBuffer(punches, pin);
            _sizes = new byte[92];
            ZkPacket.WriteInt32(_sizes, 16, 1);
            ZkPacket.WriteInt32(_sizes, 24, 0);
            ZkPacket.WriteInt32(_sizes, 32, punches.Count);
            ZkPacket.WriteInt32(_sizes, 36, punches.Count);
            ZkPacket.WriteInt32(_sizes, 60, punches.Count + 100);
            ZkPacket.WriteInt32(_sizes, 64, punches.Count + 100);

            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = nameof(FakePunchTerminal) };
            _acceptThread.Start();
        }

        public int Port { get; }

        private static byte[] BuildAttendanceBuffer(IReadOnlyList<DateTime> punches, string pin)
        {
            const int recordSize = 16;
            var payloadSize = punches.Count * recordSize;
            var buffer = new byte[4 + payloadSize];
            ZkPacket.WriteInt32(buffer, 0, payloadSize);
            var userId = uint.Parse(pin, CultureInfo.InvariantCulture);

            for (var index = 0; index < punches.Count; index++)
            {
                var record = buffer.AsSpan(4 + (index * recordSize), recordSize);
                ZkPacket.WriteUInt32(record, 0, userId);
                ZkPacket.WriteUInt32(record, 4, ZkPacket.EncodeTime(punches[index]));
                record[8] = 1;
                record[9] = 0;
                ZkPacket.WriteInt32(record, 12, 0);
            }

            return buffer;
        }

        private void AcceptLoop()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = _listener.AcceptTcpClient();
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                lock (_clientsLock)
                {
                    _clients.Add(client);
                }

                var serve = new Thread(() => Serve(client)) { IsBackground = true };
                serve.Start();
            }
        }

        private void Serve(TcpClient client)
        {
            using var _ = client;
            using var stream = client.GetStream();
            try
            {
                while (!_cancellation.IsCancellationRequested)
                {
                    var packet = ZkFrameReader.ReadFrame(stream);
                    var command = ZkPacket.ReadUInt16(packet, 0);
                    var session = ZkPacket.ReadUInt16(packet, 4);
                    var replyId = ZkPacket.ReadUInt16(packet, 6);
                    var payload = packet.Length > 8 ? packet[8..] : [];

                    switch (command)
                    {
                        case ZkCommand.Connect:
                            session = 0x2222;
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.GetFreeSizes:
                            Reply(stream, ZkCommand.AckOk, session, replyId, _sizes);
                            break;

                        case ZkCommand.PrepareBuffer:
                        {
                            var prepared = new byte[5];
                            prepared[0] = 1;
                            ZkPacket.WriteInt32(prepared, 1, _attendance.Length);
                            Reply(stream, ZkCommand.PrepareData, session, replyId, prepared);
                            break;
                        }

                        case ZkCommand.ReadBuffer:
                        {
                            var offset = payload.Length >= 8 ? ZkPacket.ReadInt32(payload, 0) : 0;
                            var requested = payload.Length >= 8 ? ZkPacket.ReadInt32(payload, 4) : 0;
                            var count = Math.Clamp(_attendance.Length - offset, 0, Math.Max(0, requested));
                            var chunk = new byte[count];
                            if (count > 0)
                            {
                                Array.Copy(_attendance, offset, chunk, 0, count);
                            }

                            Reply(stream, ZkCommand.AckData, session, replyId, chunk);
                            break;
                        }

                        case ZkCommand.FreeData:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;

                        case ZkCommand.Exit:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            return;

                        default:
                            Reply(stream, ZkCommand.AckOk, session, replyId);
                            break;
                    }
                }
            }
            catch (Exception ex) when (ex is ZkException or IOException or SocketException or ObjectDisposedException)
            {
                // Client disconnected or the test finished.
            }
        }

        private static void Reply(Stream stream, ushort code, ushort session, ushort replyId, byte[]? payload = null)
        {
            var packet = ZkPacket.Build(code, session, replyId, payload ?? []);
            stream.Write(ZkPacket.FrameTcp(packet));
            stream.Flush();
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _listener.Stop();
            lock (_clientsLock)
            {
                foreach (var client in _clients)
                {
                    client.Dispose();
                }

                _clients.Clear();
            }

            _acceptThread.Join(TimeSpan.FromSeconds(2));
            _cancellation.Dispose();
        }
    }
}
