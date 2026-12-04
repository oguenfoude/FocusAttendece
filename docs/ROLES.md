# Roles — who does what

Two roles. No custom roles, no approval chain, no per-site roles in v1.

| | SuperAdmin | Operator |
|---|---|---|
| Arabic | مدير النظام | رئيس مصلحة |
| French | Administrateur | Chef de service |
| Who | IT / responsible person, one account per PC | Attendance desk head (`Chef de service`) running daily attendance |
| Seed | `admin` (forced password change on first login) | created by a SuperAdmin only |

An Operator is **not** a reduced SuperAdmin. It is the person who works the attendance desk every day. A SuperAdmin owns the installation and is called when something must be changed, restored or explained.

## Permissions

| Capability | SuperAdmin | Operator |
|---|---|---|
| Dashboard, attendance sheet, employee and device views | yes | yes |
| Create / edit employee, push employee to terminal | yes | yes |
| Pull punches, manual completion punch, mission / leave / exit permit, archive adjustment | yes | yes |
| Export CSV / printable HTML | yes | yes |
| Own password, language, theme, monitor interval, scan timeout | yes | yes |
| Archive employee, delete user from terminal | yes | no |
| Add / edit / archive terminal, change IP / port / mask / gateway, power off, beep, clear admins | yes | no |
| Import users from terminal (creates employee records) | yes | no |
| Departments | yes | no |
| Work rules (hours, grace, lunch, anti-bounce, target, default rule) | yes | no |
| Backup now, open backup folder | yes | no |
| Restore a backup | yes | no |
| Create operators, change other accounts | yes | no |
| Branding | yes | no |

Rule of thumb: **an Operator cannot destroy history, cannot change the rules, and cannot lock the system.** Everything an Operator does is reversible or audited; everything that changes calculation rules, terminals or the database file is SuperAdmin-only.

Milestone-2 features add no new permissions and reuse the existing 21 permissions and the 10-permission Operator allow-list. Consolidation import/export uses `RestoreBackups` / `ManageBackups`; site metadata uses `ManageDepartments`; the legal profile and holidays use `ManageRules`; payroll uses `ViewAttendance`; payroll and compliance exports use `ExportData`. No permission was added or removed.

## Session behaviour

1. Login verifies the password (PBKDF2) and records `login.success` / `login.failed`.
2. If `MustChangePassword` is set, the shell does not open until the password is replaced (min 8 characters). The seeded `admin` always starts in that state.
3. The role is read from the database at sign-in and held in the session. View models are built after sign-in, so every `CanManage…` flag is correct from the first frame.
4. A denied action returns a localized `Forbidden` message and changes nothing.
5. There is no "remember me", no role stored in the UI, no client-side role state that can be edited.

## Why this is enough for OPGI

Each PC holds its own local database for one site. An Operator on that PC can only see and touch that site's data, because no other site's data exists on that machine. Multi-site consolidation (`.fpcpkg`) is a SuperAdmin operation by design.

## Not in v1

- Limiting an Operator to one department or one terminal.
- Two-person approval for restore or deletion.
- Custom roles / per-module permissions.
- Shared operator accounts — one named account per person, so the audit trail means something.
