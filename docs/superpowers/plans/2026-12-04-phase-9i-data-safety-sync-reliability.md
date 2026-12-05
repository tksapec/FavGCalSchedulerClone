# Phase 9I Data Safety and Sync Reliability Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Resolve or evidence the seven Phase 9I data-safety, account-binding, synchronization, concurrency, and diagnostics findings without weakening compatibility or safety gates.

**Architecture:** Keep the current App/Application/Core/Infrastructure boundaries, SQLite transactions and CAS, stable-ID recovery, explicit confirmation, existing `client_secret.json` browser OAuth flow, and DPAPI CurrentUser token storage. Reproduce each finding with synthetic data, patch only the proven cause, then validate at the lowest production layer available.

**Tech Stack:** .NET SDK 10.0.404, WPF Windows-target cross-build, Core.Tests, synthetic SQLite, fake Google API/token store, PowerShell only if distribution code changes.

**Spec:** `docs/codex-instructions/PHASE-9I-DATA-SAFETY-AND-SYNC-RELIABILITY.md` at `0e1fe577f17110950e5a16cf7720d05ee0433a31` (read-only reference).

## Global Constraints

- Work only on `renewal/develop` beginning at `ea1c4834260e0bbf94bf98ce3f372c1f5e413c33`; commit each completed slice with `[skip ci]` and push only this branch.
- Do not modify or merge `main`, `renewal/instructions`, or `renewal/chatgpt-review-repair`; do not run Actions, publish, sign, or release.
- Never use real Calendar accounts, OAuth secrets/tokens, or user databases. Keep `client_secret.json` authorization, scopes, token path, DPAPI CurrentUser, and DB compatibility.
- Execute I9-01 through I9-07 sequentially; no unrelated refactor. Record Windows runtime and other unverified limits separately.

## Review Focus

- Import confirmation/cancel/source mutation must not persist settings, pull, or create intents before consent.
- The analyzed header, parsed records, hash, and importer-owned objects must represent one stable snapshot with bounded resource use.
- A changed OAuth client/account must not reuse a token binding to another account or permit remote writes.
- Restore coordination must close cross-repository/process check-then-open races without deadlock or permanent lock.
- Search cancellation/disposal races must not publish stale results or hide owned task failures.

---

### Task 1: I9-01 Import confirmation and side-effect ordering

**Files:** `FavGCalSchedulerClone.App/Views/Dialogs/FavGCalImportDialog.cs`, `FavGCalSchedulerClone.App/MainWindow.xaml.cs`, `FavGCalSchedulerClone.App/ViewModels/MainViewModel.ImportExport.cs`, settings/auth caller, synthetic tests.

- [x] Trace parse/confirm/cancel/settings/pull/atomic-save calls and reproduce missing consent or early side effect.
- [x] Add executable gate tests for unanalysed input, failed validation, validation-before-import ordering and cancellation; add Windows-targeted caller cases for same-path content edits, changed source folder, and added/removed calendar files. Existing importer tests cover parse errors and partial-valid inputs. Analysis-in-progress, zero-event, and delayed UI completion are source-reviewed only because the WPF UI cannot run in this Linux environment.
- [x] Require the displayed analysis and import policy to be confirmed for the same snapshot; validate before settings/pull and retain the final verification.
- [x] Run targeted Core gate tests (4/4), Release Windows solution cross-build (0 warnings/errors), `git diff --check`, and review existing H-03 behavior. Windows-targeted import tests compile only; Windows runtime is unavailable.

### Task 2: I9-02 Snapshot integrity and parser bounds

**Files:** FavSchedule discovery/header/parser/importer, parser tests, test inventory.

