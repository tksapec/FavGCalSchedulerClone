# Phase 8O～8P：残40件の静的監査と未完機能の実装閉鎖
COMMON.md、PHASE-8M-8N-FINAL-CLOUD-CLOSURE.md参照、本書優先。Cloudで可能な実装/静的監査/合成試験を完了してからローカルCodexへ引継ぐ。Windows固有実行は別受入。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 基準、今回の重点
renewal/develop開始SHA ce9b7cd7e514d864cc730990c061c228c60358cb、main ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md/remote/作業ツリー確認。instructionsは参照専用。現行361件321完了/40部分/0未調査。Core427 pass、Release cross-build 0 warning/error。復元4境界の子プロセス停止→親でfresh Repository初期化拒否、snooze/attempt/historyのatomic保存と3キー故障注入、CSV BOM互換/field cap/cancel/対象calendar表示は実施済み。これらを再実装しない。復元testのsidecarはsentinel bytesであり実WALの整合復旧を保証しない。子プロセス停止後のguard確認は親processの新Repositoryであり、Windows起動そのものではない。
今回はA=残40ファイルの静的監査を閉鎖、B=同期センターと診断保護、C=検索・アクセシビリティの実装、D=残りの具体的品質ゲート。A/B/Cを独立した主要工程とする。長期間未完の同じ機能を調査だけで終わらせない。大規模新基盤ではなく小さい完結sliceを選びcommit。過去の成功済み試験を繰返し実行するだけの作業を避ける。

## 2. A：残40件を全読解し監査完了を目指す
AUDIT_COVERAGE_CURRENT.csvとgit ls-filesを照合、自己参照除外を維持。残40はproduction18（App services6、VM5、dialogs6、Application engine1）、Windows.Tests19、docs3。Core.Testsの部分は0。新規/変更sourceは再監査。
- A1: Windows.Tests残19（AutomaticSyncRerun、BackupRestoreConcurrency、BackupService、CalendarRepository、CalendarSegmentLayoutService、DialogDto、GoogleCalendarSyncService、GoogleTimeZoneRoundTrip、InitialSyncRecurrenceWindow、MainViewModelTodo、RecurrenceExceptionRecovery、RecurrenceScopeTimeZone、ReminderDeliveryDurability、ReminderNotificationService、RestoreMaintenanceBoundary、SearchEventList、SyncPullEditRace、SyncTodoCleanupEditRace、UndoConsistency）。ファイル全体を実読し全test assertion、fixture、production contract、異常/境界/競合、source-only/behaviorと未実行を確認。既存監査根拠の確認で不足を埋める。Windows runtime未実施だけで部分扱いしない。巨大GoogleCalendarSyncServiceTestsは関数群ごとに全読解し、既存Coreリンク実行の範囲とWindows専用範囲を区別。
- A2: BackupService、CalendarRepository、ReminderNotificationService、GoogleCalendarSyncEngine、MainViewModel.Sync、SyncDialogs、ReminderHistoryDialogを責務ごとに分割して全読解し、DB/通信/永続化/異常/競合/資源/入力/回復の残観点を閉じる。巨大ファイルの最初と最後だけの読解で完了扱いしない。C等の実装変更箇所も含め再監査。
- A3: FavGCalSchedulerImportService、RecurrenceRuleHelper、RecurrenceSetExpander、MainViewModel.CalendarNavigation/Recurrence/Settings/MainViewModel本体、DialogUiFactory/EventListDialog/ScheduleEditorDialog/TodoEditorDialogの残観点を閉じる。編集/recurrence/同期/Undo/検索/設定/restoreの契約を呼出側まで確認。Settingsのように過去の全読解根拠が既にあるものは最新差分と残観点を確認して静的完了判定。重大な問題は再現→最小修正→回帰。
- A4: ISSUE_REGISTER.csvの全issue、PROJECT_STATUS.mdの全履歴/最新記述、TEST_CLASSIFICATION.csvの全現行test pathと分類を実際に照合。旧記録を削らない。最新節の正確さ、未実施/実施済みの区分、現行/基準/DELTAを整合。管理文書3件は今回閉鎖。
A1～A4を独立完結させcommit（小規模文書とtestを先に閉鎖してもよい）。各残観点の根拠を短く記録。目標は現行全対象の静的完了、形式的な100%禁止。未達時は未読関数/具体観点・再開順を明記。Windows runtimeの不足を理由にCloudの静的読解を先送りしない。

