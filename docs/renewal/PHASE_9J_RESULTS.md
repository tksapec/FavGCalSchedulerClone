# Phase 9J–9K Cloud closure results

作業開始時点は `renewal/develop` @ `24da3da9d011b57ef2671910fa616c5d90a03b20`。指示書は `renewal/instructions` @ `99de55ebeecb968cefad7627f4b9f74ac9ed4180` から取得し、参照専用とした。Google実データ/OAuth、実ユーザーデータ、GitHub Actionsは使用しない。

## J1 — インポート確定と保存後処理

- `ConfirmedImportWorkflow` のasync validation完了後、呼出し元の `SynchronizationContext` が失われて後続callbackがworker threadで動くことを再現。専用pumping context testは修正前に失敗し、context捕捉を維持する修正後に成功。
- 予定データcommit後に行う設定sidecar適用、ObservableCollection/カレンダー選択更新、設定保存、再読込、画面更新を個別のpost-commit actionとして実行。各例外を安全な警告へ変換し、後続actionを継続する。durable event save後に「取込が失敗した」と誤認させて再取込を誘発しない。
- Google照合Pullは取込とは別にローカル既存予定/同期状態を更新し得ること、照合中に移行元が変わった場合は取込を中止しても完了したPullは残り得ることを最終確認dialogに明示。
- 合成DB故障注入: Core postcommit test群を実施。Core全体 **502 passed / 0 failed / 0 skipped**。Windows Release target solution/test cross-build **0 warning / 0 error**。LinuxではWPF runtime caller testは実行していない。
- 対象差分: `ConfirmedImportWorkflow.cs`, `PostCommitActionRunner.cs`, `MainViewModel.ImportExport.cs`, `MainWindow.xaml.cs` と関連Core/Windows test。

残るJ1検証: cancellation/logging failureの専用caller fault-injection、Windows実機のdispatcher/UI操作。Cloud LinuxではWPF実行不可。詳細なJ/K結果は作業を継続して追記する。

## J2 — restore coordinationとSQLite handle

- 2つのrestore lease所有者A/Bで再現。AがDispose後にBがintentを獲得し、Aの2回目DisposeがBのintentを削除して新規接続を許す不具合を確認。lease streamを実際に交換できたときだけintentを削除するよう修正し、二重Dispose回帰testでBが保持中の接続拒否を確認。
- Open後の設定失敗を注入し、SQLite Closed通知中にbarrierを置いたままrestoreが待機することを確認。native connectionがClosedになる前にleaseを解放しないようfailure cleanupを順序化。Close自体が不完全ならconnection leaseを残し、restoreをfail closedにする。
- 合成DBのJ2追加Core全体 **504 passed / 0 failed / 0 skipped**。restore/child-process tests Release **5/5**、Debug **5/5**。Cloud Linuxのprocess/file-lock試験であり、Windows ACL/share-mode実機の保証ではない。
- 対象差分: `DatabaseRestoreCoordination.cs`, `CalendarRepository.cs`, `DatabaseRestoreCoordinationTests.cs`。

## J3 — 繰り返し予定例外検索と割当

- `RecurrenceExpansionService` は各masterごとに全exceptionを再走査し、さらにGroupBy/OrderByでoriginalStartごとのwinnerを作っていた。calendar IDとlocal/remote parent keyからsource indexを作り、系列該当exceptionだけを元のsource順で統合する。winner辞書は1回走査し、`UpdatedAt`が同値なら従来の安定sortと同様に先頭recordを維持する。
- 正確性: local ID、remote ID、同一calendar内のsource key重複、同一UpdatedAt tie、別calendarのremote ID衝突、削除/moved/orphan例外、malformed rule fallback、date/DST、出力順、検索結果、キャンセル、共有work budgetの既存回帰を確認。J3のequal-UpdatedAt duplicate winner testと両parent keyが同じmalformed fallback重複testを追加。独立レビューで同一keyの二重index問題が指摘され、修正前testが2件のexceptionを検出、重複index防止後にpass。
- 比較条件: Linux x86_64 Cloud、Release、3,000 daily series + 6,000 synthetic exceptions (9,000 source rows)、9,000 output events、2 warm-up、5計測反復。同じデータ生成コード/SDK/runtime、test hostで修正前後を測定。修正前 `min/median/max=147.50/184.98/279.51ms`, median managed allocation `96,333,520 bytes`。修正後は独立5反復runが `99.81/116.84/153.09ms`, `95,790,960 bytes` および `104.18/125.48/130.38ms`, `95,737,360 bytes`。run中央値は約32–37%低下し、割当は約0.56–0.62%低下。合成入力/共有Cloud hostに限る結果であり実負荷の保証ではない。
- Core **506 passed / 0 failed / 0 skipped**、Release Windows-target solution/test cross-build **0 warning / 0 error**。本番コードのWPF実行はWindows実機受入に残す。
- 対象差分: `RecurrenceExpansionService.cs`、linked recurrence test群、および `RecurrenceExpansionPerformanceTests.cs`。