- [x] Reproduced the independent header/hash/parser reads and the importer mutating `ParseResult.Events` by tracing the production call path; added a synthetic file replacement test proving header, event and SHA remain from one captured read. Added a one-use analysis gate and event clone so repeated confirmation cannot reuse a mutable import payload.
- [x] Bound header, records and SHA-256 to `FavScheduleFileSnapshot`; made parsing cancellable and removed the complete candidate-position array. Existing per-field string/ID limits remain. No arbitrary whole-file cap was added because there is no representative legacy file corpus or evidence for a compatible threshold; `ReadAllBytesAsync` and parsed-event memory remain proportional to file size and are recorded as a risk.
- [x] Kept existing record/date/title/ID/ToDo checks and legacy acceptance behavior; no new rejection heuristic was introduced.
- [x] Added one-snapshot replacement and pre-cancel tests; existing parser tests exercise malformed neighbor isolation, record-boundary ID rejection, empty files, native ToDo trailer and missing metadata. Core parser/workflow filter: 12 passed. Windows import one-use regression compiles but cannot execute without Windows Desktop runtime.

### Task 3: I9-03 OAuth/account binding

**Files:** `GoogleCalendarApi.cs`, settings/binding/token-store/SDK reuse paths, fake token/API tests.

- [x] Traced fixed `personal-user` DPAPI token lookup, same-path settings behavior, OAuth client creation and binding checks. Added synthetic fakes for same client/account, same-path client-ID replacement, corrupt/missing JSON, explicit consent cancellation, parallel ViewModel confirmation calls, a reused token resolving to a different primary calendar, and changed client IDs.
- [x] Persisted the public OAuth `client_id` alongside the existing primary-calendar binding. Same-path client-ID changes and legacy bindings without an ID require confirmation; a different primary calendar remains a hard mismatch. The sync engine checks both values before exposing a client for sync operations. Existing `client_secret.json` flow, scopes, fixed token directory/key, DPAPI CurrentUser store and token data are unchanged; no tokens are deleted.
- [x] Core fake API/SQLite tests prove changed client ID and different primary account fail before writes or sync-token changes (2/2). Windows-bound ViewModel tests for same-path confirmation/cancel, corrupt/missing settings and serialized concurrent checks compile in the Release cross-build but were not runtime-executed on Linux. Real OAuth/DPAPI behavior remains unverified by design.

### Task 4: I9-04 Cross-instance restore coordination

**Files:** BackupService, CalendarRepository initialization/open, maintenance gate/journal and single-instance boundary, deterministic process/barrier tests.

- [x] Reproduced the connection/restore race boundary with a separate .NET probe process holding a shared lease while restore acquisition timed out; killing that child released the stale lease, and restore proceeded. Added a production-path barrier test proving `BackupService` blocks new repository initialization during the swap.
- [x] Added process-wide named mutex + shared connection leases + exclusive restore intent. Repository native handles are not pooled so lease lifetime equals SQLite handle lifetime. Covered restore wait/cancellation, dead-process lease recovery, concurrent restore rejection, new-connection fail-closed behavior, live backup swap, and successful post-swap reopen; existing DB/WAL/SHM crash/recovery suite remained green.
- [x] Release targeted restore suite: 9 passed/0 failed; Debug coordination + crash probe suite: 7 passed/0 failed; solution Release cross-build 0 warnings/errors. Linux process/file-lock behavior was executed. Windows-specific sharing/ACL behavior and power loss remain separate acceptance items; external SQLite clients that bypass repository coordination are not controlled.

### Task 5: I9-05 Search CTS lifetime

**Files:** `LatestSearchRequestCoordinator.cs`, MainViewModel search and AsyncOperationTracker callers, deterministic tests.

- [x] Traced EventListDialog search/page/bulk reload lifecycle and MainViewModel quick-search generation/cancellation/shutdown drain. Added deterministic post-dispose token access and concurrent Token-read/Dispose tests; both failed before the fix with `ObjectDisposedException`.
- [x] Request captures its CancellationToken before exposing it, so token reads remain safe after exactly-once CTS release. `IsCurrent` checks the release flag while holding the coordinator generation lock; existing latest-wins checks, stale UI publication guards, exception propagation for current work, and MainViewModel `AsyncOperationTracker.StopAsync` drain remain intact. Coordinator suite: 6 passed/0 failed.
- [x] Release/Debug Core tests compile and run. Windows UI-thread binding behavior was source-reviewed only; Windows runtime is unavailable.

