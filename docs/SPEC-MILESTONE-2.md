# Milestone 2 — Multi-site consolidation, Algerian labour rules, ANPDP, payroll

Status: implementation contract. Supersedes the `.fpcpkg` ZIP/NDJSON sketch in
`docs/SPEC.md` AC-10/AC-11. Attendance pairing, punch immutability and the role matrix
from v1.0.1 are unchanged and are the only source of worked minutes.

## A. Data model (schema v4)

| Object | Contract |
|---|---|
| `Sites` | adds `CountryCode` (ISO-2), `City`, `WilayaCode`, `SiteType` (0 MainSite, 1 Branch), `ParentSiteId`. Partial unique index `UX_Sites_Main` allows exactly one non-archived `MainSite`. |
| `Employees` | adds `FormerMatricule`, set only when consolidation had to rename a colliding matricule. |
| `Devices` | adds `SiteId` and `IsImported`. Endpoint uniqueness applies only to live rows (`IsArchived = 0 AND IsImported = 0`). |
| `LegalProfiles` | one row, id `default`. 16 numeric policy values + ANPDP/DPO fields + audit stamps. |
| `PublicHolidays` | `CountryCode`, date, AR/FR names, `IsRecurringYearly`, `IsPaid`; unique `(CountryCode, HolidayDate)`. |
| `SiteImports` | append-only ledger: `PackageId` unique, source site code/name/country/city, actor, UTC timestamp, inserted counts JSON, package SHA-256. |

No table is ever deleted. All merges are insert-or-update on stable keys; punches stay
insert-only because `TR_Punches_NoUpdate` / `TR_Punches_NoDelete` remain in force.

## B. `.fpcpkg` container

Little-endian, fixed header, AES-256-GCM:

```
0   7    "FPCPKG1"
7   2    format version = 1
9   2    reserved = 0
11  4    PBKDF2 iterations = 210000
15  16   salt
31  12   nonce
43  4    ciphertext length
47  N    ciphertext
47+N 16  GCM tag
```

Key = PBKDF2-SHA256(passphrase, salt, 210000, 32). AAD = header bytes `[0,47)`.
Plaintext = UTF-8 JSON of `ConsolidationEnvelope`. `packageId` = SHA-256 of the
plaintext (deterministic, so re-export of identical data is detectable);
`packageSha256` = SHA-256 of the file. Export is atomic (`.tmp` + `File.Move`,
owner-only mode on Unix). Passphrase 8–256 characters, never logged.

Failure mapping: bad magic/version/length/JSON → `PackageInvalid`; GCM tag mismatch
(wrong passphrase or tampering) → `PackageWrongPassphrase`; ledger hit →
`PackageAlreadyImported`.

Merge order and match keys:

| Step | Key | Collision handling |
|---|---|---|
| Site | `Code` | reuse local row; imported `MainSite` demoted to `Branch` when one exists |
| Work rule | `Code` | reuse or insert |
| Department | `Code` | same code under another site → `{siteCode}-{code}` (+`-2`…) and a recorded conflict |
| Device | `SerialNumber`, else non-empty `(IpAddress, Port)` | reuse serial; imported rows are disabled |
| Employee | `Id` → `(SiteId, Matricule)` → global `Matricule` with identical name + birth date | same person: update only when source `UpdatedAtUtc` is newer; different person: `{siteCode}-{matricule}` + `FormerMatricule` |
| Punch | `DedupeKey` | `INSERT OR IGNORE`, integer id re-read for links |
| Punch link | punch dedupe key + mapped employee | skip when either side cannot be resolved |
| Adjustment | `Id` | insert when absent |
| Ledger | `PackageId` | skip the whole package when present |

Everything runs in one transaction; `commit = false` rolls back and still returns
the counts. No partial imports.

## C. Legal validators (configurable, country-scoped)

| Rule | Default | Severity |
|---|---|---|
| Weekly hours | 40 | Warning above limit |
| Daily amplitude / effective day | 12 h | Error above; amplitude at/above limit blocks saving the rule |
| Overtime floor | 1.5× | Warning when the employee multiplier is below the profile |
| Overtime cap | 20 % of weekly hours | Warning |
| Weekly rest | Friday | Warning when extra minutes are worked on that day |
| Public holiday work | — | Info |
| Rest between shifts | 12 h | Info |
| Annual leave | 2.5 days/month, cap 30 | Balance enforced in `ComplianceService` |
| Raw punch retention | 60 months (policy) | Info + compliance count |
| Biometric retention after exit | 0 days | Policy statement; templates destroyed on exit |
| Night window | 21:00–05:00 | Minutes reported; **no statutory night premium** |

