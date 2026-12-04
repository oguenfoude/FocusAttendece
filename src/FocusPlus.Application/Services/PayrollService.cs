using System.Globalization;
using System.Net;
using System.Text;
using FocusPlus.Domain;
using FocusPlus.Domain.Attendance;
using FocusPlus.Domain.Entities;
using FocusPlus.Domain.Payroll;

namespace FocusPlus.Application.Services;

/// <summary>
/// Payroll on top of the verified attendance engine: it never re-implements punch pairing, status
/// resolution or minute allocation, it only prices the minutes the attendance sheet already produced.
/// </summary>
public sealed class PayrollService(AppHost host)
{
    public PayrollSheet Calculate(PayrollQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var attendance = LoadSheet(query);
        var context = LoadContext(attendance.From, attendance.To);
        return BuildSheet(query, attendance, context);
    }

    public IReadOnlyList<PayrollViolation> Validate(PayrollQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var attendance = LoadSheet(query);
        var context = LoadContext(attendance.From, attendance.To);
        var sheet = BuildSheet(query, attendance, context);
        var violations = new List<PayrollViolation>();

        var legalDays = attendance.Rows
            .Select(row => new LegalDay(row.Employee, row.Day))
            .ToList();

        foreach (var finding in LegalValidator.ValidatePeriod(legalDays, context.Profile, context.HolidayDates))
        {
            var key = finding.Rule switch
            {
                LegalRule.DailyAmplitude => "payroll.dailyLimit",
                LegalRule.WeeklyHours => "payroll.weekly",
                LegalRule.OvertimeCap => "payroll.overtimeCap",
                _ => null
            };

            if (key is not null)
            {
                violations.Add(new PayrollViolation(finding.EmployeeId, finding.Date, key, finding.Value));
            }
        }

        foreach (var line in sheet.Lines)
        {
            if (line.RestDaysWorked > 0)
            {
                violations.Add(new PayrollViolation(
                    line.Employee.Id, null, "payroll.restDayWorked", line.RestDaysWorked));
            }

            if (line.Employee.HireDate is null)
            {
                continue;
            }

            var balance = new ComplianceService(host).GetLeaveBalance(line.Employee.Id, attendance.To);
            if (balance.TakenDays > balance.AccruedDays)
            {
                violations.Add(new PayrollViolation(
                    line.Employee.Id, null, "payroll.leaveBalance", balance.TakenDays - balance.AccruedDays));
            }
        }

        var seen = new HashSet<(string EmployeeId, DateTime? Date, string MessageKey)>();
        return violations
            .Where(v => seen.Add((v.EmployeeId, v.Date?.Date, v.MessageKey)))
            .OrderBy(v => v.EmployeeId, StringComparer.Ordinal)
            .ThenBy(v => v.Date ?? DateTime.MinValue)
            .ThenBy(v => v.MessageKey, StringComparer.Ordinal)
            .ToList();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "The export API is called through the service instance.")]
    public string ExportCsv(PayrollSheet sheet, string path, bool arabic)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var builder = new StringBuilder();
        builder.Append(string.Join(';', CsvHeaders)).Append("\r\n");

        foreach (var line in sheet.Lines)
        {
            builder.Append(string.Join(';', CsvValues(line, sheet.From, sheet.To, arabic))).Append("\r\n");
        }

        var totals = new string[CsvHeaders.Length];
        totals[0] = "TOTAL";
        totals[4] = sheet.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        totals[5] = sheet.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        totals[6] = sheet.Lines.Sum(l => l.ScheduledDays).ToString(CultureInfo.InvariantCulture);
        totals[7] = sheet.Lines.Sum(l => l.WorkedDays).ToString(CultureInfo.InvariantCulture);
        totals[8] = sheet.Lines.Sum(l => l.AbsentDays).ToString(CultureInfo.InvariantCulture);
        totals[9] = sheet.Lines.Sum(l => l.RestDaysWorked).ToString(CultureInfo.InvariantCulture);
        totals[10] = Hours(sheet.Lines.Sum(l => l.RegularMinutes));
        totals[11] = Hours(sheet.Lines.Sum(l => l.OvertimeMinutes));
        totals[12] = Hours(sheet.Lines.Sum(l => l.RestDayOvertimeMinutes));
        totals[13] = Hours(sheet.Lines.Sum(l => l.MissionMinutes));
        totals[14] = Hours(sheet.Lines.Sum(l => l.LeaveMinutes));
        totals[15] = Hours(sheet.Lines.Sum(l => l.HolidayWorkedMinutes));
        totals[16] = Hours(sheet.Lines.Sum(l => l.ExitPermitMinutes));
        totals[17] = sheet.Lines.Sum(l => l.LateMinutes).ToString(CultureInfo.InvariantCulture);
        totals[18] = sheet.Lines.Sum(l => l.EarlyLeaveMinutes).ToString(CultureInfo.InvariantCulture);
        totals[19] = Hours(sheet.Lines.Sum(l => l.NightMinutes));
        totals[22] = Money(sheet.TotalBasePay);
        totals[23] = Money(sheet.TotalOvertimePay);
        totals[24] = Money(sheet.TotalDeductions);
        totals[25] = Money(sheet.TotalNetPay);
        builder.Append(string.Join(';', totals.Select(Escape))).Append("\r\n");

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, builder.ToString(), new UTF8Encoding(false));
        return fullPath;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "The export API is called through the service instance, like ExportCsv.")]
    public string ExportHtml(PayrollSheet sheet, string path, bool arabic)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var builder = new StringBuilder();
        builder.Append("<!DOCTYPE html><html lang=\"").Append(arabic ? "ar" : "fr")
            .Append("\" dir=\"").Append(arabic ? "rtl" : "ltr").Append("\"><head><meta charset=\"utf-8\">");
        builder.Append("<title>").Append(arabic ? "كشف الأجور" : "Feuille de paie").Append("</title>");
        builder.Append("""
            <style>
            :root { --ink:#12211c; --muted:#5b6b64; --line:#cbd6d1; --accent:#0f6b5c; --sand:#f6f3ec; }
            * { box-sizing:border-box; }
            body { font-family:"Segoe UI","Dubai",Tahoma,sans-serif; color:var(--ink); margin:24px; background:#fff; }
            header { display:flex; align-items:center; justify-content:space-between; gap:24px;
                     border-bottom:3px solid var(--accent); padding-bottom:14px; }
            .brand { display:flex; align-items:center; gap:14px; }
            .mark { width:54px; height:54px; border-radius:14px; background:var(--accent); color:#fff;
                    display:flex; align-items:center; justify-content:center; font-weight:700; font-size:20px; }
            h1 { font-size:19px; margin:0; }
            h2 { font-size:13px; margin:2px 0 0; font-weight:600; color:var(--muted); }
            .meta { font-size:11.5px; color:var(--muted); text-align:end; line-height:1.7; }
            .summary { display:flex; flex-wrap:wrap; gap:10px; margin:16px 0 14px; }
            .summary div { border:1px solid var(--line); background:var(--sand); border-radius:8px;
                           padding:8px 12px; font-size:11.5px; min-width:130px; }
            .summary strong { display:block; font-size:15px; font-variant-numeric:tabular-nums; }
            table { width:100%; border-collapse:collapse; font-size:10.5px; }
            thead th { background:var(--sand); border:1px solid var(--line); padding:6px 5px; text-align:center; font-weight:600; }
            thead th small { display:block; font-weight:400; color:var(--muted); font-size:9.5px; }
            tbody td { border:1px solid var(--line); padding:5px; }
            tbody tr:nth-child(even) { background:#fbfaf6; }
            .num { text-align:center; font-variant-numeric:tabular-nums; }
            .name { font-weight:600; }
            tfoot td { border:1px solid var(--line); padding:6px; font-weight:700; background:var(--sand); }
            .signatures { display:flex; justify-content:space-between; margin-top:34px; gap:40px; font-size:11.5px; }
            .signature { flex:1; border-top:1px dashed var(--muted); padding-top:8px; text-align:center; color:var(--muted); }
            @page { size:A4 landscape; margin:10mm; }
            @media print { body { margin:0; } .no-print { display:none; } }
            </style>
            """);

        builder.Append("</head><body>");
        builder.Append("<header><div class=\"brand\"><div class=\"mark\">OPGI</div><div>");
        builder.Append("<h1>").Append(arabic ? "كشف الأجور" : "Feuille de paie").Append("</h1>");
        builder.Append("<h2>").Append(arabic
            ? "ديوان الترقية والتسيير العقاري — ولاية المسيلة"
            : "Office de Promotion et de Gestion Immobilière — Direction de M'Sila").Append("</h2></div></div>");
        builder.Append("<div class=\"meta\"><div>")
            .Append(arabic ? "من" : "Du").Append(' ')
            .Append(sheet.From.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)).Append(' ')
            .Append(arabic ? "إلى" : "au").Append(' ')
            .Append(sheet.To.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)).Append("</div>");
        builder.Append("<div>").Append(arabic ? "طُبع في" : "Édité le").Append(' ')
            .Append(DateTime.Now.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)).Append("</div></div></header>");

        builder.Append("<section class=\"summary\">");
        Summary(arabic ? "الفترة" : "Période",
            $"{sheet.From.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)} — {sheet.To.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}");
        Summary(arabic ? "عدد الموظفين" : "Employés", sheet.EmployeeCount.ToString(CultureInfo.InvariantCulture));
        Summary(arabic ? "إجمالي الأجر الأساسي" : "Total salaire de base", Money(sheet.TotalBasePay));
        Summary(arabic ? "الأجر الإضافي" : "Heures supplémentaires", Money(sheet.TotalOvertimePay));
        Summary(arabic ? "إجمالي الخصومات" : "Total retenues", Money(sheet.TotalDeductions));
        Summary(arabic ? "صافي الأجر" : "Net à payer", Money(sheet.TotalNetPay));
        builder.Append("</section>");

        builder.Append("<table><thead><tr>");
        (string Ar, string Fr)[] columns =
        [
            ("الرقم الوظيفي", "Matricule"), ("اللقب والاسم", "Nom et prénom"), ("الموقع", "Site"),
            ("المصلحة", "Service"), ("أيام مبرمجة", "Jours prévus"), ("أيام عمل", "Jours travaillés"),
            ("غياب", "Absences"), ("عمل في الراحة", "Repos travaillé"), ("ساعات نظامية", "Heures rég."),
            ("ساعات إضافية", "Heures sup."), ("إضافي الراحة", "Sup. repos"), ("مهمة", "Mission"),
            ("عطلة", "Congé"), ("عطلة رسمية", "Férié"), ("رخصة خروج", "Bon de sortie"),
            ("تأخر", "Retard"), ("خروج مبكر", "Sortie ant."), ("ساعات ليلية", "Nuit"),
            ("أجر الساعة", "Taux horaire"), ("المعامل", "Coeff."), ("الأجر الأساسي", "Salaire de base"),
            ("الأجر الإضافي", "Heures sup."), ("الخصم", "Retenue"), ("صافي الأجر", "Net à payer")
        ];
        foreach (var column in columns)
        {
            builder.Append("<th>").Append(column.Ar).Append("<small>").Append(column.Fr).Append("</small></th>");
        }

        builder.Append("</tr></thead><tbody>");

        foreach (var line in sheet.Lines)
        {
            builder.Append("<tr>");
            Cell(line.Employee.Matricule, "num");
            Cell(arabic ? line.Employee.DisplayNameAr : line.Employee.DisplayNameFr, "name");
            Cell(line.Site is null ? string.Empty : arabic ? line.Site.NameAr : line.Site.NameFr);
            Cell(line.Department is null ? string.Empty : arabic ? line.Department.NameAr : line.Department.NameFr);
            Cell(line.ScheduledDays.ToString(CultureInfo.InvariantCulture), "num");
            Cell(line.WorkedDays.ToString(CultureInfo.InvariantCulture), "num");
            Cell(line.AbsentDays.ToString(CultureInfo.InvariantCulture), "num");
            Cell(line.RestDaysWorked.ToString(CultureInfo.InvariantCulture), "num");
            Cell(Hours(line.RegularMinutes), "num");
            Cell(Hours(line.OvertimeMinutes), "num");
            Cell(Hours(line.RestDayOvertimeMinutes), "num");
            Cell(Hours(line.MissionMinutes), "num");
            Cell(Hours(line.LeaveMinutes), "num");
            Cell(Hours(line.HolidayWorkedMinutes), "num");
            Cell(Hours(line.ExitPermitMinutes), "num");
            Cell(line.LateMinutes.ToString(CultureInfo.InvariantCulture), "num");
            Cell(line.EarlyLeaveMinutes.ToString(CultureInfo.InvariantCulture), "num");
            Cell(Hours(line.NightMinutes), "num");
            Cell(Money(line.HourlyRate), "num");
            Cell(line.EffectiveOvertimeMultiplier.ToString("0.####", CultureInfo.InvariantCulture), "num");
            Cell(Money(line.BasePay), "num");
            Cell(Money(line.OvertimePay), "num");
            Cell(Money(line.LateEarlyDeduction), "num");
            Cell(Money(line.NetPay), "num");
            builder.Append("</tr>");
        }

        builder.Append("</tbody><tfoot><tr>");
        builder.Append("<td colspan=\"4\">").Append(arabic ? "الإجمالي" : "Totaux").Append("</td>");
        builder.Append("<td class=\"num\">").Append(sheet.Lines.Sum(l => l.ScheduledDays)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(sheet.Lines.Sum(l => l.WorkedDays)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(sheet.Lines.Sum(l => l.AbsentDays)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(sheet.Lines.Sum(l => l.RestDaysWorked)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.RegularMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.OvertimeMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.RestDayOvertimeMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.MissionMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.LeaveMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.HolidayWorkedMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.ExitPermitMinutes))).Append("</td>");
        builder.Append("<td class=\"num\">").Append(sheet.Lines.Sum(l => l.LateMinutes)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(sheet.Lines.Sum(l => l.EarlyLeaveMinutes)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Hours(sheet.Lines.Sum(l => l.NightMinutes))).Append("</td>");
        builder.Append("<td></td><td></td>");
        builder.Append("<td class=\"num\">").Append(Money(sheet.TotalBasePay)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Money(sheet.TotalOvertimePay)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Money(sheet.TotalDeductions)).Append("</td>");
        builder.Append("<td class=\"num\">").Append(Money(sheet.TotalNetPay)).Append("</td>");
        builder.Append("</tr></tfoot></table>");

        builder.Append("<div class=\"signatures\"><div class=\"signature\">")
            .Append(arabic ? "المديرية العامة — الموارد البشرية" : "Direction Générale — Ressources Humaines")
            .Append("</div><div class=\"signature\">")
            .Append(arabic ? "المدير العام" : "Le Directeur Général")
            .Append("</div></div>");

        builder.Append("<script>window.onload=function(){if(location.hash==='#print'){window.print();}};</script>");
        builder.Append("</body></html>");

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, builder.ToString(), new UTF8Encoding(false));
        return fullPath;

        void Summary(string label, string value)
        {
            builder.Append("<div>").Append(WebUtility.HtmlEncode(label))
                .Append("<strong>").Append(WebUtility.HtmlEncode(value)).Append("</strong></div>");
        }

        void Cell(string value, string? css = null)
        {
            builder.Append("<td");
            if (css is not null)
            {
                builder.Append(" class=\"").Append(css).Append('"');
            }

            builder.Append('>').Append(WebUtility.HtmlEncode(value)).Append("</td>");
        }
    }

    private static readonly string[] CsvHeaders =
    [
        "Matricule", "Employee", "Site", "Department", "From", "To", "ScheduledDays", "WorkedDays",
        "AbsentDays", "RestDaysWorked", "RegularHours", "OvertimeHours", "RestDayOvertimeHours",
        "MissionHours", "LeaveHours", "HolidayHours", "ExitPermitHours", "LateMinutes",
        "EarlyLeaveMinutes", "NightHours", "HourlyRate", "OvertimeMultiplier", "BasePay",
        "OvertimePay", "Deductions", "NetPay"
    ];

    private static string[] CsvValues(PayrollLine line, DateTime from, DateTime to, bool arabic) =>
    [
        line.Employee.Matricule,
        arabic ? line.Employee.DisplayNameAr : line.Employee.DisplayNameFr,
        line.Site is null ? string.Empty : arabic ? line.Site.NameAr : line.Site.NameFr,
        line.Department is null ? string.Empty : arabic ? line.Department.NameAr : line.Department.NameFr,
        from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        line.ScheduledDays.ToString(CultureInfo.InvariantCulture),
        line.WorkedDays.ToString(CultureInfo.InvariantCulture),
        line.AbsentDays.ToString(CultureInfo.InvariantCulture),
        line.RestDaysWorked.ToString(CultureInfo.InvariantCulture),
        Hours(line.RegularMinutes),
        Hours(line.OvertimeMinutes),
        Hours(line.RestDayOvertimeMinutes),
        Hours(line.MissionMinutes),
        Hours(line.LeaveMinutes),
        Hours(line.HolidayWorkedMinutes),
        Hours(line.ExitPermitMinutes),
        line.LateMinutes.ToString(CultureInfo.InvariantCulture),
        line.EarlyLeaveMinutes.ToString(CultureInfo.InvariantCulture),
        Hours(line.NightMinutes),
        Money(line.HourlyRate),
        line.EffectiveOvertimeMultiplier.ToString("0.####", CultureInfo.InvariantCulture),
        Money(line.BasePay),
        Money(line.OvertimePay),
        Money(line.LateEarlyDeduction),
        Money(line.NetPay)
    ];

    private PayrollSheet BuildSheet(PayrollQuery query, AttendanceSheet attendance, PayrollContext context)
    {
        var groups = attendance.Rows
            .GroupBy(row => row.Employee.Id, StringComparer.Ordinal)
            .Select(group => group.OrderBy(row => row.Day.Date).ToList())
            .ToList();

        var lines = new List<PayrollLine>(groups.Count);
        foreach (var rows in groups)
        {
            lines.Add(BuildLine(rows[0].Employee, rows, context));
        }

        if (groups.Count == 0 && !string.IsNullOrWhiteSpace(query.EmployeeId))
        {
            var employee = host.EmployeeRepo.Get(query.EmployeeId);
            if (employee is not null)
            {
                lines.Add(BuildLine(employee, [], context));
            }
        }

        lines.Sort((left, right) =>
        {
            var byName = StringComparer.Ordinal.Compare(
                left.Employee.DisplayNameFr, right.Employee.DisplayNameFr);
            return byName != 0
                ? byName
                : StringComparer.Ordinal.Compare(left.Employee.Id, right.Employee.Id);
        });

        return new PayrollSheet(
            lines,
            attendance.From,
            attendance.To,
            lines.Sum(line => line.BasePay),
            lines.Sum(line => line.OvertimePay),
            lines.Sum(line => line.LateEarlyDeduction),
            lines.Sum(line => line.NetPay),
            lines.Count);
    }

    private PayrollLine BuildLine(
        Employee employee,
        List<AttendanceSheetRow> rows,
        PayrollContext context)
    {
        var profile = context.Profile;
        var rule = rows.Count > 0 ? rows[0].Rule : null;
        rule ??= ResolveRule(employee);
        var hourly = rule is null ? 0m : AttendanceCalculator.ResolveHourlyRate(employee, rule);
        var site = Lookup(context.Sites, employee.SiteId);
        var department = rows.Select(row => row.Department).FirstOrDefault(value => value is not null)
                         ?? Lookup(context.Departments, employee.DepartmentId);

        var overtimeFloor = (decimal)profile.OvertimeMinMultiplier;
        var effective = Math.Clamp(
            Math.Max(employee.OvertimeMultiplier, overtimeFloor),
            1.0m,
            5.0m);
        effective = Math.Round(effective, 4, MidpointRounding.AwayFromZero);

        var restDay = (DayOfWeek)profile.WeeklyRestDay;
        var scheduledDays = 0;
        var workedDays = 0;
        var absentDays = 0;
        var restDaysWorked = 0;
        var regularMinutes = 0;
        var overtimeMinutes = 0;
        var restDayOvertimeMinutes = 0;
        var holidayWorkedMinutes = 0;
        var lateMinutes = 0;
        var earlyLeaveMinutes = 0;
        var nightMinutes = 0;
        var basePayAccum = 0m;
        var overtimePayAccum = 0m;
        var deductionAccum = 0m;

        foreach (var row in rows)
        {
            var day = row.Day;
            var date = day.Date.Date;

            if (day.IsScheduledDay)
            {
                scheduledDays++;
            }

            if (day.EffectiveTotalMinutes > 0)
            {
                workedDays++;
            }

            if (day.IsScheduledDay
                && day.EffectiveTotalMinutes == 0
                && day.Status == AttendanceStatus.Absent)
            {
                absentDays++;
            }

            regularMinutes += day.RegularWorkedMinutes;
            overtimeMinutes += day.ExtraWorkedMinutes;

            if (!day.IsScheduledDay && day.ExtraWorkedMinutes > 0)
            {
                restDaysWorked++;
                restDayOvertimeMinutes += day.ExtraWorkedMinutes;
            }

            lateMinutes += day.LateMinutes;
            earlyLeaveMinutes += day.EarlyLeaveMinutes;
            nightMinutes += NightOverlap(day.MorningIn, day.EveningOut, date, profile);

            var isHoliday = context.HolidayDates.Contains(date) && day.EffectiveTotalMinutes > 0;
            if (isHoliday)
            {
                holidayWorkedMinutes += day.EffectiveTotalMinutes;
            }

            var dayMultiplier = effective;
            if (isHoliday)
            {
                dayMultiplier = Math.Max(effective, (decimal)profile.HolidayMultiplier);
            }
            else if (day.DayOfWeek == restDay)
            {
                dayMultiplier = Math.Max(effective, (decimal)profile.RestDayMultiplier);
            }

            var baseMinutes = day.RegularWorkedMinutes + day.CreditedMinutes;
            basePayAccum += baseMinutes / 60m * hourly;
            overtimePayAccum += day.ExtraWorkedMinutes / 60m * hourly * dayMultiplier;

            // A holiday is paid once at 1x in BasePay, so only the premium delta is added here.
            if (isHoliday)
            {
                overtimePayAccum += baseMinutes / 60m * hourly * (dayMultiplier - 1m);
            }

            deductionAccum += (day.LateMinutes + day.EarlyLeaveMinutes) / 60m * hourly;
        }

        var adjustments = host.AdjustmentRepo
            .GetForEmployee(employee.Id, context.From, context.To)
            .Where(adjustment => !adjustment.IsArchived)
            .ToList();

        var missionMinutes = adjustments
            .Where(adjustment => adjustment.Kind == AdjustmentKind.Mission)
            .Sum(adjustment => adjustment.HoursCreditedMinutes);
        var exitPermitMinutes = adjustments
            .Where(adjustment => adjustment.Kind == AdjustmentKind.ExitPermit)
            .Sum(adjustment => adjustment.HoursCreditedMinutes);
        var leaveMinutes = adjustments
            .Where(adjustment => adjustment.Kind is AdjustmentKind.AnnualLeave
                or AdjustmentKind.SickLeave
                or AdjustmentKind.OtherLeave)
            .Sum(adjustment => adjustment.HoursCreditedMinutes);

        var basePay = Round2(basePayAccum);
        var overtimePay = Round2(overtimePayAccum);
        var deduction = Round2(deductionAccum);

        return new PayrollLine(
            employee, site, department, rule,
            scheduledDays, workedDays, absentDays, restDaysWorked,
            regularMinutes, overtimeMinutes, restDayOvertimeMinutes,
            missionMinutes, leaveMinutes, holidayWorkedMinutes, exitPermitMinutes,
            lateMinutes, earlyLeaveMinutes, nightMinutes,
            hourly, effective,
            basePay, overtimePay, deduction, Round2(basePay + overtimePay - deduction));
    }

    private AttendanceSheet LoadSheet(PayrollQuery query) =>
        host.Attendance.GetSheet(new AttendanceQuery
        {
            From = query.From,
            To = query.To,
            EmployeeId = query.EmployeeId,
            DepartmentId = query.DepartmentId,
            SiteId = query.SiteId,
            SiteType = query.SiteType,
            CountryCode = query.CountryCode,
            City = query.City
        });

    private PayrollContext LoadContext(DateTime from, DateTime to)
    {
        var profile = host.LegalProfiles.Get();
        var holidays = host.Holidays.GetAll(profile.CountryCode);
        var holidayDates = new HashSet<DateTime>();
        for (var date = from.Date; date <= to.Date; date = date.AddDays(1))
        {
            if (holidays.Any(holiday => holiday.FallsOn(date)))
            {
                holidayDates.Add(date);
            }
        }

        return new PayrollContext(
            profile,
            holidayDates,
            host.Sites.GetAll(includeArchived: true).ToDictionary(site => site.Id, StringComparer.Ordinal),
            host.Departments.GetAll(includeArchived: true).ToDictionary(department => department.Id, StringComparer.Ordinal),
            from,
            to);
    }

    private WorkRule? ResolveRule(Employee employee)
    {
        if (!string.IsNullOrWhiteSpace(employee.WorkRuleId)
            && host.WorkRules.Get(employee.WorkRuleId) is { } rule)
        {
            return rule;
        }

        return host.WorkRules.GetDefault();
    }

    private static TValue? Lookup<TValue>(IReadOnlyDictionary<string, TValue> map, string? id)
        where TValue : class =>
        id is not null && map.TryGetValue(id, out var value) ? value : null;

    private static int NightOverlap(DateTime? start, DateTime? end, DateTime date, LegalProfile profile)
    {
        if (start is null || end is null || end.Value <= start.Value)
        {
            return 0;
        }

        var eveningStart = date.Date.AddMinutes(profile.NightStartMin);
        var midnight = date.Date.AddDays(1);
        var morningEnd = midnight.AddMinutes(profile.NightEndMin);

        var minutes = OverlapMinutes(start.Value, end.Value, eveningStart, midnight)
                      + OverlapMinutes(start.Value, end.Value, midnight, morningEnd);
        return (int)Math.Floor(minutes);
    }

    private static double OverlapMinutes(DateTime start, DateTime end, DateTime windowStart, DateTime windowEnd)
    {
        var from = start > windowStart ? start : windowStart;
        var to = end < windowEnd ? end : windowEnd;
        return to > from ? (to - from).TotalMinutes : 0;
    }

    private static decimal Round2(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static string Hours(int minutes) =>
        (minutes / 60m).ToString("0.00", CultureInfo.InvariantCulture);

    private static string Money(decimal value) =>
        value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Escape(string? value)
    {
        value ??= string.Empty;
        return value.Contains(';', StringComparison.Ordinal)
               || value.Contains('"', StringComparison.Ordinal)
               || value.Contains('\r', StringComparison.Ordinal)
               || value.Contains('\n', StringComparison.Ordinal)
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }

    private sealed record PayrollContext(
        LegalProfile Profile,
        IReadOnlySet<DateTime> HolidayDates,
        IReadOnlyDictionary<string, Site> Sites,
        IReadOnlyDictionary<string, Department> Departments,
        DateTime From,
        DateTime To);
}
