# Phase 8M～8N：残存51件の監査完遂とCloud受入条件の閉鎖
COMMON.md、PHASE-8K-8L-REMAINING-CLOSURE.mdを参照、本書優先。Cloudで可能な作業を完了してからローカルCodexへ引継ぐ。Windows固有実行は別受入。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 基準と優先順位
renewal/develop開始SHA c5609ac7d125e4ae96c9027d8af0d9de4bfd3d4e、main ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md、remote、作業ツリー確認。instructionsは参照専用。現行360件309完了/51部分/0未調査、Core411 pass、Release cross-build 0 warning/errorとの報告。前回CSV bounded preview/atomic import、検索COUNT重複走査削減、retry/snooze成功とStop drain、FDD/SCD hash検証は実施済み。再実装しない。
A=全静的監査完遂、B=バックアップ中断/通知/CSV回帰、C=同期・検索・UIの未完実装、D=総合ゲート。AとBを主要工程として独立commit。Aを時間切れまで後回しにしない。長期未達の同じ総論を繰返さず、具体的な受入条件を閉じる。Cは独立して完結するsliceを選ぶ。

## 2. A：残り51ファイルの監査（今回完遂目標）
現行AUDIT_COVERAGE_CURRENT.csvとgit ls-filesを突合し自己参照除外を維持。開始時の部分51の内訳：App24、Application1、Core.Tests4、Windows.Tests19、docs3。基準台帳は歴史比較。追加/変更版も監査する。
- A1: Core.TestsのBackupServiceCoreTests、GoogleCalendarBindingGuardTests、GoogleCalendarClientAdapterTests、SyncPersistenceCoreTests、およびWindows.Testsの残19件。全source、assertion/fixture/異常・境界/並行/cleanup/production contract/source-only vs behaviorを確認し静的閉鎖。Windows実行だけが残る場合は静的完了と別管理。既存根拠を利用し不要な再調査をしない。
- A2: App.xaml.cs、MainWindow.xaml/.cs、BackupService、CalendarRepository、ReminderNotificationService、GoogleCalendarSyncEngine、MainViewModel.Sync、SyncDialogs、ReminderHistoryDialogを中心にstartup/shutdown/DB/同期/通知グループを全読解。巨大ファイルは責務別に未完観点を一つずつ閉じる。実際の全関数、依存・呼出契約と既存testを確認。重大な問題は再現、最小修正、回帰。
- A3: FavGCalSchedulerImportService、RecurrenceRuleHelper、RecurrenceSetExpander、MainViewModel.BulkUndo/CalendarNavigation/EventEditing/Recurrence/Settings/Tags/TodoとMainViewModel本体、DialogUiFactory、EventListDialog、ScheduleEditorDialog、TodoEditorDialogを含む残りを閉じる。A2/A3の重複なし。編集・繰り返し・ToDo・検索・Undo・設定の操作契約、失敗・境界・資源・同期・復元との競合を重点確認。
- A4: ISSUE_REGISTER、PROJECT_STATUS、TEST_CLASSIFICATIONを最新実装・試験と照合。最新PROJECT_STATUSの二重見出しと「Release cross-build予定」と実施報告の不一致を実際の証拠で訂正。履歴を消さない。監査台帳と試験記録を最終HEADで揃える。
各グループで実読・根拠・残観点を記録し独立commit。100%目標だが形式的に完了へ変更しない。新規修正は再監査。未達の場合は具体的に未読/未確認の関数と次回の再開位置を示す。Windows runtimeの不足と静的監査の不足を混同しない。

## 3. B：具体的な未完故障試験とCSV互換性
### B1 復元中断→別プロセス再起動（I-017）
既存永続journal/初期化guardとIBackupFileOperationsを再利用。前回から繰返し未達のため、実行できる隔離子プロセスfixtureを今回作成・実行。小規模temp DB（旧DBとWAL/SHMの値が確認可能）に対しswap marker永続化後、旧DB移動後、sidecar移動後、prepared配置後/marker解除前など意味のある境界で子プロセスを停止し、別プロセスの本番Repository.InitializeAsyncが保護markerで拒否することを確認。DB/sidecar/marker/回収候補の存在と内容をassert。子プロセス中断は自分が生成したtest processだけ。通常初回起動、正常復元完了、通常rollback完了で誤停止しない。test process timeout/cleanupを確実にする。OS電源断と区別。
既存journalを単純に消す自動回復は不可。READMEの手動回復手順が未完なら、全ファイルの別場所保全、同一世代のDB/WAL/SHM確認、整合性検査、marker解除判断、再同期前の確認を追記。Windows実ACL/実disk-fullは別。プロセスkill試験が技術的に実行不能なら具体的障害を記録するが、単なるfresh Repository instanceで代用したと主張しない。
### B2 通知スヌーズ/再通知の永続性（I-024）
前回I-024のスヌーズ保存故障fixtureが意図したseamを通らず削除された。今回は実ReminderNotificationService.SnoozeAsync（627～680付近）に沿って、既存本番SQLite+IReminderRepository fault seamでreminder:snoozed、reminder:attempts、reminder:history等の対象書込みのみを故障注入。初回配信→実際に保存されたoccurrence key→明示snooze→故障が発生したことをassert→新service起動/次回dueを検証。snoozed保存成功後attempt RetryScheduled保存失敗の部分状態も確認し、利用者に成功したと見せず誤再送/不明状態の消失を防ぐ。必要なら一貫した永続state更新を最小実装。明示retry失敗、source revision変更、restore/maintenance、Stop/Disposeとblocking notifierの並行を未達分だけ試験。前回の正常snooze/retry/Stop drain/Delivered保存失敗は既存回帰として利用。exactly-once不要。
### B3 CSV回帰・互換性
現CalendarCsvService.ReadBoundedUtf8Asyncは旧File.ReadAllTextAsync(path,Encoding.UTF8)からEncoding.UTF8.GetStringへ変更。旧StreamReader系のBOM自動判別（UTF-16/UTF-32）を失った可能性がある。旧版のBOM付き入力互換をsynthetic fixtureで確認し、必要ならbounded bytesからBOM-awareかつ不正encodingを安全に拒否する処理へ。UTF8 BOM/なし、UTF16 LE/BE、必要な旧対応形式、invalid bytes、引用ヘッダ/改行、escaped quoteのfield上限、parse途中cancelを確認。ParseCsv内のescaped quote branchはEnsureFieldLimit未呼出し、AddFieldにも最終長さ検証がないので上限を超える引用符のfixtureで検証して修正。既存サイズ制限・一度だけ消費・atomic saveを弱めない。
MainWindowのpreviewは件数とカレンダー個数を示すが、個別カレンダーIDや対象名の表示は確認できない。Google新規登録を承認する際、実際の対象カレンダーを確認できるようにする。設定/account/DB restore後の承認、未選択/未知calendarの処理、local-onlyとGoogle intentの意味を検証。前回のCSV安全機能を全面再設計しない。B1/B2/B3独立commit。

