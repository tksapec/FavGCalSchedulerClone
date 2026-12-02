## Phase 8I test update (2026-12-02)

`ProductionReminderServiceTests`にDelivered ledger write failure後のrestart/OutcomeUnknown/automatic resend blockと、Delivered確定後fired/snoozed/history write failure各ケースを追加。failure seamは実際に発火したことを明示assertし、本番ReminderNotificationService・本番SQLite・fake notifierを使う。

`BackupServiceCoreTests`は復元swap/rollback失敗時のpersistent marker、fresh repository instanceでのfail-closed initialization、malformed markerおよびmarker pathがdirectoryの場合にDBを作らない挙動を確認する。`SyncDialogUiRegressionTests`はソース文字列検査であり、WPF UIの動作テスト代替ではない。既存分類CSVはこの区分を保持する。

Cloud Linux Release Core.Tests: 402/402 pass。Windows-target suiteはcross-build compileのみ。通知UI/音、WPF、DPAPI、Windows shutdown/ACLは未実行。

## Phase 8C–8D final-audit continuation (2026-12-02)

Core.Tests atomicity regressionはsynthetic SQLite内で確認後の並行event editを注入し、stale selection snapshot writeが拒否され最新値を保持することを確認。同期testはsynthetic DB/fake APIでuntrusted baselineの両値保持、Held createのstable-ID/marker/original payload条件、mismatch拒否、明示復旧後POST一回・remote updateなしを検証。全Core suite 376件成功。

ReminderNotificationServiceTestsにfallback failureを再試行しない呼出回数testを追加。Windows targetのためLinuxでそのtestは実行していない。Release solution cross-buildはtest assemblyのcompileだけを検証。

# テスト品質監査（Phase 0I closure 1A）

## Phase 8G production reminder and restore fault coverage (2026-12-02)

`ProductionReminderServiceTests`は本番Application `ReminderNotificationService`、本番Infrastructure `CalendarRepository`/SQLite、fake notifierを組み合わせるLinux動作テスト。Delivered永続化と次回scanでの重複抑止、JSON `null`台帳を保持したまま通知しない挙動、InFlight保存失敗前に外部配送しない挙動を確認する。文字列・構造の検査ではない。

`BackupServiceCoreTests`はsynthetic SQLiteでprepared DB swap失敗時の旧DB/WAL/SHM復元、DB rollback move自体の失敗時にDB回収ファイルを残しsidecar復旧を試すこと、WAL/SHMを退避する段階の失敗で旧DB generation/settingsを保持することを検証する。OS power loss/ACL/disk-full、全組合せのmove/copy failureは未検証。

最新Linux Release Core.Testsは395 passed/0 failed/0 skipped。Windows-targeted suiteはクロスビルド時にcompileのみで、Windows runtime実行は未実施。

## Phase 3B継続 / Phase 4A–4B（2026-12-02）

Core.Testsへ`CalendarEventSearchServiceTests` 7件を追加。実SQLite repositoryとproduction Core search serviceで、Allの1900–2100外singleton、calendar visibility/explicit hidden selection、culture-insensitive substringとcustom end inclusive、repository calendar candidates、事前キャンセル、別calendarに同一remote recurrence IDがある例外分離、occurrence budget超過を検証する。Cloud Linux suiteは316 passed / 0 failed / 0 skipped。

`GoogleCalendarSyncServiceTests`には、DB local revisionがsnapshot取得後に変わる競合時にHTTP updateせずtokenを据え置くケースと、remote非text時刻変更を予定全体上書きせず保留するケースを追加。DispatchProxyとfake API、synthetic SQLiteを使い実Google API/OAuthは使わない。両回帰はCloud suiteに含む。

`scripts/search-benchmark.sh`は1k/10k/100k合成SQLite DBを作成し、production Core search serviceの全候補/SQLite calendar候補filter経路を比較する。1 warmup+4反復。最新結果・limitationsは`SEARCH_PERFORMANCE_AUDIT.md`。これはベンチであり、test assertionがない性能保証やWindows UI測定とは区別する。

