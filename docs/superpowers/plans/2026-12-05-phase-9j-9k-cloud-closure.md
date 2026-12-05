# Phase 9J–9K Cloud Closure Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans. Tasks use checkbox syntax and have separate test/commit gates.

**Goal:** Close Cloud-reproducible data safety, sync, performance and reliability work, complete an independent tracked-file review, repair its required findings, and produce a verified handoff package without performing local migration.

**Architecture:** Preserve existing .NET 10/Core-App boundaries, DB/schema and client_secret browser OAuth. Reproduce each issue against current callers and tests, make narrowly scoped changes, and keep Windows runtime and external-service tests explicitly separate.

**Tech Stack:** .NET SDK 10.0.404, WPF Windows-target cross-build, Linux Core.Tests, synthetic SQLite/fake Google API, PowerShell 7 for isolated win-x64 FDD/SCD publishing.

**Spec:** `renewal/instructions@99de55ebeecb968cefad7627f4b9f74ac9ed4180:docs/codex-instructions/PHASE-9J-9K-FINAL-CLOUD-CLOSURE.md` (read-only).

## Global Constraints

- Work only on `renewal/develop` starting at `24da3da9d011b57ef2671910fa616c5d90a03b20`; commit each completed slice with `[skip ci]`, push only that branch.
- Do not change/merge main, `renewal/instructions`, or `renewal/chatgpt-review-repair`; do not run Actions, sign, release, or publish.
- Use synthetic users/data/fakes only. Preserve client_secret.json + browser OAuth, scope, token path, DPAPI CurrentUser, existing DB/schema and product behavior.
- Use GPT-6 Luna Low (Medium only when demonstrably needed); do not assume model identity/effort if environment does not expose it. No other AI model calls.
- Separate Core/runtime tests, cross-build, distribution artifacts, and Windows acceptance. Never claim unrun checks as passing.

## Review Focus

- Import confirmation must resume on the dispatcher and post-commit setting failures must remain warnings after durable event save.
- Restore lock ownership, idempotent Dispose, SQLite handle/lease lifetime, deadlock, alias and open failure must not let a second process bypass a restore.
- Recurrence optimizations must preserve exact IDs, fields, precedence, order, warning, cancellation and work-budget behavior.
- Reminder scale/stop paths must not drop due events, falsely mark deliveries, resend outcome-unknown attempts or mutate state after stop.
- Search/atomic writer/DB open performance changes must preserve snapshot, paging, CAS, intent and filter contracts.

---

### J1: Import UI context and durable-save boundary

**Files:** `ConfirmedImportWorkflow.cs`, `MainViewModel.ImportExport.cs`, `FavGCalSchedulerImportService.cs`, UI caller and import tests.

- [x] Reproduced asynchronous validation losing the caller synchronization context; test failed before and passed after restoring captured context.
- [x] Added Core fault-injection coverage showing sidecar/UI failure does not stop later post-commit work and durable event data stays committed. Added Windows-targeted caller assertions for sidecar, selection, persistence, reload and refresh warnings. Cancellation/logging failures remain constrained by the architecture and are listed as residual test opportunities.
- [x] Kept post-save work as warning-only, retained explicit Google verification Pull side-effect disclosure, and prevented raw exception details from reaching UI messages.
- [x] Core suite 502/502 passed; Windows Release-target solution/test cross-build 0 warnings/0 errors. Windows runtime UI caller tests were not executable on Linux. Commit recorded separately.

### J2: Restore coordination ownership and failure paths

**Files:** `DatabaseRestoreCoordination.cs`, `CalendarRepository.cs`, `BackupService.cs`, restore probe/tests.

- [x] Reproduced that owner A's second Dispose deleted owner B's intent; added a two-owner regression test. Fixed disposal so intent deletion occurs only for the lease stream that was actually released.
- [x] Reproduced successful SQLite open followed by injected setup failure. A blocked close-state test proves a restore remains blocked until the native connection reaches Closed and its lease is released. Failure cleanup now disposes before release and keeps coordination fail-closed if the handle does not reach Closed. Mutex acquire/release remains same-thread per synchronous critical section; existing timeout/cancel/stale lease behavior retained.
- [x] Release Core suite 504/504; restore coordination/crash tests Release 5/5 and Debug 5/5. Commit recorded separately.

### J3: Recurrence exactness and performance

**Files:** recurrence expander/service, production search/display/reminder callsites and Core tests/benchmark.

- [x] Captured same-process Release baseline and candidate using identical deterministic 3,000-series/9,000-source/9,000-output data, 2 warmups and 5 measured iterations.
- [x] Verified local/remote keys, duplicate-source-index de-duplication, equal UpdatedAt stable precedence, calendar isolation, malformed rules, moved/deleted/orphan exceptions, date/time-zone recurrence, ordering, cancellation and shared-budget parity in regression tests. Independent J1–J3 review found an equal local/remote key double-index edge; reproduced red and fixed by indexing one source row once per unique key.
- [x] Indexed exception links and replaced per-series GroupBy/OrderBy winner selection with a stable one-pass winner map. Exactness tests pass. Baseline median elapsed 184.98ms (147.50/184.98/279.51ms min/median/max), 96,333,520 allocated bytes. Two candidate runs: 116.84ms (99.81/116.84/153.09), 95,790,960 bytes; 125.48ms (104.18/125.48/130.38), 95,737,360 bytes. Synthetic benchmark only; performance varies by host. Commit recorded separately.