## J4 — 通知負荷、候補照合、停止・取消

- 観察した負荷原因: `dueNotifications`内の各通知について `List.Remove` と `candidateDiagnostics.FindIndex` を反復し、実配信時も `expandedEvents.First` を毎回走査していた。3,000件のOutcomeUnknown保留ケースでは二次的な線形検索が複数回発生。
- 修正: occurrence key→最初のdiagnostic index、event ID→最初のsource eventの辞書を一度作成し、保留キーの収集後にdue listを順序を保って一括compact。診断先頭一致、duplicate occurrence keyによる全通知保留、due順を維持。辞書はdue candidateがある場合だけ作る。
- 同一条件計測: Release/Linux Cloud、SQLite本番repository、3,000合成due event + 3,000 OutcomeUnknown attempt、2 warm-up、5計測回。修正前 `168.91/224.09/327.80ms` min/median/max。修正後2 runは `85.83/108.33/195.20ms` および `106.92/112.68/122.97ms`。中央値は約49.7–51.7%短縮。3,000 Candidateを保ち、DueCount 0、PendingDeliveryAttempts 3,000、notifier呼出0。
- 追加故障試験: 15,000 recurrence master展開中の取消（notifier/attemptなし）、inFlight永続化後・外部通知前の取消（台帳を元に戻して次回正常通知）、notifier中取消（InFlight→次回OutcomeUnknown、自動再送なし）、Stop wait中のcaller cancellation（checkは破棄せず、完了後Delivered保存）、block中notifier後のStop drain。未処理dueの配送は永続台帳/次回再評価に委ね、未配送をDelivered/Firedにしない。既存のnotifier失敗、DB write failure、retry/snooze/restart試験も実行。
- Stop drainはnotifierを解放してから完了まで36.29msおよび66.77msを観測（in-flight 1件）。notifierがCancellationTokenを無視して停止しない場合、通常の無期限StopAsyncはdrain待ちとなり得る。呼出側CancellationTokenはStop待機を中断できるが、進行中通知を切り離したりdisposeしたりせず、そのtaskを継続・追跡する。30秒タイマーの重複tickは `_timerCheckTask.IsCompleted` の静的確認のみで、時間待ちruntime testは未実施。
- `ReminderDeliveryLedger`のInFlight/OutcomeUnknown/Delivered semantics、retry approval、snoozeとprivacy sanitizationは変更していない。Windows toast/audio/IPC実行は未検証。
- J4後のCore full suite **513 passed / 0 failed / 0 skipped**、Release Windows-target solution/test compile **0 warning / 0 error**。

## J5 — SQLite検索・接続・atomic writerの実測と限定最適化