現行Release solution cross-buildは修正前にproxy型がWindows互換facadeのconstructorと一致しないコンパイルエラーを検出。testをApplication `GoogleCalendarSyncEngine` constructorに直接つなぐ修正後、Release solution cross-build **0 warning / 0 error**。Windows上でのtest executionは未実施。

基準はmain `ec1ebc34f290ef42844c4c852f7da2057bd3255a`。既存記録の129 `.cs` はAssemblyInfo.csを含む。実際のxUnit test sourceは128ファイルで、AssemblyInfoはcollection parallelizationを無効化する設定のみ。`TEST_CLASSIFICATION.csv`は全129行を維持し、確認済み挙動/実assertionの根拠を対象別に更新中。今回、実読解バッチで11ファイルを監査完了、1ファイルを部分調査へ更新。テストファイル全件の詳細監査は未完了。

## Calendar week number: Phase 1A first Linux execution target

`FavGCalSchedulerClone.App/Models/CalendarWeekNumber.cs`は`System.Globalization.ISOWeek`とBCL型だけを使い、WPF/Windows API参照がない。recordのnamespace/public signatureはMainViewModelとMainViewModel.CalendarNavigationの3 callsiteで使用。月グリッド開始日をDateへ正規化し6行生成、日曜開始時は翌月曜をISO参照日とする。

`CalendarWeekNumberTests.cs`の3つのFactはproduction methodを呼ぶ。ISO年の跨ぎで週番号/tooltip、日曜開始のISO Monday、6行数を実値にassertしている。mock/stubやソース文字列一致ではない。残るtest不足は全行の7日連続性、ISO week 52/53の境界パターン、month gridとのUI binding。Windows suiteは従来Windows専用として残す。

Phase 1A実装では既存modelソースをnet9.0 Core assemblyへCompile Linkし、Appも同じassemblyを参照する。既存test sourceはCore.Tests net10.0からCompile Linkする。Linuxで.NET10 testhostがproduction Core net9 assemblyを参照して既存3 Factを実行し、3/3成功・失敗0・skip0となった。model/testをコピーしていない。本番WPF Appの実動作を検証したことにはならない。

## 構造・文字列検査の扱い

`D`分類はsource/project/README構造を直接読む検査。欠落した配線、保護句、設定値の存在検出には使えるが、文字列があることはruntime実動作を証明しない。例として`ReliabilityHardeningSourceTests`はSQLite package pin文字列とtransaction call順のsource textを確認する。CalendarWeekNumber testsとは証拠の種類を混同しない。D分類ファイルの全test methodを挙動試験へ置換するかは別途ファイル単位調査が必要。

## 現状と再開対象

今のテストプロジェクトは`net9.0-windows10.0.17763.0`でWPF Appを参照するため、Linuxでそのassembly/testhostを実行できない。今回の基盤はpure sourceの小範囲だけをLinuxで実行する。残る監査は`AUDIT_COVERAGE.csv`で状態管理し、未調査のUI/ViewModel/Dialog/App service、残るテストassertions、設定/配布/データ/文書を優先順で続ける。テスト実行、Windows UI/DPAPI、同期・DB障害注入を相互に代替したとは扱わない。


## .NET 10統一後（Phase 1B）

SDK `global.json`は10.0.404/latestFeature。App/Windows.Tests TFMsはnet10.0-windows10.0.17763.0、Core/Core.Testsはnet10.0。Core.TestsをSolutionに追加し、Linux通常test scriptはCore.Testsのみ、Windowsはsolution全suiteを実行する。Linux CI jobはCore.Testsのcoverage artifactを別名でuploadし、Windows artifactと衝突しない。1BでCore.Testsの既存3件はLinux Releaseで再実行し3/3成功。Windows suiteはLinux環境にWindows Desktop runtimeがなく未実行。


## Phase 1C Core抽出テスト

既存sourceをCompile LinkでCore.Testsへ移し、コピーは作っていない。NewScheduleTimeDefaults、DateRangeHelper、EventDirtyFieldTracker、CalendarEventのreminder/recurrence normalization、Todo marker、Google Calendar timezone、CSV formula neutralizationを対象にしたLinux net10動作テストを実行した。Phase 1C時点で39件成功、失敗0、skip0。Core.Testsはproduction Core assemblyを参照する。Windows UIを含む既存suiteは未実行。


