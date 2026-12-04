# ChatGPT focused review and isolated repair candidates

Base: 352ff3a790953b3694b2b465987031084a40a609 (renewal/develop). The full requested 20 complete repository review cycles are **not completed**. Tree inventory: 383 tracked text files, 3,813,308 bytes. A broad connector scan hit its tool-call limit and yielded no complete coverage record. This is a partial targeted review, not a certification or handoff approval. AGENTS.md is not present at repository root (404). The existing Phase 9F report is preserved.

## Findings and changes

- R-001: scripts/publish-release.ps1 uses .NET GetRelativePath, which Windows PowerShell 5.1 lacks. Add #requires -Version 7.0 before output handling and clarify README; add source-contract test. Also guard the PowerShell fixture.
- R-002: scripts/ReleaseLicenseMetadata.ps1 validated the NuGet declared license file but required a license/copying filename later. Accept a successfully validated file-type declaration regardless of basename. Keep missing/outside-path rejection; add synthetic legal/terms.txt fixture.
- R-003: same-package documents with the same basename were copied to the same destination. Use a Windows case-insensitive name set and deterministic numeric suffixes, preserving separate contents and recorded hashes; use platform-appropriate source identity and case-sensitive sorting. Add nested/root LICENSE.txt fixture comparing both actual contents and final hash.
- R-004: CalendarRepositoryAtomicWriter.SaveEventsAsync preflight used nested Any/All membership checks. Use one ordinal ID HashSet. Keep existing duplicate/expected/new/intent checks and transactions. Add regression cases for missing/extra/case-mismatched IDs, duplicate rows and unmatched intent.
- R-008 (partial): ReminderNotificationService.CheckDueRemindersCoreAsync previously omitted the cancellation token on repository load and recurrence expansion. Pass the token and check it during candidate iteration and before starting a delivery attempt. Existing cancellation/ledger semantics retained; do not introduce a truncation cap which could drop notifications. Add cancellation-during-load fixture and subsequent successful check. This does not solve the unbounded recurrence workload or guarantee timer shutdown cancellation.

## Findings not changed

- R-005: fixed OAuth token key/client ID switching requires SDK and DPAPI validation. No credential or scope change.
- R-006: cancellation and CTS disposal ordering needs actual concurrent execution; current generation guards and ObjectDisposedException handling exist.
- R-007: moved/deleted exception fallback and recurrence budget need further semantic tests.
- R-009: committed CSV save followed by refresh failure; trace actual UI catch and confirm behavior before modification.
- R-010: string-based failure classification: current push operations are Japanese create/update/delete and cleanup/merge categories are recognized. No confirmed misclassification requiring a change from the inspected calls.
- R-011: WPF UIA focus/selection requires actual Windows execution.
- R-012: repository OpenConnection also checks the restore journal at line 2216 in addition to InitializeAsync; same-instance maintenance gate exists. Cross-instance/process TOCTOU needs separate evidence; no speculative change.
- Additional: recurrence exception matching can scan all exceptions per master, reminder diagnostic/notification matching can scan lists repeatedly, and raw reminder exception text needs privacy assessment. Not changed without behavior/measurement evidence.

## Verification

ChatGPT container cannot resolve github.com for git clone, has no dotnet or pwsh executable, and cannot run real PowerShell/.NET fixtures or WPF. GitHub connector can read/write text only. Added real regression tests but did not run them. Static source-contract checks: 5/5 fail against original (expected), 5/5 pass against edited candidate. Independent JS model: 67081 small input combinations compare old/new CSV membership predicates; case-insensitive collision naming model 6/6 distinct. These are structural/model checks, **not** C# or PowerShell tests. No full build or test, no Windows, real Google, OAuth, real data, PR, main modification or release. Superpowers instructions for systematic debugging, code review reception, test-driven development, worktree isolation, plan execution and verification were consulted; runtime RED/GREEN and full independent reviewer not possible. No claim of completed TDD or full 20-pass review.

Candidate is intentionally isolated from renewal/develop. Before promotion: run the new PowerShell fixture, existing Core suite (prior 469), Windows cross-build/test compilation, FDD/SCD actual publish/notice/hash verification, and Windows-only acceptance. Inspect exact diff, update audit/issue ledgers only after tests. Do not merge until verified. Preserve existing user data and client_secret authentication. Do not trigger Actions.
