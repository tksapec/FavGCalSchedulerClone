# Phase 8E–8F Audit and Release Gate Plan

> Execution method: native implementation in the current Cloud workspace, following the user’s explicit instruction to continue without intermediate approval.

**Goal:** Bind conflict consent to exactly the previewed state, complete the remaining audit coverage, and execute reproducible Cloud fault tests for release, restore, and notification paths.

**Architecture:** Keep approval as immutable data captured from the read-only preview and validate it again before each remote mutation and local commit. Retain conservative holds when identity or baseline evidence changes. Audit existing code and tests by production boundary; use synthetic SQLite, fake API, and isolated publish outputs.

**Tech Stack:** .NET 10 SDK, WPF Windows cross-build, SQLite, xUnit, PowerShell when obtainable, Bash/sha256sum.

**Spec:** `docs/codex-instructions/PHASE-8E-8F-AUDIT-RELEASE-GATE.md` at `1f915aa5cb3016f629accd8ff7fd883c2a8e628f` (reference-only).

## Global Constraints

- Work only on `renewal/develop`, starting at `e1906e454a1b3b6a148f69d5f8f94753a3ea7e70`.
- Do not merge the instructions branch, run GitHub Actions, use real Google/OAuth/user data, publish a release, merge a PR, or push to main.
- Commit independent slices with `[skip ci]`; use push option `ci.skip` where supported.
- Treat Windows runtime acceptance separately from static review and Cloud behavior tests.

## Review Focus

- Preview-to-execution race: new conflict, changed ETag, revision, binding, destination, policy, restore, cancel, or rerun invalidates consent.
- Remote success followed by DB failure: preserve dirty state and recover without duplicate request.
- Bulk operations: every source and derived row is CAS-protected and caller state rolls back on failure.
- Restore failures: preserve the prior DB and recoverable sidecars for each injected move/rollback failure.
- Notification failure: never auto-redeliver uncertain delivery or erase unresolved ledger state.

---

### Task 1: Reconcile audit scope and evidence

**Files:** `AUDIT_COVERAGE.csv`, `AUDIT_COVERAGE_DELTA.csv`, `ISSUE_REGISTER.csv`, `TEST_AUDIT.md` and existing tracked files.

- [x] Deduplicate baseline and delta by current tracked path, distinguishing moved/deleted/historical rows; the current unique inventory is 356 paths.
- [ ] Review the highest-risk remaining audit group (sync/recovery/restore/notifications and tests) in production/test pairs.
- [ ] Record static completion only after reading the implementation and caller contract; keep Windows runtime acceptance separate.

### Task 2: Bind sync consent to a preview descriptor

**Files:** `MainViewModel.Sync.cs`, `GoogleCalendarSyncEngine.cs`, `SyncDialogs.cs`, related Core-linked tests.

- [ ] Add tests proving that preview consent rejects a new conflict, a changed remote ETag/local revision/binding/calendar/policy, and a rerun; preserve unrelated safe synchronization.
- [ ] Run targeted tests and confirm each new race test fails for the current broad boolean approval.
- [x] Replace broad boolean authorization with one-use descriptor containing exact identities, local fingerprint/revision proxy, remote ETag, binding, and policy; the obsolete true overload is rejected. Field-group-specific approval remains a limitation.
- [x] Revalidate descriptor before action; local CAS and remote If-Match remain. Public/default sync is conservative.
- [x] Run targeted tests, full Core.Tests (385 pass), Release cross-build, and diff check.

### Task 3: Verify bulk CAS and restore/notification failure handling

**Files:** atomic writer callers, `BackupService.cs`, notification ledger/notifier, Core tests.

- [ ] Audit all bulk edit/delete/series/undo/create callers and derived rows; add deterministic SQLite barrier/failure tests where a gap exists.
- [ ] Add SQLite file-operation seams and inject DB/WAL/SHM move, cancellation, rollback, and retry failures without modifying real data.
- [ ] Exercise notification claim, uncertain delivery, explicit retry/snooze, restore identity, fallback exceptions, and shutdown ownership with synthetic storage/fake clock/notifier.

### Task 4: Execute release artifact validation

**Files:** `scripts/publish-release.ps1`, a Cloud-only verifier/helper if required, audit docs.

- [ ] Check for PowerShell; if absent, verify whether official pwsh can be installed without system-level mutation.
- [x] Produce isolated FDD/SCD Windows-targeted artifacts and validate manifest/hash integrity; FDD missing/extra/corrupt rejection was exercised.
- [ ] Injected staging swap failure and verified old-output rollback. Previous-recovery and cleanup failure cases remain.
- [ ] Inspect artifact contents for secrets, tokens, user DBs, logs, and unexpected files; do not publish.

### Task 5: Final gate and independent self-review

- [x] Update evidence-backed status/issue/audit rows; exact remaining paths are in AUDIT_COVERAGE_CURRENT.csv.
- [x] Run full Cloud Core suite, Release cross-build, fault/publish checks, `git diff --check`, and staged diff review.
- [ ] Commit/push remains in progress; no force-push or Actions run.