## Phase 1D Linux recurrence/CSV実行

`RecurrenceExpansionServiceTests`、`RecurrenceResilienceTests`、`RecurrenceSetRegressionTests`、`RecurrenceRuleRegressionTests`、`RecurrenceExDateTimeZoneRegressionTests`を元の既存test sourceからCompile Linkし、production Core assemblyを呼ぶ。旧Windows Tests suiteではなく、これらのtest casesをLinux net10 testhostで実行して68/68 passed。範囲はoccurrence expansion、series exceptions、RRULE/RDATE/EXRULE/EXDATE、DST/time zone、malformed rulesに限定され、RFC全域やWindows OS behaviorを保証しない。CSV sanitizerはformula prefixes（ASCII/fullwidth）とliteral-apostrophe restorationをCore.Testsで実測。CSV file import/export全体のintegration testではない。


## Phase 2A SQLite Linux runtime suite

Core.Testsに本番Infrastructure projectを参照させ、既存のrepository/maintenance/metadata/preflight/atomic-writer test sourceをCompile Linkして106件を実行、106 passed/0 failed/0 skipped。追加の合成testはbackup作成→restore→設定/予定roundtripと明示DB pathのdirectory isolation。Windows suiteはそのまま維持しLinuxでは実行しない。Core.Testsのparallelizationを無効にし、`scripts/cloud-env.sh test`は毎回専用`TMPDIR`/VSTest artifacts rootを使用し全体削除する。


## Phase 2B同期動作テスト

`scripts/cloud-env.sh test`で247件成功（失敗0、skip0）。`GoogleCalendarSyncServiceTests` sourceをCompile Linkし、CORE_RUNTIME_TESTSでは同一の同期実装`GoogleCalendarSyncEngine`を直接呼ぶ。DescriptionOnlyEditのViewModel結合1件と、末尾のMainViewModel結合6件は条件付きで除外し、Windows suiteでは維持されSolution cross-buildでコンパイルを確認。既存regression sourceのうちInitialSyncRecurrenceWindow、SyncPullEditRace、SyncEditRace、SyncCalendarMoveRace、SyncConcurrentEditClassification、SyncTodoCleanupEditRace、RecurrenceExceptionRecoveryも実SQLite/fake APIで実行。Google SDK adapterはHTTP fakeでPUT URL/If-Match/bodyを実行時検証。`GoogleCalendarIdentityRegressionTests`はMainViewModel依存のため未移行。


## Phase 2C同期安全性・ページング動作テスト

`./scripts/cloud-env.sh test`で258 passed/0 failed/0 skipped。追加testは通常予定/繰り返し例外のIf-Match Delete、missing ETag保留、412→競合計上とdirty維持、Delete 404→tombstone/token保持、通常予定Get/Update 404→再Insertしない、conditional Updateのmissing ETag保留。Google Calendar SDK fake HTTP handlerでDELETE method/path/If-Match、Instances 2ページ目・全query維持・繰返しtoken検出を確認。さらに本番SQLite + Application engine + Google SDK adapterを統合し、2ページ目のrecurrence exceptionをID解決して条件付きUpdateするテストを実行。


## Phase 3A SQLite永続化テスト

Cloud `./scripts/cloud-env.sh test`: **265 passed/0 failed/0 skipped**（Phase 2C比7件追加）。新規`SyncPersistenceCoreTests`はproduction Infrastructure SQLiteでschema version/idempotent Initialize、未知future schemaの副作用なし拒否、legacy schema migration失敗のtransaction rollback、legacy event/dirty/ETag/recurrence/offset state保持、event+create intent atomic rollback、persisted operation binding CAS、不一致binding拒否、snapshot account/calendar/remote namespaceと再起動後読取を確認。Google実API、OAuth、実データは使用しない。Create intent/snapshotは同期engine未接続で、ambiguous Create回復/3-way mergeのbehavior testとはみなさない。


## Phase 3A-2 / 3B regression update

