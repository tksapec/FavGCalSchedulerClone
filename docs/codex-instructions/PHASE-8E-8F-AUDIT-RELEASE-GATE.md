# Phase 8E～8F：静的監査の完遂、承認範囲の安全化、Cloud配布・回復ゲート
COMMON.md、PHASE-8C-8D-FINAL-AUDIT.mdを参照。本書優先。Cloudで可能な実装・静的監査・合成動作試験・性能計測・cross-build・配布確認をすべて完了してからローカルCodexへ引継ぐ。Windows固有実行は別ゲート。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 基準・優先順位
renewal/develop開始SHA e1906e454a1b3b6a148f69d5f8f94753a3ea7e70（a6922d3は前回開始点）、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md、remote、作業ツリーを確認。指示branchは参照専用。前回376 Core.Tests成功、Release cross-build警告/エラー0。基準282件中176完了/106部分/未調査0。DELTA台帳は258行中165完了/93部分（基準との重複あり）。
今回A=残存監査の集中閉鎖、B=同期の明示承認と一括処理の安全性、C=配布/復元/通知の合成故障検証、D=その他Cloud残課題と総合ゲート。A/B/Cを主要工程とし、各独立sliceをcommit。新しい広範な基盤整備や過去の調査のやり直しは避ける。Aを最後の時間余りで実施する扱いにしない。未完の工程が他工程を停止させない。

## 2. A：残存静的監査の完遂（独立主要工程）
- 基準AUDIT_COVERAGE.csvの106部分とDELTAの93部分を実ファイルパスで重複排除し、現HEADのtracked source/test/script/config/docを突合。移動/削除/追加/同一pathの変更版を区別。基準282件の集計は維持。現行全対象の集計を別に作る。DELTAの歴史版・同一path重複を現行未監査件数に足さない。
- 106部分はApp系58件、Coreへ移動したsource1件、Tests44件、その他3件（開始時実集計で訂正）。まず44件の部分調査testを関連production codeとともに閉鎖し、次いで残存サービス19・ViewModel14・Dialog8・Models12等の未完観点を全読解。DB/同期/保守/通知/設定/recurrence/一括/Undoの高リスク群を優先。実読根拠のあるものは静的完了に移し、Windows実行は別受入表へ。実読のない項目を「Windowsのみ残る」として完了へ移さない。現版差分は完了済みファイルでも必要な再監査を行う。
- 各残観点に対し関数、呼出側、入出力、正常/異常/境界/競合/資源/互換性/安全性、既存test assertionを確認。source-only testsとbehaviorを区別。test未実行を成功と書かない。発見した問題は再現、最小修正、回帰試験を行う。大規模な修正は別sliceへ。既存台帳の根拠を再利用し、形式的な文書増量は避ける。
- 目標は基準282/282静的完了かつ現行追加/変更版の静的監査完了。全件閉鎖できない場合は実際に残ったパス、具体的未完観点、次の処理順を記録し、次回は残件集中。単に部分→完了の件数だけで評価しない。PROJECT_STATUS最新節の「114部分調査」を実台帳106へ訂正し、履歴を維持。Aは独立commit。

