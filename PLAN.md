# FocusPlus working plan (live)

Status date: 2026-11-28 · Repo: `oguenfoude/FocusAttendece` · Branch: `main`

## Frame — acceptance criteria for this phase
1. Every PC runs the app locally with its own SQLite DB; no server required.
2. A verified backup is created **every day automatically**; old backups are pruned and the newest 30 daily backups are kept.
3. Arabic RTL is first-class: shell mirrors, drawers on the correct side, technical values (IP, serial, time, numbers) stay LTR-isolated; French LTR remains perfect.
4. All critical data-update flows are reachable from the GUI: terminal, employee, attendance detail, shift rule, backup/restore.
5. Large-company path is specified: per-PC DB + portable consolidation packages merged by site/serial/matricule/dedupe key.
6. Verification: clean build, all tests, GUI starts headless, no unhandled errors.

## Pipeline
- [x] Frame — acceptance criteria above
- [x] Research — Algeria 40h week, 12h daily cap, overtime rules, ANPDP biometric declaration, enterprise multi-site needs
- [x] Spec — `docs/SPEC.md` written with 15 acceptance criteria, legal requirements, consolidation contract, task graph
- [x] Design — RTL/backup UX state contract in SPEC §5.5; no separate design doc needed
- [x] Build — daily backup/retention + safe restore + policy editor (Data/Application/tests); drawers/RTL/exports/startup (Desktop). Disjoint files, integrated. Consolidation package service is specified in SPEC.md but not implemented in this slice.
- [x] Verify — clean build 0 warnings/0 errors, 167 tests passing, headless GUI clean, AR/FR key parity verified, dark theme pixel-verified, end-to-end operator flow green, roles enforced. Live ZKTeco probe verified previously with key 0; terminal currently offline (ARP FAILED), so live gate is N/A environment.
- [x] Review — reviewer found RTL shell-width blocker and 6 major findings; all fixed and re-reviewed, verdict SHIP.
- [x] Deploy — installers published on GitHub Releases; auto-update not implemented.

## Defects resolved in this phase
- `App.axaml.cs` now starts/disposes background services; app log confirms monitor + daily backup tick.
- `BackupService` now creates one verified daily backup/day, keeps newest 30 + 12 monthly anchors, prunes old payloads safely, audits restore on every path.
- `EmployeesView`, `DevicesView`, `AttendanceView` now open their drawers from row selection; Esc/focus trap implemented.
- RTL now mirrors the shell (including column widths), drawers, toolbars and technical values; startup reads persisted language; AR/FR key sets identical (119).
- CSV/HTML export buttons wired in Attendance view; raw exception text removed from UI.
- `zk-probe` retries transient misses and returns non-zero when no evidence; live device verified.

## Resolved in the hardening pass
- Punch immutability + v3 link table.
- ZK buffer bounds / short-chunk rejection.
- Backup restore provenance and swap hooks.
- Forced first-login password change.
- Rest-day lunch deduction fix.
- CSV UTF-8 BOM removal.
- Role enforcement (`SuperAdmin`, `Operator`; see `docs/ROLES.md`).

## Remaining known gap / not implemented
- Auto-update — not implemented.
- macOS packaging — not implemented.
- GitHub Actions CI and GitHub Pages — blocked by an account billing lock (jobs refuse to start); not currently working.

## Milestone 2 — v1.1.0 (built locally)

Contract: `docs/SPEC-MILESTONE-2.md`. It supersedes the ZIP/NDJSON package sketch in
`docs/SPEC.md` (banner added there).

- [x] Frame — AC-M2-01..20 in `docs/SPEC-MILESTONE-2.md`.
- [x] Spec — schema v4, `FPCPKG1` byte layout, merge matrix, legal rule table, payroll formulas.
- [x] Design — four new workspaces; admin-only navigation hidden from the Chef de service;
      payroll visible and locked to the local main site.
- [x] Build — schema v4 + seed; transactional consolidation store; AES-256-GCM package service;
      legal validators + compliance service; payroll engine; four pages and their view-models;
      `AppHost` composition updated.
- [x] Verify — clean Release build (0 warnings, 0 errors), **229 tests passed**, AR/FR 301/301 key
      parity, headless startup clean, and an Xvfb shell probe mounting all nine pages for both
      roles (admin nav hidden for Operator; operator payroll accessible).