2026-12-01: `FavGCalSchedulerClone.Core.Tests` **282 passed / 0 failed / 0 skipped**. Added production SQLite/fake API behavior for stable remote ID + private marker create and atomic local link/ETag/snapshot/Confirmed, server commit followed by lost response with a new engine recovering through GET and no second insert, SQLite local-link failure followed by restart recovery, old dirty row explicit-intent CAS, duplicate local remote-ID hold/token preservation, operation-safe undo/tombstone, and schema v1→v2 local calendar identity migration. Existing ambiguous idless-row hold and binding tests remain. The same `GoogleCalendarSyncServiceTests.cs` source is linked into Core.Tests, while `MainViewModelTodoTests.cs` now asserts normal schedule/ToDo intent persistence and compiles in the Windows project. Cloud Linux cannot execute the WPF/WindowsDesktop test host, so those ViewModel tests are build-checked only. Google SDK POST is still tested through fake API rather than a fake HTTP request; 409 mismatch, 404 unknown, move/delete race, parallel claim, and backup restore matrix remain unverified.


## Phase 3B closure / 3C foundation regression (2026-12-01)

`DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH ./scripts/cloud-env.sh test`: **300 passed / 0 failed / 0 skipped**. 追加検証は復元後のReady/Pending intent保留とfull-pull、Ready削除のPOSTなしとclaim race、削除後stale eventのCAS拒否、alias identity guard、SDK adapter fake HTTPのstable-ID/marker POSTとGET/409、marker mismatch・404・cancelled remote・remote変更のrecovery、remote response snapshot v2、pure text three-way merge。Release cross-buildでWindows test assemblyもcompileしたが、LinuxにWindowsDesktop runtimeがないためWPF/ViewModel testは実行していない。実Google API/OAuth/user DB不使用。


## Phase 3B final / 3C limited production merge (2026-12-02)

`./scripts/cloud-env.sh test`: **307 passed / 0 failed / 0 skipped**. Added tests cover synthetic stable-create recovery after backup restore and database commit failure with the schema-v3 reason migration, remote clean-pull snapshot v2, independent text field changes, each conflict policy, read-only Preview consistency, and local+snapshot transaction rollback on injected SQLite failure. Existing 300 tests remain passing. Release solution build compiles Windows test/App assemblies with 0 warnings/errors; WindowsDesktop runtime tests were not run. No real API/OAuth/user data or Actions.

## Phase 4C–5A–5B update (2026-12-02)

Cloud Linux behavior tests added: custom date range high-frequency RRULE budget and EXRULE work-budget enforcement (2 new cases, both pass). Release WPF cross-build validates Theme.xaml/App resource merge and XAML compilation. Search ViewModel/EventListDialog and SyncDialogs tests remain Windows-host dependent; these visual/interaction behaviors were not executed here. MainWindow pane ratio, DynamicResource/high contrast behavior, keyboard focus, DPI and screen-reader checks require Windows runtime.

## Phase 5C Cloud verification (2026-12-02)

- `TZ=Asia/Tokyo DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH ./scripts/cloud-env.sh test`: 326 passed, 0 failed, 0 skipped. Added paging boundary behavior and stable-ID create-reconciliation approval/revision-race tests.
- `dotnet build FavGCalSchedulerClone.sln --configuration Release -p:EnableWindowsTargeting=true`: succeeded, 0 warnings, 0 errors; this confirms WPF compilation only, not execution.
- Windows-targeted test assembly compiles as part of the solution, but the Windows desktop test suite was not run on Linux.


## Phase 6C～7B実行結果（2026-12-02）

- `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test`: **347 passed / 0 failed / 0 skipped**。synthetic archive cap/duplicate manifest/live DB unchanged, same-revision notification ledger preservation; logger secret/CRLF/retention/size rotationを含む。失敗した初期duplicate ZIP fixtureとrotation assertionはfixture条件を修正し、最終run成功。
- Linux→Windows solution Release cross-build: 実装途中の旧差分では0 warning/0 error。FileAppLoggerとrestore merge追加後の最終buildはまだ再実行が必要。
- Vulnerability check: NuGet.org current advisory feedに対し6 projectすべてno vulnerable packages。Google/OAuth/user DB/Actions未使用。
- 未実行: Windows test runtime/UI/DPAPI/ACL、PowerShell release、actual FDD/SCD publish, fault injection/power loss/disk full.


