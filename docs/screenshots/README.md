# GUI verification screenshots

Real captures of FocusPlus at 1440x900 under Xvfb, using a fresh temporary data directory,
seeded `admin` / `Admin@2026` and a created Chef de service account. No generated images.

| File | Workspace / state |
|---|---|
| `01-dashboard-ar.png` | Dashboard — Arabic RTL |
| `02-terminals-ar.png` | Terminals — Arabic RTL |
| `03-employees-ar.png` | Employees — Arabic RTL |
| `04-attendance-ar.png` | Attendance — Arabic RTL |
| `05-payroll-ar.png` | Payroll — Arabic RTL |
| `06-sites-ar.png` | Sites & Consolidation — Arabic RTL |
| `07-labour-ar.png` | Labour Rules — Arabic RTL |
| `08-compliance-ar.png` | ANPDP Compliance — Arabic RTL |
| `09-settings-ar.png` | Settings — Arabic RTL |
| `10-payroll-fr.png` | Payroll — French LTR |
| `11-sites-fr.png` | Sites & Consolidation — French LTR |
| `12-compliance-fr.png` | ANPDP Compliance — French LTR |
| `13-labour-fr.png` | Labour Rules — French LTR |
| `14-dashboard-fr.png` | Dashboard — French LTR |
| `15-operator-payroll-ar.png` | Chef de service payroll — site selector disabled |
| `16-operator-shell-ar.png` | Chef de service shell — admin-only nav hidden |

Validation: all 16 files are 1440x900, PIL stddev 65–68 (non-blank), 16 distinct
SHA-256 values, and each capture asserted the mounted page type, localized `PageTitle`,
`FlowDirection`, and — for Operator shots — the disabled site selector and hidden admin nav.

Harness (outside the repository): `/tmp/opencode/gui-capture/Program.cs`.