- 既存 `scripts/search-benchmark.sh` / `FavGCalSchedulerClone.SearchBenchmarks` にproduction repository経由の `--persistence` 測定を追加。DB lease/照合を含む `OpenConnection`、および `CalendarRepositoryAtomicWriter.SaveEventsAsync` の期待新規ID・作成intent付きtransactionを、fixture専用DBで測定する。データ生成時間、保存時間、割当量、DBサイズを分離して報告し、2 warm-up/10 open runs/5 save runs。各実行で保存event IDとevent/intent件数を照合し、一時DBをfinallyで削除する。
- 同じCloud環境（Debian 13 x86_64、.NET 10.0.15、SQLite 3.53.4）で改修前2回を実測。atomic save medianは1k行で221.47ms/309.46ms、10kで721.19ms/894.02ms、25kで1698.27ms/1730.32ms。改修後2回は1kで68.48ms/91.21ms、10kで534.62ms/524.94ms、25kで1307.64ms/1311.33ms。共有Cloud hostのばらつきを含むため速度目標や他環境保証とはしない。改修前後どちらもexpected-new collision preflight、atomic transaction、intent保存と全event IDの正確性検査を通過。
- 根拠を確認した冗長処理: `expectedNewIds` が指定された場合、writerは全event IDがexpected setと一致することを引数検証し、即時writer reservationを取るSQLite transaction内で全ID/event/create-intentの未使用を確認する。その後の各eventごとの再SELECTは、このtransaction内で競合insertが不可能なため冗長。expected-new行のみ再SELECTを省略し、通常upsert/expectedEvents CAS/create-intent validation経路は維持した。変更前後のCSV atomic safety tests 16件成功。
- 検索: `scripts/search-benchmark.sh` (1k/10k/100k, first/next page) と `--recurrence` (sparse/dense recurrence) は保存最適化の前に実行し、正確性チェックを通過。1k eventはcalendar prefilter 3.94ms/0.877MB、production streamed page 3.14ms/0.550MB、reference full materialization 7.30ms/1.709MB。100k first pageはone-pass 144.14ms/32.6MB、legacy reference 157.63ms/52.4MB。3,000 daily masters+6,000 exceptionsのdense result 9,000件はoptimized 173.11ms/228.3MB、legacy 229.81ms/230.4MB、結果SHA-256 `E938502FE9A5B30477EBB07239469D82C99134A1657BDA313D627D48C37CDD55`。365件selective recurrenceはoptimized 69.56ms/179.3MB、legacy 160.00ms/228.5MB、hash `6006BF9EDDA552E41BD2B1A6F250DF34DC150CA02BDB3C31A740C18FF5269D19`。これらは既存production/benchmark経路の実測で、J5で検索コード自体は変更していない。検索query、snapshot、再展開budgetを変えず、cacheも追加しない。
- `CalendarRepository.OpenConnection` 改修後: 2 warm-up/10計測、min/median/max 0.1517/0.16775/0.2338ms、中央値割当9,920 bytes。測定はconnection + lease/collation setup/disposeを含む。本番SQLite safety lockは弱めていない。
- Atomic save改修後 (2 warm-up/5 measured, 同一synthetic event + pending create-intent per row): validation強化後runで1k generation median 3.14ms/save 91.21ms/17,314,944 allocated bytes/DB 1,171,456 bytes; 10k 34.85ms/524.94ms/170,363,880 bytes/10,387,456 bytes; 25k 112.37ms/1311.33ms/425,503,368 bytes/25,784,320 bytes. Timings include schema init, transaction, lease, event+intent writes; generation excluded. Storage validation checks exact event ID set, exact LocalEventId→OperationId mapping, PendingBinding state and unbound identity after every run. Independent reviewer requested this added mapping validation (Low); fixed and re-ran benchmark. Other J5 diff findings: none.
- J5対象回帰: `CalendarCsvImportSafetyTests` **16/16 passed**. benchmark correctness checks on all run sizes passed. Windows実機I/O、実DB、多重process/SQLite stress、検索UIは未実施。

## J6 — Phase 9I回帰、認証境界、旧main機能差分の確認

