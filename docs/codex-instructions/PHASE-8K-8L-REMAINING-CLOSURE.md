# Phase 8K～8L：残存69件の監査と具体的な未完機能の閉鎖
COMMON.md、PHASE-8I-8J-CLOUD-EXIT-GATE.mdを参照、本書優先。Cloudで可能な実装・静的監査・合成試験・性能確認を全て完了後にローカルCodexへ引継ぐ。Windows固有実行は別受入。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 開始基準・今回の進め方
renewal/develop開始SHA 0799859db38d200dd5fe5168bad16a19d42e2c2a、main ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md、remote、作業ツリーを確認、instructionsは参照専用。Core402 pass、Release cross-build 0 warning/error。現行359件290完了/69部分/0未調査。復元永続journal、破損/読取不能/dir marker fail-closed、通知送信成功後Delivered/fired/snoozed/history書込み障害と再起動重複防止、PowerShell FDD/SCD、公式NuGet feed 7project/121行/32 unique ID-version match0は前回実施済み。
今回はA=残存監査をグループ単位で完遂、B=CSV取込と検索の具体実装、C=通知・復元・同期の残る合成試験と修正、D=Cloud完了判定。A/Bを独立主要工程にする。過去の成功済み試験/調査を無意味に繰り返さない。各完結sliceを独立commit。長期未実装の改善を毎回「継続課題」として報告するだけにしない。広い新規基盤追加より具体機能を閉じる。

## 2. A：残存69件を分野別に閉鎖
現行AUDIT_COVERAGE_CURRENT.csvをgit ls-filesと照合し自己参照除外ルールを維持。69部分の内訳はApp28、Application engine1、Core.Tests6、Windows.Tests23、docs11。新規変更も含む。
- A1：残11文書（coverage/DELTA/cloud environment/code/data/issue/status/search/security/test audit/classification）を実読し、最新の集計、根拠、歴史記述と現行記述の区別を整合。前回公式feed照合がSECURITY_DEPENDENCY_AUDIT.mdの最新節に明記されているか確認、必要ならPROJECT_STATUSの取得日時/hash/範囲を反映。過去の値や未検証を消さない。基準台帳の部分89と現行69の差を対応path/旧履歴で説明。現行台帳を主指標とし、基準の完了を形式的に増やさない。
- A2：Core6＋Windows23の部分testを全読解、実assertion/関連契約/正常・異常/境界・競合/fixture cleanup/source-onlyとbehavior/未実行を確認。既存詳細根拠を再利用して完了へ。Windows-only runtimeと静的完了を区別。Coreへ移せる重要behaviorを最小変更で本番コードに対して実行。件数増加を目的にしない。
- A3：本番29を責務グループに分ける。(a) BackupService、CalendarRepository、AtomicWriter、GoogleCalendarSyncEngine、GoogleEventMapper、ReminderNotificationService、App startup/shutdownと対応VM/SyncDialogs/ReminderHistoryDialog、(b) recurrence3 serviceと編集/ToDo/Undo/Tags/ImportExport/legacy import、(c) MainWindow XAML/code-behind、navigation/settings/MainViewModel、DialogUiFactory/EventList/ScheduleEditor/TodoEditor。巨大sourceは関数群ごとに未完観点を閉じ、全source読解と関連依存/呼出契約/試験根拠を確認。コードの安全性、失敗、境界、資源、互換性を監査。高リスクの問題は再現→最小修正→回帰。
- 各グループを完結しcommit。静的完了は未読/未確認を残さないこと。Windows実行だけが残る場合は静的完了可、受入は別。残りはpath/関数/未完観点と順序を具体記録。目標は現行359＋新規全件静的完了。形式的な件数達成禁止。Aを他工程の余り時間にしない。

## 3. B：長期未実装の小さな機能を完成させる
### B1 CSV取込 I-019（今回の具体的実装目標）
MainViewModel.ImportExport.cs:29付近はImportAsyncの有効行をエラーがあってもそのままSaveEventsAsyncへ渡す。CalendarCsvServiceの無上限読込みも既知。既存利用者に対し勝手にall-or-nothingへ変更せず、読取/previewと確定を分け、正常件数、不正件数、行番号/安全な理由、同期対象・新規Google登録の影響を表示。有効行のみ取込を明示承認、エラーなし全件取込、取消を選べるよう本番UIへ接続。不正行がある場合に無承認で保存しない。解析後ファイルを再読込して別内容を確定しない。承認対象のimmutable snapshot、DB既存ID/revision/create intent、maintenance/restoreを検証しatomic save。既存CSV互換、formula対策、encoding/quoted newline/escapeを保つ。ファイルbyte/record/field/行数の合理的な上限を設け実読取量を確認。合成CSVで正常、mixed、cancel、変更/破損、大きい入力、小上限、duplicate、intentとtransaction rollbackをテスト。Windows dialogの実操作は別。
### B2 検索 I-009/011（具体的な改善を実装）
CalendarRepository.SearchEventsPageAsync:410～547は同一read txでCOUNT(*)と順序付きfingerprintを別々に全一致走査している。fingerprint readerで行数を同時計数しCOUNT queryを除去する最小改善を先に実施、同じfilter/order/snapshot、cancel、0件・ページclampを保つ。文字列区切りによるfingerprint曖昧性がないか検討し、必要なら長さ付きencoding等へ変更。変更時snapshot無効化は安全側。実SQLite100kで旧SQL pageと新SQL pageを同量（先頭200/次200/全結果）比較、時間/alloc、結果一致。日本語/文化依存substring/時刻/削除/recurrence fallbackを維持。
- 次に同一検索世代で繰り返し展開を再利用できる有界経路、QuickSearch有界化を独立sliceとして実装可能なら完成。DB変化/restore/設定/filter/culture変更に対する検証なしにキャッシュを保持しない。50,000 work budget、正確な結果、取消を優先。snapshot guardを省いて速くしない。性能不足なら実測と理由を残す。
B1/B2独立commit。今まで繰り返し未達のため、今回は上記の具体的な最小実装を優先する。