## Phase 7C/8A Cloud追加test（2026-12-02）

- `BackupServiceCoreTests`: newer explicit snooze/retryを古いbackupのDelivered stateが上書きしない、異なるevent revisionの現在retry/snoozeを復元予定へmergeしない。Synthetic SQLiteで実行。
- `CalendarEventSearchServiceTests`: SQLite database pageと旧full searchのID/order parity、visible calendar/kind/substring/directive filter、page間snapshot一致、編集後のreset、recurrence fallbackを実行。
- `SingleInstanceActivationTests`: 固定要求のaccept/reject/stopped listener protocolをLinux named pipeで実行。Windows ACLやWPF window動作のテストではない。
- Final Core suite: 356 passed / 0 failed / 0 skipped（Release, .NET 10）。Windows Desktop test suiteはLinuxで実行していない。


## Phase 7C/8A test-source audit (2026-12-02)

既存Windows test sourceを20ファイル全体読解し、behavior assertionとsource-string/structure検査を区別してAUDIT_COVERAGE.csvへ反映した。うち6ファイルはD相当のsource assertionを含み（CalendarDayTests, DescriptionClipboardRegressionTests, MonthEventLayerDragStateRegressionTests, ReminderNotifierCancellationSourceTests, SettingsAtomicSaveSourceTests, UiDiscoverabilityRegressionTests）、文字列の存在/順序をruntime挙動の証拠として扱わない。残る14ファイルはproduction helper/service/repository/ViewModelへassertionを行うが、このWindows-targeted suiteはLinuxで実行していない。対象の実行確認はWindows hostに残し、全128 test source監査も未完了。

## Phase 8A–8B B2/B3 regression slice (2026-12-02)

- Full `./scripts/cloud-env.sh test`: **371 passed / 0 failed / 0 skipped** before final retest. Added 4 latest-request coordinator behavior cases, synthetic ICS ZIP entry/aggregate size caps, entry/event/line caps, multi-ICS folded line/TZID compatibility and cancellation, plus SQLite soft-delete page snapshot invalidation. These execute in Linux Core.Tests.
- `EventListSearchConcurrencyRegressionTests.cs` was read in full; the retained-selection helper assertion exercises behavior, while source-string/order checks are D-class static assertions. They were updated to coordinator wiring but do not validate WPF runtime races.
- Windows-targeted UI test runtime, mid-read cancellation timing, real Google export files, compression-ratio-specific bomb fixture, and high concurrency load remain untested.


## Phase 8A–8B test-source audit continuation (2026-12-02)

30 additional previously-uninvestigated Windows test sources were read end-to-end and individually recorded in `AUDIT_COVERAGE.csv`/`AUDIT_COVERAGE_DELTA.csv`: A=5 platform-independent behavior candidates, B=16 dependency-separation candidates, C=0 Windows-only behavior tests in this slice, D=8 source/document-structure tests, E=1 test-runner configuration file. Categories describe test-source nature/migration potential, not evidence that the Windows-targeted assembly executed. Several files combine behavior and D assertions; the row notes distinguish them. Six historical superpowers plan/spec documents were also fully read and marked complete as historical documentation; their old completion/build claims were not revalidated.

Six more previously-uninvestigated test sources were fully read and classified in the coverage ledgers: A=2, B=3, D=1. Synthetic backup/SQLite/ViewModel tests remain platform dependency-separation candidates; source-order tests remain D and are not runtime evidence.

Two further source files completed: `RetiredCloseBehaviorSettingTests.cs` (B+D) and `TimeZoneDayShiftRegressionTests.cs` (B); static assertions and DST cases, plus untested edges, are recorded in both coverage ledgers.

Five additional previously-uninvestigated test sources completed: B=3 and D=2; their assertion mechanisms and gaps are per file in the coverage ledgers. Another six full source reviews completed in this pass: B=4, B+D=1, D=1, A=1 (seven files), including configuration/error cases, calendar moves, reminders and month rendering source checks. These source reviews do not substitute for the Windows runtime suite.