### J4: Reminder load, candidate indexing and stop behavior

**Files:** `ReminderNotificationService.cs`, reminder model/ledger and Core tests.

- [x] Synthetic SQLite tests cover 3,000 held due attempts, duplicate occurrence keys, 15,000 recurrence masters cancelled while expansion is in progress, cancellation before dispatch after in-flight persist, cancellation during send, cancellation while Stop waits, notifier blocking/failure, attempt/fired/snooze/history persistence faults, restart recovery, snooze and retry. Existing timer callback's single-owned-task guard was statically reviewed; 30-second overlapping timer tick was not waited out in a timed test.
- [x] Measured blocked-candidate pipeline before/after: same 3,000 due rows/unknown attempts, 2 warm-ups and 5 Release samples. Baseline min/median/max 168.91/224.09/327.80 ms. Candidate runs 85.83/108.33/195.20 ms and 106.92/112.68/122.97 ms. All 3,000 holds remain user-action-required and no notifier is called. Stop drain after releasing one blocked notifier measured 36.29 ms and 66.77 ms in two runs; this is post-release drain/persistence only, and an uncooperative notifier can keep graceful stop waiting.
- [x] Replaced repeated `List.Remove`/`FindIndex` and per-notification event scan with occurrence-key and event-ID indexes plus stable in-place filtering. Cancellation after the durable InFlight save restores the previous state or removes the new attempt before any notifier call; cancelled send remains InFlight then recovers to OutcomeUnknown without automatic resend. Core suite 513/513 and Windows Release cross-build 0 warnings/errors. Commit recorded separately.

### J5: Search, SQLite open and atomic writer measurements

**Files:** existing search benchmarks, `CalendarRepository.SearchEventsPageAsync`, `CalendarRepositoryAtomicWriter`, leases/open path and Core benchmarks/tests.

- [x] Benchmark exact current HEAD and candidate on isolated equivalent 1k/10k/100k search datasets, first/next pages, recurrence, DB open/lease and 1k/10k/25k atomic event/intent writes. Record warmup, repetitions, median/spread, allocation, dataset, environment and generation time separately.
- [x] Assert exact result IDs/order/snapshot/filter, culture, edit-between-pages, cancellation/generation and CAS/dirty/intent semantics.
- [x] Apply only measured, safe optimization; no arbitrary target or cache. Commit `[skip ci]`.

### J6: OAuth, sync, lifecycle and legacy regression integration

**Files:** identity binding, sync paths, import, restore, search, notification, startup/shutdown and associated tests.

- [x] Trace client ID vs token issuer proof and same-primary/missing/unknown ID behavior; keep safe holds and current OAuth compatibility.
- [x] Re-run targeted 9I/H regressions for import, OAuth, restore, CTS, failure classification, diagnostics privacy, quick search and shutdown; review compatibility to previous main by feature.
- [x] Fix only proven in-scope regressions; commit `[skip ci]`.

### J7: Mid-gate

- [x] Update `PHASE_9J_RESULTS.md`, `PROJECT_STATUS.md`, issue/audit/test records; run Core suite, Release Windows cross-build/test compile and diff check. Preserve remaining work and proceed to K without user wait.

### K1: Independent review and coverage

- [ ] Freeze J result SHA and enumerate every current `git ls-files -z` path plus SHA/blob. Create a separate coverage CSV with path, hash, type, reviewer, status, scope, evidence, finding IDs.
- [ ] Reuse only verified same-blob/scope evidence from 9F; otherwise review independently by source/test/config/script/docs domains. Separate binary/generated/history exclusions with reason. Compare old main feature surfaces and bindings.
- [ ] Register deduplicated P0–P3 findings with evidence/trigger/impact/fix status; no completion claim while any file is unreviewed.

### K2: Independent finding remediation

- [ ] Reproduce each Cloud-actionable finding, fix Critical/High and required Medium issues one at a time, add regression tests, run affected/full suites, and independently re-review changed scope. Record accepted unresolved decisions and residual risk.

### K3: Final Cloud quality and distribution gate

- [ ] In a new isolated worktree at final product-code SHA, reproduce documented environment and run Core suite, Windows-target Release solution/test compile, restore Debug/Release child-process crash suites, diff checks; record command, SHA, exit code and counts.
- [ ] From final code, create isolated win-x64 FDD/SCD outputs with production script. Verify PowerShell 7 provenance/hash, fixtures, every manifest/SHA256SUMS file, runtime pack versions, dependencies/licenses/notices, output contents and absence of credentials/user data. Do not publish/sign/commit artifacts.
- [ ] Inventory all restored direct/transitive NuGet/runtime packs and consult official advisory and .NET security release sources with date, URL, versions and evidence. Report failed fetch as unknown; do not update dependencies without authorization.

### K4: Handoff package and stop

- [ ] Create `PHASE_9K_FINAL_CLOUD_REVIEW.md`, independent coverage, issue/audit/project/test/Windows acceptance updates and concrete local acceptance instructions. State which Cloud requirements remain and which checks require Windows or explicit approval.
- [ ] Commit/push each completed slice `[skip ci]`; verify final remote branch SHA, main/instructions/candidate unchanged, no workflow run and clean tree.
- [ ] Stop for ChatGPT final review and user approval; no local migration.