## 3. B：同期センターの残機能と診断共有
### B1 I-002/005：孤児・複数intent・重複mappingを可視化
現GoogleCalendarSyncEngine.LoadDiagnosticsAsync:1013～1045は全createOperationsをlocal ID毎に最新1件へ集約しdirtyEventsからDirtyItemsを生成する。このため孤児、clean rowに残った未確定intent、同一local IDの複数intentが一覧から欠落/隠蔽されうる。read-onlyのoperation単位診断を追加し、本番SyncDialogsに独立一覧として接続する具体sliceを今回完成。
- 未確定operation全件と必要なconfirmed/duplicate関係、状態、reason、local/source/calendar/remote identity、最終時刻、保留理由、local row存在/状態、同一IDのoperation数を安全に表示。canonical/primary aliasを既存identity guardと合わせ、duplicate mappingは件数・関係local行・対象calendarを独立表示。全dirty一覧を再設計しない。取得はread-onlyでGoogle認証不要のローカル診断経路を優先。本文やtokenを無用に表示しない。
- 既存Held/OutcomeUnknownの安定ID照合で安全に明示確定できる単一operationは既存preview→承認→再GET→CASを再利用。mismatch/orphan/multiple/duplicate/CancelledBeforeRequest/移動/別binding等は理由と安全な手順を表示。安全性のない操作は無効化し、強制解除/別ID POST/remote削除/自動統合なし。実装可能なら証拠の揃う個別解決を追加するが、安全保留を解除するだけの処理は禁止。合成SQLite+fake APIで各診断の表示用DTO、0書込み/0API、複数/孤児/clean/alias、正常既存回復を確認。
- I-004の個別one-use approvalとtext mergeは維持。日時group/色の独立変更mergeは信頼baseline/If-Match/CAS/Google固有属性維持を証明できる通常予定に限定して別slice。recurrence split途中失敗/restart、全create入口の回復試験は未達分を具体的に実施。危険な全体上書きなし。既存client_secret.json、OAuth broker、Calendar scopes、DPAPI CurrentUser、既存token path、single-accountを維持。追加scope/新client必須/既存token削除は禁止。
### B2 I-008：診断export既定の個人情報最小化
SyncDialogs.cs:593～644 BuildDirtyCsv/BuildDiagnosticsLogはTitle、local/remote/calendar ID、開始時刻、Google/例外本文、pageToken等を無条件で出力。利用者向けアプリ内詳細診断は維持し、共有用exportは既定で最小化された内容（件数、分類、操作、状態、時刻の必要精度、HTTP status、関連づけ用のexport内一時番号等）へ。secret/token/ID/予定本文/自由記述エラーを含めない。必要な個人用詳細exportは別の明示選択と保存前の内容警告を用意し、認証情報は詳細でも出力しない。ログ容量、CRLF、CSV formula injection対策、保存失敗を確認。WPF非依存formatterを本番接続し、合成secret/タイトル/ID/例外/pageToken/改行/数式で漏えいしないことをテスト。元診断DBを無断消去しない。B1/B2独立commit。