Additional complete reviews: `MainViewModelRecurrenceReminderTests.cs` (B), `ScheduleEditingRegressionTests.cs` (D+B), and `TagServiceTests.cs` (A); details and remaining assertions are recorded per file.

`FavGCalSchedulerImportServiceTests.cs` (B) and `GoogleEventMapperTests.cs` (A) were read end-to-end; positive/repair/preservation assertions and cleanup/compatibility gaps are recorded per file. The legacy-import tests use synthetic binary/INI/ICS input only.

## Phase 8A–8B untouched-file audit closure (2026-12-02)

All 57 test sources previously marked 未調査 were read in full and individually classified in the coverage ledgers. Primary migration classifications for this 57-file tranche: **A=9, B=33, C=0, D=14, E=1** (mixed behavior/source tests retain both labels in their row). All six previously untouched superpowers plans/specs were read as historical documentation and marked complete; their stale branch/test claims were not revalidated. This closes the Phase 8A–8B 未調査 cohort, but does not complete the 145 files still marked 部分調査 or run the Windows test suite.


## Phase 8E–8F Cloud test verification (2026-12-02)

Release `FavGCalSchedulerClone.Core.Tests` full run: **385 passed / 0 failed / 0 skipped**. Eight targeted approval/legacy API cases cover late-added conflict, local revision, remote ETag, binding/policy/calendar change, one-use approval reuse, and rejection of explicit legacy bool authorization. The full suite also exercises synthetic SQLite restore failure preserving prior DB/WAL/SHM, Core notification ledger restart-to-OutcomeUnknown/automatic retry block/explicit retry policy, and restore-state merge cases.

Five previously unlisted Core test sources were read end-to-end and added to `TEST_CLASSIFICATION.csv` / coverage: `CalendarEventTests` (A), `CsvCellSanitizerTests` (A), `GoogleCalendarTimeZoneCoreTests` (A), `RepositoryPathIsolationTests` (B), and `TodoMarkerServiceTests` (A). They call production behavior and are not source-string tests. The 385-test run is Core.Tests only. Windows-targeted WPF/service integration tests compile in Release but were not executed on Linux; in particular notification service claim/delivery/database-failure injection remains open.

## Phase 8K Core verification (2026-12-02)

`CalendarCsvImportSafetyTests` adds seven production-parser/SQLite tests: quoted multiline parsing and errors, bounded size/field/record inputs, one-shot preview snapshot despite file replacement, formula-safe roundtrip, existing/duplicate ID rejection, and rollback of event insert when intent save fails. `ProductionReminderServiceTests` add explicit retry/snooze state transitions and StopAsync drain of an in-flight blocking notifier. `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test` passed 411/411, 0 skipped. Windows-targeted tests were compiled only; actual file picker, notification OS host and WPF runtime were not tested.

## Phase 8K remaining source review slice (2026-12-02)

`RepositoryAtomicityCoreTests.cs` (4 behavior facts/27 asserts) was read fully and is included in the 411-pass Linux Core suite. It tests unchanged Todo/recurrence snapshot acceptance, stale selected-row rejection/preservation, stale synced upsert rejection, and atomic tag rollback. `BulkEventOperationRegressionTests.cs` (9 facts/60 asserts) was also read fully; assertions cover bulk update/delete counts, Todo reminder exclusion, generated recurrence/missing target handling, and dirty/tombstone state. Its MainViewModel/SQLite cases compile in the Linux→Windows cross-build but the Windows test assembly was not executed. Static review found the fixture creates per-test GUID SQLite paths without clearing pools or deleting DB/WAL/SHM files; logged as I-034, not fixed here.


## Phase 8K fixture cleanup follow-up (2026-12-02)

`SyncEditRaceRegressionTests` and `BulkEventOperationRegressionTests` now implement class disposal that clears SQLite pools and removes their per-test DB/WAL/SHM paths. The former is source-linked and executed in the 411-pass Linux suite. The latter depends on MainViewModel/WPF and was only compile-verified in the Release Windows-targeted build, so actual Windows temp-directory cleanup remains unverified. I-034 tracks this remaining evidence limitation.
