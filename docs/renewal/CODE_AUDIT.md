# Phase 8Q–8R latest static audit closure (2026-12-02)

`AUDIT_COVERAGE_CURRENT.csv`現行369対象path: **369監査完了 / 0部分調査 / 0未調査**。指定開始時の残40件の内訳は、A1でWindows-targeted tests 19 + 管理docs 3 = 22完了、A2で本番コード18 = 18完了。よって開始時40件は**40/40静的監査完了**。今回新規追加ファイル3件（license resolver、license fixtures、MonthEventLayer AutomationPeer regression test）は元40件と別に数え、3件とも監査完了。静的監査はWindows実機検証を意味しない。

A2ではcurrent sourceの全method/責務群、直接caller、保存/失敗/取消/並行/復元の境界と既存test assertionsを再確認。巨大GoogleCalendarSyncEngine (3,643行) と CalendarRepository (2,539行) は責務別範囲で全読了。変更・追加ファイルも監査台帳へ記録した。`ISSUE_REGISTER.csv`はlicense extraction、QuickSearch pager notification、AutomationPeer identity/UIA event、PII debug/exception findingsを更新。Cloud実行可能テスト・ビルド結果とWindows runtime未実施を分離している。

再帰予定検索の実Repository/production search path測定では合成35,788 occurrenceでfirst/next page medianが約191/183ms、managed allocationが約247MB/page。性能懸念はあるがevent mutation/sync/import/bulk/restoreを通じたinvalidating epochを証明できないためcacheを追加していない。Windows UIA/button binding、DPAPI/notification OS、filesystem power-loss、実Google/OAuthはWindows/別受入のままであり、静的監査完了扱いと混同しない。

# Phase 8I current audit status (2026-12-02)

最新 `AUDIT_COVERAGE_CURRENT.csv`: 現行候補359 paths、監査完了290、部分調査69、未調査0。基準282 pathsは193完了/89部分/0未調査。前回Phase 8Gの358/265/93から、本回の全読解対象を完了へ移し、新規復元journalを追加した。残る部分調査はファイルごとの関数/呼出側/異常系/テストassertionの不足があり、Windows専用だからという理由で静的完了を妨げてはいない。詳細は各台帳の`audit_note`。

今回は本番ソース全体の監査を完遂していない。特にGoogleCalendarSyncEngine、CalendarRepository、BackupService、ReminderNotificationService、App.xaml.cs、MainViewModel partial群、残る大規模テストは部分調査のまま。状態を監査完了へ推測で変更していない。

# Phase 8E–8F current static audit (2026-12-02)

開始時のbaseline/delta claimsは歴史記録。今回の`AUDIT_COVERAGE_CURRENT.csv`は現行候補をpathで重複除外し356件を列挙する（同CSV自身は循環を避け除外）。現行内訳は214 static complete / 128 partial / 14 uninspected。未調査14件は`docs/renewal/`の旧管理文書群。current source/test pathsに未調査はないが、App/ViewModel/service/repository/dialog/testの部分調査が残る。

基準282 file manifestは191 complete / 91 partial / 0 untouched。今回のsource readでCalendarDay/CalendarEventSegment/search/Google/reminder/undo DTO群、tooltip/Todo reminder/sync facade、SyncDiagnostics等を静的完了へ移行。base数はcurrent tree全監査を意味しない。current main inventoryとbaseline manifestの目的を分ける。

同期承認では旧boolの許可経路/true-defaultを撤去し、obsolete互換overloadの明示trueは拒否。one-use preview approval exact identity/fingerprint/ETag/policy/bindingとrevalidation、new conflict/local revision/remote ETag/binding/policy/rerun testsを追加。public defaultは保守的にhold。同期engineの全面監査、destructive policyのWindows UI操作、追加field mergeは残る。

Cloud behavior evidence: Core.Tests full Release suite **385 passed / 0 failed / 0 skipped**。Release Windows cross-build 0 warning/0 error。pwsh 7.7 temp installでisolation FDD/SCD win-x64 script; exact manifest/hashes; FDD tamper/missing/extra rejection and stage rollback. SQLite restore DB/WAL/SHM injected swap failure passed. Notification ledger pure transitions passed, but service end-to-end DB failure/corrupt state/shutdown fault matrix unrun.

## Phase 8C–8D final-audit continuation (2026-12-02)

信頼できるbaselineのない同期競合がPreferLocal/PreferGoogleの予定全体上書きへ落ちる危険を再現し、defaultでは両側を保留しpreviewへfield diffを表示するよう変更。preview確認済みの手動操作のみ既存policyを適用できる。利用者が明示選択すれば片側を置換し得るため、baseline不明の競合を無損失解決する機能ではない。

Held create recoveryは、binding/calendar/stable ID/marker/ETag/元payload一致/unique mappingを確認し、明示承認とatomic revision/operation CASに限る。遠隔payload不一致は自動採用しない。Bulk edit/deleteはconfirmation時のrow snapshotを同一SQLite write transactionで照合し、競合を全件拒否する。

I-033: primary通知成功後のoptional fallback例外でfallbackを再実行するcode pathを確認・修正。test source追加はWindows-targetedのためLinux runtime未実施。

