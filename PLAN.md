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
- `.fpcpkg` consolidation export/import — fully specified in `docs/SPEC.md`, not implemented.
- ANPDP compliance screen — not implemented.
- Algerian legal limit validators (40h week, 12h daily cap, overtime) — not implemented.
- Auto-update — not implemented.
- macOS packaging — not implemented.
- GitHub Actions CI and GitHub Pages — blocked by an account billing lock (jobs refuse to start); not currently working.

## Decisions
- No central server in v1 (user requirement: local SQLite on every PC). Consolidation via export/import packages.
- Backup retention: newest 30 daily files; manual "Backup now" can force a same-day replacement with a safety copy before restore.
- Legal figures are configuration defaults, not hard-coded law claims; OPGI must confirm its own collective rules.

Keep this file current as phases complete.