- [x] Review — QA adversarial checks A–G passed; two QA findings fixed (typed DB-failure
      mapping in `PackageService.Import`, header-derived PBKDF2 iteration count) with a
      regression test. Reviewer verdict `SHIP WITH FIXES`: export windows now use local
      calendar dates, stricter leave caps are settable and name the invalid field, Operator
      payroll scope is re-derived per query, the main-site demotion check ignores archived
      rows, and imports re-verify the file hash between preview and commit. Focused
      re-review passed all six fixes; its three residuals were closed.
- [x] Deploy — packaged locally with `VERSION=1.1.0 bash scripts/package-local.sh`; archive
      layout assertion added so the flat-archive regression cannot recur; all five release
      assets uploaded to `v1.1.0` and re-downloaded with HTTP 200 and matching SHA-256.

### Exact verification commands

```bash
/home/focus/.dotnet/dotnet build FocusPlus.slnx -c Release
/home/focus/.dotnet/dotnet test tests/FocusPlus.Tests/FocusPlus.Tests.csproj -c Release --no-build
comm -3 <(grep -o 'x:Key="[^"]*"' src/FocusPlus.Desktop/Resources/Lang.ar.axaml | sort) \
       <(grep -o 'x:Key="[^"]*"' src/FocusPlus.Desktop/Resources/Lang.fr.axaml | sort)
XDG_DATA_HOME=/tmp/opencode/gate-ui timeout 20s xvfb-run -a \
  /home/focus/.dotnet/dotnet src/FocusPlus.Desktop/bin/Release/net10.0/FocusPlus.dll
```

### Defects resolved in this milestone

- Every login crashed at `DashboardView`: `FindControl<TextBlock>` throws on Button controls
  in Avalonia 11.3. Seven views now resolve `Control` once and switch on its actual type.
- Zero grace was wrongly rejected by the legal guard; only negative grace is invalid.
- The single-main-site unique index permanently blocked a replacement after archiving the old
  main site; it now excludes archived rows.
- Branding edited `sites[0]` instead of the main site.
- Payout of extra minutes and holiday premiums reconciled with `AttendanceCalculator`.
- Reviewer fixes: dated consolidation exports now filter punches by local calendar date (same as
  adjustments); the single-main-site demotion check excludes archived sites; `ComplianceService`
  accepts stricter leave caps, names the invalid field and resolves the default rule target;
  `PayrollViewModel` re-derives the Operator site scope at query time and guards `ViewAttendance`;
  import verifies the file hash again between preview and commit.

## Decisions
- No central server in v1 (user requirement: local SQLite on every PC). Consolidation via export/import packages.
- Backup retention: newest 30 daily files; manual "Backup now" can force a same-day replacement with a safety copy before restore.
- Legal figures are configuration defaults, not hard-coded law claims; OPGI must confirm its own collective rules.

Keep this file current as phases complete.


## v1.1.1 — live ZKTeco patch

The live gate was executed against `192.168.100.201:4370` (UF100Plus-S, firmware 6.60,
comm key 0). Authentication, identity and 24 stored records were real, but the v1.1.0
read path silently returned 0 punches and refused the user list.

- [x] Frame fix — `ZkProtocolClient.ReadBufferV2` accepts `CMD_DATA` payloads attached to
      `CMD_PREPARE_BUFFER`; `ReadBufferLegacy` no longer prepends the 4-byte size hint.
- [x] User read — `ZkNativeEngine.ReadUsersCore` falls back to `DbRrq/fct=5` and returns an
      explicit `unsupported by firmware` failure instead of a silent empty success.
- [x] Tests — `LiveProtocolRegressionTests` (9) covers both frame shapes and both user paths;
      full suite 238/238 (9 new live-protocol regression tests).
- [x] Live verification — all device records pulled (25 punches at final check) and 4/4 users;
      snapshot unchanged before/after the read-only probe. The count moved 24 → 25 because of a
      real punch made on the terminal during testing, not by the probe.
- [x] Review hardening — partial `CMD_DATA` replies continue the buffer read instead of returning
      a truncated success; transport/auth faults are no longer labelled firmware unsupported;
      the legacy path always emits the `[size:4][records]` header; partial user rosters are
      rejected rather than imported. `zk-probe --dump` still authenticates with comm key 0.
- [x] GUI evidence — 16 screenshots in `docs/screenshots/` (9 AR/RTL, 5 FR/LTR, 2 Operator),
      all 1440x900, non-blank and distinct.