- OAuth経路を再確認: `GoogleCalendarApi.CreateClientAsync` は引き続きclient-secret JSONを `GoogleClientSecrets.FromStream` で読み、既存scope、`GoogleWebAuthorizationBroker`、固定credential user key `personal-user`、`AppPaths.TokenDirectory`、`ProtectedFileDataStore`/DPAPI CurrentUserを使用。認証方式・token保存場所・scope・tokenを消去する操作は変更していない。同期前に同じGoogle clientでprimary calendarを取得し、保存bindingのprimary ID、public OAuth client ID、明示確認状態を検証してevent API呼出前に停止する。合成binding testsはprimary mismatch、unverifiable response/lookup failure、unlinked dirty ambiguityとtoken保全、同一client guard+syncを確認。
- identity限界: Google primary calendar IDおよびOAuth public client IDは、token発行先の不変account identifierそのものではない。製品はclient ID/primary ID変更時にconfirmation-required/mismatchでwriteを止め、画面にprimary IDとclient IDを出し、同一accountであることを利用者に照合させる。実token/emailを使ったidentity proofは行っておらず、Cloud fixtureで証明したとは扱わない。I9-03の安全保留を維持し、別account migrationや自動rebindは追加していない。
- 9I/9H残存回帰の再利用: J5完了後のRelease Core全suite **513 passed / 0 failed / 0 skipped** を実行し、restore lease/crash/recovery、sync HTTP分類/conditional writes、latest-search CTS、search paging/recurrence, reminder persistence/privacy/stop, import confirmation/atomicity, activation/startup等のCore/Application境界試験を含めて成功。実行assemblyはLinux net10.0 Release。本suiteにWPF-only ViewModel/IPC/DPAPI/Windows toast実行は含まれず、後続Windows Release cross-buildはJ7/K3で別記。
- 旧main `ec1ebc34f290ef42844c4c852f7da2057bd3255a` とのtracked path comparison: **121 added, 89 modified, 2 renamed, 0 deleted**。追跡ファイルの削除による既存機能消失は見つからない。追加は分離されたApplication/Core/Infrastructure projects、sync/recovery/search/test/管理の補完が主で、renameはpath移設を個別照合対象とする。変更パスが多いため完全な旧mainと各featureの意味的同等性判定はK1の独立ファイルレビューで続行し、0 deletedだけでfeature parity完了とは扱わない。
- J6で新たなCloud再現不具合は確認していない。Windows実OAuth/user account、DPAPI、WPF/ViewModel runtime、GUI操作、Windows IPC/通知は未検証。

## J7 — 中間ゲート

- J1〜J6を停止せず継続し、各実装/計測sliceとJ6結果を本資料に記録。J1/J2は独立reviewで問題なし、J3はreview指摘のキー重複を修正して再レビュー済み、J4のfocused independent reviewとJ5のfocused independent review（benchmark intent mappingのLow修正後再レビュー）を完了。J1–J3の過去レビュー記録を再利用し、各sliceのコード・呼出経路・根拠に照合。
- `DOTNET_ROOT=/home/agent/.dotnet /home/agent/.dotnet/dotnet test FavGCalSchedulerClone.Core.Tests/FavGCalSchedulerClone.Core.Tests.csproj -c Release --no-restore`: **513 passed / 0 failed / 0 skipped**, exit 0, J5後の製品/benchmarkコードSHA `271ba419e27a1a67af13bffa2a845b77eef3fefd`。Windows test runtimeは未実行。
- `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh build`: Windows-targeted Release solution + Windows test assembly compile **succeeded, 0 warning / 0 error**, exit 0; SDK `10.0.404`, `EnableWindowsTargeting=true`, no restore, Debian 13 x86_64。buildは後続K2のWindows-test source-only assertion強化も含む現working treeで実行した。Windows runtime/UIA/DPAPI/toast実機動作を証明しない。
- `git diff --check`: exit 0。K2独立レビュー/追加修正、K1全tracked-fileレビューは引き続き実施中。J7は最終受入ではない。

## K1 — 独立レビュー網羅率（未完了）

- K1基準の製品コードSHAは `0ab15deabcfb641bf8aefff590fca508a1203bb2`。同SHAの追跡ファイル403件をpath/blob SHA付きで `INDEPENDENT_REVIEW_COVERAGE.csv` に棚卸しした。
- 全文確認56件、部分調査31件、未確認316件。全体独立レビュー完了とは扱わない。既存の静的監査済み状態は独立レビューの代わりにしていない。K1の変更があるファイルの一部はK2差分を独立reviewerが限定再確認した。
- guard外の画面catchでraw exception messageを表示する潜在リスクはI-043として記録。実漏えいは未確認。