## 3. B：同期・一括処理の安全性の最終修正
### B1 手動競合承認を対象に束縛（最優先）
e1906e4で通常/自動同期の信頼baseline不明競合を保留した点は維持する。一方MainViewModel.Sync.cs:179～210はpreviewWasConfirmed boolのみをSynchronizeAsyncへ渡し、428～503で設定と同期状態を再取得。GoogleCalendarSyncEngine.cs:2230～2267はallowUntrustedConflictPolicyOverride=trueなら全plan中の不明baseline競合をNotApplicableへ戻す。preview後の新規競合、remote ETag/local revision/同期先/選択policy変更まで承認されたと解釈される可能性がある。public legacy overloadもtrue既定。実SQLite+fake APIで具体的競合を再現して修正。
- 承認対象はpreviewで表示した個別競合に限定。immutable approval descriptor（binding ID/actual calendar/local ID+revision/remote ID+ETag/比較対象fields・baseline availability/選択policy又は明示action）を作り、previewにない対象を保留。preview後の追加/変更/削除/設定変更/restore/切替え/再実行で承認を失効させる。再確認を促す。単なるpreview表示の一般同意と片側データを破棄する明示承認を区別し、対象/失われる内容/不明な基準をUIで示す。利用者が確認しない競合は同期しないが、正常な無関係行/calendarは続行可能な範囲で続行。
- engineの通常/public既定は保守的にfalse相当へ統一し、既存直接呼出しが本当に明示破棄操作なら別の明示的API/overloadへ移す。legacy互換は安全性と両立する範囲に限り、承認のないtrue既定に依存するtestを無条件成功へ書き換えない。全呼出箇所と意図を確認し契約変更を記録。binding/identity/ETag/local revision/operation/snapshotを送信直前とDB commit時に再検証。If-MatchとCAS、未確定remote成功の回復を維持。previewの作成自体は読取のみ。
- 合成回帰: preview後に別の競合が追加、同じlocal再編集、remote ETag変更、calendar/account/policy変更、承認キャンセル、restore、preview対象のみ成功、並行自動同期/rerun、412/HTTP結果不明/DB失敗、旧host既定保留。承認なしの新規競合について外部更新/削除/ローカル上書き0を検証。previewと実行の分類一致。
### B2 既存の安全な回復とfield group
- e1906e4のHeld/OutcomeUnknown再照合（元payload/marker/ETag/identity/CAS）を維持。CancelledBeforeRequest/未送信/別account/孤児/複数/移動/remote payload相違を一律確定しない。孤児・複数・duplicate mappingも見える一覧と安全な明示解決を可能な範囲で接続。remote削除/別ID自動POST禁止。正常な別calendarをブロックしない。alias/canonical重複とrestore/restart/split依存、全create入口のintent整合を合成試験。
- text-only mergeは維持。独立した日時group（start/end/all-day/TZ）と色のmergeを信頼baselineがある通常予定へ安全に拡張できる場合は本番実装。Google固有属性/通知/ToDo/recurrenceを無断上書きしない。未対応の真の競合は理由を表示し明示選択を提供。安全保留を明確な仕様とし、任意の自動mergeのために複雑化しない。
### B3 一括処理CAS
- CalendarRepositoryAtomicWriter.SaveEventsAsync(expectedEvents)のtransaction内照合は維持。EventListDialog→MainViewModel.BulkUndo→writerの全呼出経路を確認。生成occurrenceをsource master/exception identityへ変換する経路、preview前と承認後の選択snapshot、実変更する全行のCAS（複数例外/series、Undo、hard delete、tag/関連create intent）、保守/restore中の競合を確認。selected rowだけを照合して派生変更行が無防備にならない。期待状態の参照が操作途中にmutable objectで書き換わらないこと、failure時caller状態rollbackを確認。合成SQLiteでbarrierによるstale/失敗/全件原子性テスト。B1を優先し、B2/B3は独立小slice。