## 4. C：長期残存機能の具体slice
- C1 同期 I-002/004/005: 未確定intent/孤児/複数/duplicate mappingの一覧を同期センターへ接続する具体的な小sliceを完成。read-only診断だけでなく、既存stable-ID安全照合の適用可能範囲は明示復旧へ、適用不可は理由と安全な手順を表示。duplicateを自動削除/統合せず、別ID POST禁止。recurrence split/restart/all-create経路の合成回復test。通常予定の信頼baselineで日時group/色の独立変更を安全にmerge可能なら実装し、曖昧なら理由付き保留。one-use approval/If-Match/CASを維持。Google認証は現client_secret.json、OAuth broker、Calendar scopes、DPAPI CurrentUser、既存token path、single-account前提を維持。追加scope/別client必須化/既存token無断削除禁止。
- C2 検索 I-009/011: COUNT統合済み、100k先頭5.2%短縮・alloc37.8%減、次page2.8%遅いという実測を維持。一律高速化としない。QuickSearchの有界結果取得と、同一検索世代のrecurrence再展開削減のうち安全に完結できるsliceを実装。本番処理で日本語substring/文化依存/例外/時刻/安定順/50,000 budget/DB mutation/restore/cancelの結果一致を検証。無条件cache/guard削除禁止。既存通常SQL pagingを再実装せず、同量比較で性能根拠を記録。
- C3 UI/UXと診断: I-025月予定キーボード/AutomationPeer、I-030 command例外通知、I-008診断共有最小化、I-018 DST overlap選択のうち独立完結できるものを実装。少なくとも利用者に見えない失敗を抑える全AsyncRelayCommand呼出箇所確認と必要修正を行う。保留中の機能を無断削除しない。任意暗号化は仕様判断/標準方式/互換性/鍵管理を区別、独自暗号/強制暗号化は禁止。FDD/SCD runtimeの安全性は実versionに基づく範囲のみ評価。
A/Bを圧迫しない範囲でCを実施し、次回の残件は具体操作と合格test単位。ユーザー判断が必要な仕様を勝手に確定しない。

## 5. D：最終Cloudゲートと報告
- ISSUE_REGISTER全件とcurrent台帳を照合し、Cloud完了、Cloud実装未完、Cloud試験未実施、Windowsのみ、仕様判断必要を明確に分離。安全保留と未実装を混同しない。前回NuGet公式照合121行/32 unique ID-version match0（2026-12-02T11:52:45Z取得）は依存版が変わらなければ再利用。公式feedの新取得が必要なら同手順。失敗CLIを反復しない。FDD外部runtime/SCD同梱runtime・nativeの実version、評価範囲/未確認を記録。Actions pinは公式SHA確認時のみ。Actions起動禁止。
- 各slice関連test、最終Linux Core全suite（411基準）、Release Windows cross-build、Windows tests compile、git diff --check、必要なFDD/SCD最終成果物hash。既存の配布手順を利用し不必要に繰返さない。最終コードに対するbuildを実行した証拠を記録。Windows実機/実Google/OAuth/ユーザーデータなし。main変更、PR merge、release/署名なし。生成物commitなし。独立レビュー可能なら活用、不可なら自己レビュー範囲明記。各commit [skip ci]、可能ならci.skip Push、remote SHA一致確認。
- 最終報告：A1～A4現行監査完了数と残path/未完観点、B1子プロセス各境界/B2スヌーズfault/B3互換testの実行結果、Cの完了slice、残Cloud機能/試験、Windows専用受入（旧client_secret/token、WPF/IME/DPI/keyboard、tray/IPC、DPAPI/ACL、通知、更新/復元）を分ける。静的監査100%はWindows合格を意味しない。Cloud未完がある限りローカルへ引継がない。