基準282 pathsは開始時137完了/145部分/0未調査。既存監査に全source読解根拠が記録され残件がruntimeのみだった31 fileに加え、今回8 fileをsource全読解後static audit完了へ移し、当時の台帳は176完了/106部分/0未調査（「114 partial」は文書誤記）。今回差分source/testをcoverage deltaへ記録した。Phase 8E現在は191完了/91部分/0未調査。Windows runtimeは別状態であり、未確認内容を完了扱いにしない。

# コード監査（途中）

## Phase 8A–8B closure update (2026-12-02)

`AUDIT_COVERAGE.csv` の282基準pathsは **137監査完了 / 145部分調査 / 0未調査**。開始時に未調査だった57 test sourcesを全読解してA/B/C/D/Eと残存assertion・cleanup・runtime gapを`TEST_AUDIT.md`およびcoverage ledgersへ記録し、6件の過去plan/specは現行実装の証拠ではない歴史資料として全読解した。全ファイル監査完了ではない。145部分調査の実装全域確認とWindows-targeted test runtime/実機UI・通知は残る。

B1 IPC: WPF startup synchronous client waitをasync化し、listenerをdispatcher外で実行、normal exit drainとnonblocking OnExit fallbackへstopを分離。Core protocol tests 6件成功。B2 search: toolbar/page/reload/closeをlatest-wins coordinatorへ統合し、bulk mutation直前にSQLite page snapshotと選択IDを再検証する。B3 ICS: Core配置のZIP parserへ実読取量/entry/event/line/property上限を追加。合成Core tests全体371件成功、Release Windows cross-build 0 warning/0 error。WPF runtime、real Google/ZIP data、Actionsは未使用。詳細は`PROJECT_STATUS.md`。

## Phase 0G〜0J 統合更新（2026-12-01）

通知/常駐/起動終了の静的所見は`LIFECYCLE_REMINDER_AUDIT.md`、データフロー/依存/配布は`SECURITY_DEPENDENCY_AUDIT.md`、テスト個別分類は`TEST_CLASSIFICATION.csv`を参照。新規課題I-022〜I-028を追加。二次起動時の既存window非活性化と通知成功後のfired-state永続化窓、終了時in-flight処理のdrain不在はコード経路で確認した挙動/潜在リスクであり、障害再現ではない。ローカルDB/backup暗号化はコード上見つからずOS ACLは未確認。CLIの脆弱性一覧は内部例外で取得できず、公式feed照合は日時点の限定結果。

基準mainの282対象中、実読解したApp entry/resource/command、maintenance UI、schedule-editor state復帰、tray通知、月予定描画、week-number model/tests等を`AUDIT_COVERAGE.csv`へ反映。現在12監査完了、93部分調査、177未調査。test source 129件はA6/B84/C1/D37/E1。`TEST_AUDIT.md`は候補testの実assertionを追記した。全ファイル静的監査未完了のためPhase 0は未完了。統合設計は暫定。

全面監査は未完了。Phase 0Bでは同期領域を重点調査し、対象と進捗は AUDIT_COVERAGE.csv、個別根拠・条件・提案は ISSUE_REGISTER.csv、詳細は SYNC_AUDIT.md。既存I-001～I-008を実装とテストに照合し、追加I-016を登録。ソース/モック根拠であり、通信障害の実環境再現ではない。

同期は全ページ取得、410後のclean cache回復、通常更新If-Match、pull CAS、skip/失敗時token据え置きがある。一方、削除に条件付き操作がなく、新規登録の応答喪失後の冪等性、通常予定404再登録、全管理対象フィールドの競合方針、Instancesの1ページ限定、アプリ側再試行分類が残る。Google本番への接続・テスト実行はしていない。

SQLiteはWAL、eventsのローカルID主キー、複数インデックス、カラム追加とUTC値補完をトランザクション内で実施する。Google IDの複合インデックスは非一意。移行、バックアップ、並行アクセスの完全性は未監査。

DI登録とRepositoryインターフェースは存在するが、MainViewModelは多くのpartialに分かれ、具体Repositoryを受けるコンストラクターもある。責務境界や循環依存の完全な評価は未実施。検索は範囲取得・繰り返し展開後のメモリ内Contains、Allは1900-2100年未満、処理にキャンセル引数がない。日本語正規化・複数語・検索仮想化の総合評価、FTS移行可否、性能実測は未実施。

セキュリティ: OAuth tokenはWindows CurrentUser DPAPI保護を使用。同期のDEBUG出力に件名等を含む。CSVセルに式接頭辞を無害化する実装があるが、全入出力経路・外部アプリでの有効性は未確認。固定OAuth user IDの実害は未検証。

UIはXAMLにショートカットとドラッグ＆ドロップがある。Windows実機表示・キーボード・スクリーンリーダー・DPI・複数モニター・ダークモードは未評価。READMEと繰り返し実装には正式サポート範囲の区別が明記されているため、実装の存在のみで不整合と断定しない。README全体と実装の照合、通知、終了、非同期、リソース、セキュリティ、テスト品質は未完了。