### Task 6: I9-06 Sync failure classification

**Files:** `GoogleSyncFailureClassifier.cs`, sync engine, SDK adapter, sync UI/diagnostics, synthetic HTTP/SQLite tests.

- [x] Rechecked the production classifier and fake SDK HTTP path. Added write-status cases for 404/409/410/412/503 and proved a canceled SDK `TaskCanceledException` was previously mistaken for a retryable transport timeout; it now distinguishes requested cancellation (read = Cancelled; write = outcome unknown, no retry) from unrequested timeout. Classifier suite: 23 passed/0 failed.
- [x] Existing SDK adapter HTTP tests were rerun: 16 passed/0 failed. They prove 503 backoff is bounded to three total identical POST attempts with stable event ID/marker/body; 429/403/500 and transport timeout/explicit cancellation issue one request. Existing 429 fake API+SQLite test confirms dirty event and sync token stay unchanged, redacted diagnostics, and no write.
- [x] Classifier and adapter responses use fixed guidance, do not include response body/secret text, and explicitly avoid claiming Retry-After timing. Conditional ETag writes, create intent/recovery, and safe conflict holds remain unchanged. SDK default policy confirmed against the pinned Google.Apis.Core 1.74.0 behavior; no package change.

### Task 7: I9-07 Reminder diagnostic privacy

**Files:** reminder diagnostics persistence/log/debug/UI/export/backup paths, production formatter/SQLite tests.

- [x] Traced the production notifier failure path into `reminder:last-error`, delivery-attempt `LastError`, history `DeliveryError`/`SoundError`, reminder snapshot candidates and Debug output. Confirmed titles, event/calendar IDs, times and reminder state are locally persisted for Notification Center display/review; no reminder diagnostics share-export route exists. Full database backups include this local state.
- [x] Added fixed, actionable allowlisted exception categories and SQLite error-code mapping. Arbitrary notifier exception text, sound file paths, toast status and sound status details are not persisted/logged. Legacy free-form error fields are masked on history/diagnostic load without removing records or deleting local event context. Sound failure enums continue to identify missing/failed sound.
- [x] Added synthetic production-service tests with title/body/token/path/email/CRLF sentinels and legacy DB rows. New error fields contain no sentinels while title/calendar context remains local; legacy history row is retained and the raw DB value is unchanged until normal record rewrite. Final Core suite: 500 passed/0 failed/0 skipped (479 Phase 9H baseline +21); Release cross-build: 0 warnings/0 errors.
- [x] Windows profile ACL/DPAPI and actual WPF sound playback remain Windows acceptance items; no reminder share exporter is present in the current source.

### Final gate

- [x] Final Core suite: 500/500, 0 skipped; Windows-targeted Release solution cross-build: 0 warnings/errors; `git diff --check` clean. Restore crash/coordination Debug and Release suites were run in I9-04 (7/7 and 9/9); no restore code changed afterward.
- [x] Added `docs/renewal/PHASE_9I_RESULTS.md`; updated PROJECT_STATUS, ISSUE_REGISTER, AUDIT_COVERAGE_CURRENT, TEST_CLASSIFICATION, and WINDOWS_ACCEPTANCE. Current tracked inventory: 399 paths / 399 unique / 399 audit-complete / 0 missing / 0 stale / 0 partial or uninspected; issue register 43 items.
- [x] Independent Phase 9I changed-scope review completed. The alleged Application→App dependency was disproved because `IReminderNotifier.cs` is compile-linked into Application. One bounded I9-01 race was ruled as documented behavior: pre-Pull source validation, post-Pull pre-save hash check, and explicit user warning when the optional verification Pull already completed; see the ruling and cost in `PHASE_9I_RESULTS.md`/`ISSUE_REGISTER.csv`. `schedule.ini` path-set behavior and optional settings sidecar limitation are recorded without asserting an unproven defect. Remote SHA is `65d681cdc63edf0084a06d0fbe2fae68da800f6d`; clean worktree, no local Codex handoff.