## 4. C：長期未検証のCloud配布・復元・通知（独立主要工程）
### C1 配布ゲート（今回実行を優先）
Phase 7B以降PowerShell本体と新manifest/hash付き配布の実生成が未検証。Cloudにpwshがないことを理由にWindows専用と決めつけない。公式配布物の一時導入可否を実際に確認し、許可された環境で取得・検証し、可能なら隔離checkout/一時出力で構文parseとpublish-release.ps1のFDD/SCD win-x64を実行。Windows固有処理があればCloudで実行可能なpure PowerShell部分を分離して実行。SDK/runtimeは既存bootstrapを利用。無断のシステム変更なし。取得不能/実行不能なら具体的な試行結果を記録し、既存dotnet publishのFDD/SCDと同じmanifest/hash検証を実行する代替Cloud script/helperを用意。manifestが正確なRID/version/deployment/runtime/license、payload全hashを記載し、SHA256SUMSがmanifestを含めて検証可能、余分な/欠損/改変ファイル検出を試験。実際の成果物を検査し、exe/dll/native SQLite/data/license等、secret/OAuth/DB/logが含まれないことを確認。previous recoveryのproduct/正常性、abandoned lock、move失敗、cleanup失敗で旧成果物を保全する故障注入を実施。巨大生成物Git追加/公開release/署名はしない。Windows起動/更新は別受入。NuGet 7project対6projectの未照合差を解消し対象/取得日時/結果を記録。Action tag pinは公式SHA確認時のみ、Actionsは起動しない。
### C2 DB復元と通知の故障注入
既存BackupServiceのbounded ZIP/事前検証/通知revision照合を再利用し、実SQLiteとtemp fileでDB/WAL/SHM移動の各失敗/cancel/rollback故障を注入可能な最小adapter/test seamを追加。旧DBを保全、回復不能時はrollback pathを残して再開方法を明示。通常のdisk fault simulationを巨大ファイル/実ディスク破壊なしに行う。復元途中の強制終了に対する完全原子性を断定しない。実OS kill/disk/ACL試験と合成故障注入を区別。
通知ledgerは実SQLite+fake notifier/clockで、claim成功/失敗、配信成功後のDB失敗、InFlight restart→OutcomeUnknown、明示retry/snooze、異revision/旧backup/corrupt JSON/null、fallback exception、maintenance/stopを検証。既存Windows testsのbehavior部分をCoreへ移せるよう必要最小限抽出。前回FallbackReminderNotifierの重複呼出し対策をLinux behavior testで確認できる場合は実施。WPF popup+DB exactly-onceを保証しない。未確定通知の自動再送・無条件消去禁止。既存正常通知時刻と設定互換を維持。終了drainのbackground owner/timeout/例外経路も監査で必要な修正。
C1/C2独立commit。Windows実機不足を理由にCloudで実施可能な合成試験を見送らない。

## 5. D：その他の残課題と最終品質ゲート
- I-009/011の毎page COUNT+fingerprint走査、recurrence fallback再展開、quick search data pagingを前回指示と既存benchmarkに基づいて安全な小sliceで改善。snapshot/世代/文字比較/recurrence意味/取消を維持。改善の実測は同取得量で比較。FTSや新DB基盤を無理に導入しない。I-025のMonthEventLayer keyboard/AutomationPeer、I-018 DST候補選択、I-019 CSV取込前preview、I-030 command例外可視化、I-008 診断共有最小化等も実装未完の範囲を明確化し可能なものから完了。任意暗号化は標準方式/鍵管理/互換性の安全性を確認できた場合のみ、独自暗号やDB強制暗号化は禁止。追加OAuth scopeやmultiple accountsは無断導入しない。未採用を技術上の仕様制約として記録する場合は具体的な理由、代替と利用者影響を示し、未実装を勝手に完了扱いしない。
- ISSUE_REGISTER全件を「実装/Cloud試験完了」「Cloud実装未完」「Cloud試験未実施」「Windows固有受入のみ」「仕様制約/ユーザー判断必要」に分類。既存試験証拠を使い、解決済みを再設計しない。残るCloud作業はfile/function/受入test単位で特定。Windows実行表を作るがローカル移行はしない。PROJECT_STATUS、AUDIT_COVERAGE/DELTA、TEST_AUDIT、ISSUE_REGISTER、DATA_AUDIT、SECURITY_DEPENDENCY_AUDIT等を差分更新。
- 各slice関連test、最終Linux全Core suite（376基準）、Release solution Windows cross-build、git diff --check、合成SQLite/fake API/IPC/restore/fault/publish/hash、Windows test compile、実際の差分レビュー。実Google API/OAuth/実ユーザーデータ/Actions禁止。main変更、PR merge、release禁止。独立commit [skip ci]、可能ならci.skipでPush、remote SHA一致確認。サブエージェントを使える環境なら独立レビューを活用可、使えないなら自己レビューと明記。
- 報告はA～D実績と残り、基準282件と重複排除した現行監査の完了/部分、手動承認と同期回復の範囲、故障注入・publishの実行有無/結果、全テスト/ビルド、具体的Cloud残件、Windows専用受入、commit/Push。Cloud側の未完を残したままローカルへ引継がない。