## Phase 0C〜0Fの統合所見（2026-12-01）

DBはSQLite/WAL、UTC ticks、イベント/タグのatomic writers、snapshot backup、restore preflightとrollbackを備える。DBのremote key一意性/foreign keyはなく、CSVは有効行だけを部分commitする。詳細 `DATA_AUDIT.md`。

日時・ToDoではGoogle timezone IDとOffsetを保持し、DST gapを拒否、既存offsetがあればoverlapを保持する。新規overlapの明示選択、RFC全域互換と広範囲展開上限は未確認。詳細 `EVENT_TODO_AUDIT.md`。

UIは既存WPFの月/週/日、ToDo一覧、shortcut、bulk edit、sync/backup導線を維持しながら段階刷新できる。Cloudでは実機表示/accessibility/DPIを検証していない。WPF維持案と画面wireframeは `UI_DESIGN_PROPOSAL.md`。

検索はrecurrence展開後にメモリ上でsubstring filterし、Allは1900〜2100固定。generation guardはstale commitを防ぐが計算はcancelしない。providerベースFTS5 synthetic probeは検索仕様/アプリ性能を保証しない。詳細 `SEARCH_PERFORMANCE_AUDIT.md`。

この追記で未調査ファイルを監査完了に変更しない。ファイル単位状態は `AUDIT_COVERAGE.csv`、候補管理は `ISSUE_REGISTER.csv`。

## Phase 8G–8H current review (2026-12-02)

本Phaseで古いPhase記録/設計資料14件を全文確認し、歴史的な記録であることと現在の実装・台帳数値を区別するようCurrent coverageへ反映した。Current inventoryは358ファイル（265監査完了/93部分調査/0未調査）。基準tree 282件は191完了/91部分/0未調査。全体静的監査は未完了である。

高リスク領域で、本番ReminderNotificationService全体のWPF非依存Application実行経路、台帳fail-closed境界、本番SQLiteの配信故障試験、BackupServiceのrollback DB/WAL/SHM失敗経路を部分再監査・拡張した。結果と未実施matrixは`LIFECYCLE_REMINDER_AUDIT.md`, `DATA_AUDIT.md`, `ISSUE_REGISTER.csv`に記録。Google OAuth/client_secret.json/既存scope/DPAPI保存の方式は変更していない。

最新Current inventory 358 filesはtracked filesを基準に再計数済み（265完了/93部分/0未調査）。静的監査完了数はWindows実行/通知UI/配布/セキュリティ実機検証完了を意味しない。NuGet vulnerable listはofficial NuGet.org sourceで`Sequence contains no matching element`となりreportを取得できず、既存feed range inventoryは完全なCLI advisory reportの代替ではない。


## Phase 7C・8A追加レビュー（2026-12-02）

今回の通常予定検索はSQLiteのCOUNT/fingerprint/read transactionとLIMIT/OFFSETで最大200件をmaterializeする。count/snapshotの全matched scanとrecurrence full expansionは残り、I-009を部分改善として更新した。

二次起動mutex IPC実装とCloud protocol testを追加。Windows named-pipe ACL/activation/foreground behaviorは未確認なのでI-022を解決済みにしない。Restore notification attempt mergeはevent ID/calendar/revision identityを確認し、異revision snoozeの混入を防いだ。

App sourceの追加静的監査で、`GoogleCalendarExportCompareService.LoadFromZipAsync`はZIP entry count/展開byteの上限なしでICSを全件`ReadToEndAsync`することを確認した。選択するローカルfile入力に対するメモリ圧迫の潜在riskとしてI-032を起票。再現実験や悪用を確認したわけではない。

## Phase 8K current static-audit delta (2026-12-02)

`CalendarCsvService` moved to `FavGCalSchedulerClone.Core` to permit production parsing/import tests on Linux without WPF. CSV parser bounds the actual stream read and rejects malformed structure; MainViewModel now previews and requires explicit confirmation before partial import, and commits stable Google-create intents atomically with events. `CalendarRepository.SearchEventsPageAsync` counts rows in its fingerprint pass instead of a second count query. `ProductionReminderServiceTests` add retry/snooze success and blocking-notifier shutdown drain. These current-source deltas and test assertions are recorded in `AUDIT_COVERAGE_CURRENT.csv` / `TEST_CLASSIFICATION.csv`. Current coverage is 309/360 complete; 51 paths remain partial. Changed 1,844-line MainWindow code-behind and 2,486-line repository remain partial because only changed/related paths were reviewed, not the entire file. Static status is separate from Windows runtime acceptance.

### Current-to-baseline path crosswalk (Phase 8K, 2026-12-02)

Baseline `AUDIT_COVERAGE.csv` retains 282 exact historical paths (193 complete/89 partial). The current manifest has 360 paths (309 complete/51 partial). There are 281 same-name paths: baseline complete 192 remain complete, one becomes partial; baseline partial 42 remain partial and 46 become complete. The current-only cohort has 79 paths (71 complete/8 partial). The missing baseline App CSV service path was moved into Core and is counted among current-only paths. This yields 309 complete and 51 partial without rewriting the historical baseline.