## K2 — snooze耐久性、recurrence split、操作/テスト修正

- I-038: `RetryScheduledUntil`をattemptにも永続化。単一/ToDo/複数候補の期限前送信を抑止し、期限情報を両方失った旧状態はOutcomeUnknownに保持。missing/corrupt map、期限前後、旧形式、明示retryを合成SQLiteで検証。
- I-039: This-and-following recurrence splitでRDATE parameterとTZID/VALUEを維持、分割occurrenceは未来系列のDTSTARTに委ね、RRULE外RDATE・未対応形式は保存前に拒否。製品helper/expander harnessおよびregression matrixを実行。
- I-040: 月表示dragはcaptureしたsegmentを継続利用し、予定hit領域外へ移動してもthreshold到達時にdragを開始。source-level regressionとcross-buildのみ。Windows pointer runtimeは未実施。
- I-041: DialogAsyncGuard経由の例外本文/stack表示を固定一般文面に変更し、Debugには例外型名のみ。I-043のguard外直接catchは未修正。
- I-042: recurrence cancellation testの固定10ms待機を実occurrence展開barrierへ置換。置換前suiteで1 flaky failure、隔離rerun 1/1 pass。barrier後focused testと最終suiteで成功。
- K2後差分は `/root/review_j123` と `/root/review_remaining_views` が対象箇所を静的再確認。barrier testの対象経路は `/root/review_remaining_tests` が静的再確認。実テストは最終コードK3のCore suiteで実行。

## K3 — isolated final validation/distribution

最終製品コードSHA `0ab15deabcfb641bf8aefff590fca508a1203bb2` を新規cleanroom worktreeで検証。Debian 13 x64、SDK 10.0.404、runtime 10.0.15。

- `./scripts/cloud-env.sh check`, `restore`: 成功。
- `./scripts/cloud-env.sh core-test`: 518 passed / 0 failed / 0 skipped、exit 0、Release。
- `./scripts/cloud-env.sh build`: Windows Release solution/test assembly cross-build成功、0 warning/0 error。
- `dotnet test ... -c Debug --no-restore --filter 'FullyQualifiedName~RestoreCrashInChildProcess_LeavesJournalAndBlocksFreshRepository'`: 4/4 pass。Releaseでも4/4 pass。Linux child process/kill testでありWindows ACL/power lossではない。
- `/tmp/recurrence-split-check` production recurrence helper/expander harness pass。
- `git diff --check` pass。
- PowerShell 7.5.4公式archive hash照合、`Test-ReleaseLicenseMetadata.ps1` pass。FDD 65 payload/66 checksum entries、SCD 522/523。各manifest/checksumと全実ファイルを独立照合、NuGet 18件UNKNOWN 0、package文書34件、FDD apphost文書2件、SCD runtime/apphost文書5件。発行物は隔離 `/tmp/phase9k-release-artifacts` に置き、公開・署名・commitなし。アプリLICENSE未宣言は権利者判断待ち。
- `dotnet list ... --vulnerable --include-transitive` はWindows targeting有効時成功、6 projects脆弱性なし。公式NuGet vulnerability feedと32 unique restored packages、公式.NET 10 release metadataを追加照合。Newtonsoft.Json 13.0.4は該当GHSAの影響範囲外。確認時刻/出典/制約は `PHASE_9K_FINAL_CLOUD_REVIEW.md`。

最終製品コード検証と最終管理文書のcommit SHAは分けて記録する。Windows runtimeは未検証。

## K4 — 記録・停止条件

- `PHASE_9K_FINAL_CLOUD_REVIEW.md`, `INDEPENDENT_REVIEW_COVERAGE.csv`, `ISSUE_REGISTER.csv`, `AUDIT_COVERAGE_CURRENT.csv`, `TEST_CLASSIFICATION.csv`, `PROJECT_STATUS.md`, `WINDOWS_ACCEPTANCE.md`, Superpowers planを最終状態へ整合する。
- 全体独立reviewの未確認316件、I-043、Windows実機試験が残るため、handoff gateは保留。最終commit/push後にChatGPTレビュー・ユーザー承認を待ち、ローカルCodexへは移行しない。