Rates other than the 1.5 overtime floor are policy values, not statutory claims.
A justified exit permit is paid, never deducted; only late/early minutes and unpaid
absence reduce pay.

## D. Payroll

Input: `AttendanceService.GetSheet` rows. The engine never re-pairs punches.

Per day:

```
multiplier = holiday ? max(employee, HolidayMultiplier)
           : weekly rest day ? max(employee, RestDayMultiplier)
           : max(employee, OvertimeMinMultiplier)
baseMinutes = regular + credited                     # always paid once at 1x
BasePay     = Σ baseMinutes/60 * hourly
OvertimePay = Σ extra/60 * hourly * multiplier
            + Σ (regular + credited)/60 * hourly * (multiplier - 1)   # holiday day only
Deduction   = Σ (late + early)/60 * hourly
NetPay      = BasePay + OvertimePay - Deduction
```

`hourly = AttendanceCalculator.ResolveHourlyRate` (employee hourly → daily/target →
monthly/30/target). Money rounded per line to 2 decimals, away from zero.
Absence is unpaid because it contributes no minutes; there is no second deduction.
Breakdown reported per line: scheduled/worked/absent/rest-worked days, regular,
overtime, rest-day overtime, mission, leave, holiday, exit-permit and night minutes,
lateness and early-leave minutes, hourly rate, effective multiplier, the four money
amounts.

Filters: period, country, city, site, site type (main/branch), department, employee.
Exports: CSV (`;`, UTF-8 no BOM) and printable HTML (`dir="rtl"` in Arabic), both
behind `ExportData`. Payroll view is behind `ViewAttendance`; Operators are scoped to
the local main site.

## E. UI

Four pages, all in the existing shell:

| Page | Content | Permission |
|---|---|---|
| `Sites & Consolidation` | site CRUD with country/city/wilaya/type/parent, package export (branch) and import (main site) with preview, dry-run counts, conflicts and import history | `ManageDepartments`, `ManageBackups`, `RestoreBackups` |
| `Labour Rules` | legal profile, night window, retention, ANPDP/DPO fields, public holidays | `ManageRules` |
| `Payroll` | period + filters, KPI totals, per-employee lines, legal alerts, CSV/HTML | `ViewAttendance` (view), `ExportData` (export) |
| `ANPDP Compliance` | declaration status, purposes, data categories, retention, rights, legal basis, security measures, record counts, register export | admin view, `ExportData` export |

Operator display label is `Chef de service / رئيس مصلحة`; role id and its 10-permission
allow-list are unchanged. Admin-only pages are hidden from Operators; the Payroll page
is visible and locked to the local main site.

## F. Acceptance criteria

- **AC-M2-01** Schema v4 upgrades a v3 file in place and preserves every row.
- **AC-M2-02** Exactly one non-archived main site can exist; a second save returns `DuplicateMainSite`.
- **AC-M2-03** Site metadata round-trips through SQLite (country, city, wilaya, type, parent).
- **AC-M2-04** Export/import is SuperAdmin-only and writes an atomic, owner-only file.
- **AC-M2-05** Two exports of identical data share `packageId` but differ in bytes (salt/nonce).
- **AC-M2-06** Wrong passphrase and tampering both return `PackageWrongPassphrase`.
- **AC-M2-07** Re-importing the same package inserts zero rows and returns `AlreadyImported`.
- **AC-M2-08** A dry-run import writes nothing, including the ledger.
- **AC-M2-09** A colliding matricule is renamed `{siteCode}-{matricule}` with `FormerMatricule` preserved.
- **AC-M2-10** A colliding department code is namespaced and recorded as a conflict.
- **AC-M2-11** Duplicate punch dedupe keys never duplicate rows across packages.
- **AC-M2-12** The legal guard rejects an amplitude at/above the daily limit and accepts free-time rules.
- **AC-M2-13** Zero grace remains valid; negative grace is rejected.
- **AC-M2-14** Payroll regular minutes equal the attendance sheet for a complete week.
- **AC-M2-15** Overtime is paid at no less than the profile multiplier.
- **AC-M2-16** Exit permit time is paid at base rate and never deducted.
- **AC-M2-17** Late/early deduction equals minutes/60 × hourly, rounded to 2 decimals.
- **AC-M2-18** Rest-day and holiday work use their configured multipliers.
- **AC-M2-19** Payroll CSV has no BOM and HTML is RTL in Arabic.
- **AC-M2-20** `dotnet build FocusPlus.slnx -c Release` and the full test suite pass locally.

## G. Out of scope

GitHub Actions/Pages (account billing lock). Live ZKTeco capture is unchanged.