## 4. C：検索・アクセシビリティの具体機能
### C1 I-009/011：QuickSearchのページング
MainViewModel.Search.cs RunSearchForYearAsyncはSearchYearEventsAsyncの全結果をReplaceAllする。CalendarEventSearchService.SearchPageAsyncの既存通常DB page（200件）をQuickSearch本番へ接続し、前/次、件数/範囲、結果の完全/部分を表示。全結果をUIに展開しない。既存年固定、view復帰、選択/編集/再検索、latest-wins、cancel/close/restore、filterと表示色を保つ。純状態モデル＋実SQLiteで初/次/最終/0件、query/year/view変更、結果更新、stale generationを確認。詳細検索のページを壊さない。100kで同量比較、初回/次page/allocを測る。無条件で200件に切り捨てない。
### C2 recurrence再展開削減
現SearchPageAsync:143～151はページごとにSearchAsync全件展開＋fingerprintを実施。安全な同一検索世代内の有界結果保持と再利用を実装可能な範囲で閉鎖。DB変更検出は全mutations/restore/設定/filter/cultureを確実にカバーできる方式（transactional revision等）に限る。証明できないキャッシュは使わず既存正確なfallbackを維持し、具体理由と計測を記録。50,000 work budget、RDATE/EXDATE/EXRULE、削除/移動例外、日付/TZ、日本語substring、stable order、cancel/reader解放を検証。検索結果を全件保持する場合は上限/寿命/メモリとsnapshot更新契約を明確にする。前回COUNT統合済みなので再実装不要。
### C3 I-025：月表示の操作性
MonthEventLayerのDrawingContext軽量描画と既存マウス操作を維持し、予定単位のキーボードフォーカス/選択/開く操作、AutomationPeer（名前/日時/選択/操作）を本番へ実装。月セル/複数日segmentで同一予定を適切に扱い、画面外/非表示/再描画・選択変化のpeer管理、キーボード移動とフォーカス視認性を確認。既存性能を悪化させる全面ItemsControl化は不要。WPF cross-build、Coreで可能なナビゲーション/アクセシブル表示モデル試験、Windows test sourceを追加。実Automation Inspect/NVDA/IME/DPIはローカル専用受入へ。I-030 AsyncRelayCommand全生成箇所の例外通知、I-018 DST overlapの候補選択も独立小sliceとして閉じる。
C1/B1を最優先の機能実装とし、B2/C3を独立完結。C2の難易度で他工程を止めない。未完の具体的受入条件を記録。

## 5. D：残る試験・最終Cloud品質
- 復元4境界process kill/marker保全/fresh repository guard、snooze atomic fault3キー、CSV BOM/capは実施済み。試験の不足範囲だけ確認（復元後の独立起動process guard、実SQLite WAL世代の保全、手動回復手順の安全性、通知restore/maintenance/retry故障、shutdown未列挙owner/timeout）。既存試験を不必要に拡大しない。実OS電源断/Windows ACL/実音は別受入。自動回復でmarkerを勝手に削除しない。平文ZIP注意維持、独自暗号/無断の強制暗号化なし。
- 依存版が不変なら公式NuGet 121行/32 unique ID-version match0（2026-12-02T11:52:45Z取得）を再利用。FDD外部runtime/SCD同梱runtime/native評価は実versionに基づき公式情報で確認できる範囲を実施。未知/未確認明記。失敗NuGet CLIを反復しない。Actions tag pinは公式SHA確認時のみ、起動は禁止。
- PowerShell 7.7は過去に公式配布物を一時導入して実行済み、今回は未導入でdotnet publishのみ。次回最終HEADで既存手順のpwsh一時導入を一度試行し、可能ならpublish-release.ps1のmanifest/license/hashまで検証。不可なら試行の具体的結果と代替の範囲を区別。配布scriptの再設計不要。
- ISSUE_REGISTER全件を現版のCloud実装済み/Cloud検証済み/Cloud実装未完/Cloud試験未実施/Windowsのみ/仕様判断必要に分類。安全な保留は理由と利用者手順を明示。任意暗号化・複数アカウント等の追加仕様は無断で強制しない。未完をWindowsのみとすり替えない。Windows受入表を整える（WPF/IME/DPI/複数monitor/keyboard/UIA、IPC/tray/音、DPAPI/ACL、旧client_secret/token移行、更新/復元、実Google別承認）。
- 各slice関連試験、最終Linux Core全suite（427基準）、Release Windows cross-build、Windows tests compile、git diff --check、必要なFDD/SCD最終確認、独立差分レビュー（利用不可なら自己レビュー範囲明記）。実Google/OAuth/実ユーザーDBなし。GitHub Actions起動なし。main変更/PR merge/release/署名なし。生成物commitなし。各commit [skip ci]、可能ならci.skip Push、remote SHA一致確認。
- 最終報告：A1～A4の完了数と残具体path/関数、B/C各実装の合格条件と実際の試験/性能、Dの残Cloud作業とWindows固有受入、全test/build/publish、commit/Push。Cloud側未完が残る限りローカルへ移行しない。次回は具体的な未達だけに集中。