## 4. C：残る故障条件と安全性
- C1 復元: DatabaseRestoreRecoveryJournalの永続marker/初期化guardは維持。同一プロセス内のfault injectionは実施済み。既存IBackupFileOperations seam等を用い隔離小DB/子プロセスでswap各段階中断→fresh processのrepository初期化拒否を実際に試験。旧DB/WAL/SHM/marker/候補保持、通常初回・成功後起動、取消を確認。可能な範囲でmarker作成/解除失敗、異常live/rollback欠落、directory/破損も既存試験を再利用。保護journal存在時に自動選択/削除/新規DB作成をしない。安全な手動回復手順をREADMEに用意（全候補を別場所へ保全、整合した世代を検証、markerを単に消さない）。実電源断/ACL/disk-full/Windowsは別受入。自動回復を無理に追加しない。
- C2 通知: 前回の本番SQLite fault tests（Delivered保存失敗およびfired/snoozed/history障害後0回再送）を再利用。Stop/Dispose/maintenanceとblocking notifierの競合、明示retry/snoozeの成功/失敗、変更されたsource revision、復元の未確定台帳を残る試験として実施。回数/永続状態/diagnosticをassert。FallbackReminderNotifierの本番behaviorをLinuxで実行可能な最小分離。旧通知仕様を維持、exactly-once保証しない。shutdown drainの一般例外/timeout後の資源解放とbackground ownerを監査。
- C3 同期: 既存one-use approval、Held/OutcomeUnknown照合、ETag/CAS/bulk CAS維持。孤児/複数intent/duplicate mappingの一覧・安全な明示解決を小sliceで本番へ接続。未確定404を未送信とみなさず、別ID自動POST/無断削除禁止。信頼baselineがある通常予定の日時group/色のfield mergeを安全に拡張できる場合は実装。recurrence split/restartと全create入口の合成回復matrixを追加。安全性が証明できない場合は理由付き保留。Google認証は既存client_secret.json、OAuth broker、scope、DPAPI CurrentUser、%APPDATA% token保存先、single-account前提を維持。追加scope・別client必須化・既存token削除禁止。
- C4 小改善: I-018 DST overlap選択、I-025 月予定keyboard/AutomationPeer、I-030 command例外通知、I-008診断共有最小化を監査と連携し、既存コードを活用して独立完結sliceで対応。任意暗号化のような仕様判断を要する改善は安全な方式/互換性/鍵管理/利用者影響を示し、無断のDB強制暗号化や独自暗号を導入しない。未実装をWindowsのみとして先送りしない。
C1/C2/C3/C4は独立。A/Bを圧迫しない。再現可能な問題を優先。

## 5. D：実際のCloud終了判定
- 公式NuGet照合121行/32 unique match0は前回成功（2026-12-02T11:52:45Z取得）。依存版が不変なら結果/取得日時を再利用し失敗CLIを繰返さない。FDD外部runtimeとSCD同梱runtime/native依存の実versionを配布manifest/実ファイルから確認し、公式security advisoryで評価可能な範囲を照合。未確認は明記。新たなfeed確認が必要なら同じ公式直接取得手順。Action tag pinは公式SHA確認時のみ。Actionsは起動しない。
- ISSUE_REGISTER全件を、現版で解決済み、Cloud実装未完、Cloud試験未実施、Windows固有のみ、仕様判断必要に区分。既存安全保留が仕様上妥当な場合は理由/利用者の復旧方法を明示。Cloudで未実装のものを完了としない。各残件を具体関数/受入testに絞り、次回は未達項目のみ。
- 各slice関連試験、最終Linux Core全suite（402基準）、Release Windows cross-build、Windows tests compile、git diff --check、必要なFDD/SCD最終生成とhash検証、差分レビュー。配布基盤再設計不要。Windows実機/実Google API/OAuth/実ユーザーデータなし。GitHub Actionsなし。main変更/PR merge/release/署名なし。巨大生成物commit禁止。独立レビューが利用可能なら実施、不可なら自己レビュー範囲明記。
- 更新したコードの静的監査をcurrent台帳へ反映。PROJECT_STATUSの最新節を先頭に。Windows受入表にはWPF/IME/DPI/複数monitor/keyboard/accessibility/IPC/tray/音/DPAPI/ACL/旧client_secretとtoken/更新/復元を記載。実行許可のないGoogle通信は別承認。各commit [skip ci]、可能ならci.skipでPush、remote SHA一致確認。
- 最終報告：A1/A2/A3の完了実数と残path、B1/B2本番実装と合成性能/回帰、C1～C4実行結果、依存評価範囲、全test/build/publish、Windows固有とCloud未完を分離。Cloud可能作業が残る限りローカルCodexへ引継がない。静的監査100%と製品のWindows動作合格は別。