# Phase 5C継続・6A～6B：通知・常駐・起動終了の刷新
COMMON.md、PHASE-4C-5B-CLOSURE-5C.mdを参照。本書優先。Cloudで実装・静的監査・合成動作試験・性能測定・クロスビルド・配布構成確認が可能な作業をすべて完了してからローカルCodexへ引継ぐ。Windows固有実行は別ゲート。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。確認不能なモデルは断定しない。途中確認不要。
## 1. 基準と優先順位
renewal/develop開始SHA c4b02852fb1304389dd8cb9b5d4139b3a6bffc0d、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時remote/作業ツリー/AGENTS.md確認、指示branch参照専用。前回326 Core.Tests成功、Release cross-build警告/エラー0。監査282件中29完了/110部分/143未調査。
前回のUI paging（200件、全件materialize）、OutcomeUnknown限定の承認再照合、wrap toolbar/右pane/編集UIを再利用。今回はA=ライフサイクル安全性、B=通知刷新、C=検索・同期・UI残課題の限定修正、D=監査を独立sliceで連続実施。既存LIFECYCLE_REMINDER_AUDIT.mdを再利用。文書のみや未接続基盤で終えず、実動作改善を優先。A/Bを最優先し、C/Dは実施可能範囲で並行。未完項目で全工程を停止しない。

## 2. A: Phase 6A 起動終了・常駐の安全化（I-022/023/030）
実コード開始SHAの確認点：App.xaml.cs:28～57で初期化taskをfire-and-forget、60～93 OnExitでDIを同期dispose、223～248 ExitFromTrayはDB maintenanceだけ拒否し即Shutdown。ApplicationStartupService.cs:126～162はtimer Stop/Disposeとasync void Tick、ReminderNotificationService.cs:88～100 Stopはfire-and-forget診断保存、608～619 Disposeはtimer/gate破棄。最新実装を再確認し、以下を修正する。
- 起動・稼働・保守・停止・停止済みを明確にしたWPF非依存lifecycle/operation coordinatorを本番へ接続。新規操作受付停止→timer/event producer停止→実行中startup/auto/manual sync/reminder/search/refresh/settings persistence等を適切にcancel/drain→必要な永続化flush→DI/通知音/トレイ/IPC解放→終了。全taskの実際の所有者と終了契約を確認。HTTP送信結果不明は既存intent復旧で保全、強制的にcleanにしない。DB transaction/restoreの中断可能境界を明確にし、途中のDB置換を破壊しない。
- WPF dispatcherを同期Wait/GetResultで塞いでawait完了を待たない。通常のtray終了はasync経路でdrainしてからShutdown。OnExitは残る同期安全な後処理、OS session ending/強制終了の制限を別扱い。timeout時は終了強制と安全終了を混同せず、利用者に状況/選択肢を示す。無制限の待機や勝手なデータ破棄禁止。終了中の再起動/再入/二重Dispose/Timer callback/gate Release raceをテスト。
- ReminderNotificationServiceをStopAsync/DisposeAsync等の明確な契約に改め、timerのfire-and-forget taskを追跡し、重複tickが無制限にqueueされないようにする。maintenance pause/drain/resumeと整合。startup Stop中にtimerが再開しない。sound notifierの資源/イベント購読/キャンセルを確認し、UI thread必要資源を適切なdispatcherで解放。
- ApplicationStartupServiceのstartup taskとauto sync taskを追跡し、初期化失敗を単なる準備完了表示にしない。失敗した段階と再試行/終了の操作を実装。再試行でDI/timer/tray/購読が二重生成されない。AsyncRelayCommand等の例外が利用者へ見えず消える箇所を修正。ユーザー向け要約とログのPIIを区別。
- 多重起動時に既存windowを復元/前面化する安全なローカルIPC（named pipe等）を設計し、可能なら本番接続。ユーザー/session scope、アクセス制御、固定のactivate要求のみ、bounded message/timeout、起動途中・終了中・mutex abandoned・IPC失敗時fallback。任意コマンド/外部接続/認証情報送信禁止。Windowsのforeground activation制約で必ず前面化できるとは保証しない。純protocol/lifecycle test、Windows adapter compile。二重起動した側からDBを初期化しない。
- 合成テスト：in-flight sync/reminder/startup/search中のstop、callback取消、同時stop/Dispose、startup failure/retry、maintenance中終了、shutdown timeout、二重起動protocol。TaskCompletionSource/barrierで競合を決定的に再現し、実time sleepへの依存を避ける。Appが実際に利用する純coordinatorで検証。
A独立commit。Windows実行を先送りすることとCloud実装の未完を区別。

## 3. B: Phase 6B 通知機能刷新（I-024/029）
既存ReminderNotificationService、ReminderNotification/IReminderNotifier、ReminderDeliveryDurabilityRegressionTests等を確認。現行仕様をまずテストで固定：通常予定の通知設定、開始後の抑止と0分grace、終日9時、未完了ToDo期限日08:15、完了ToDo抑止、snooze、fired 60日/履歴50件、Google通知設定とlocal通知の独立。既存意味を勝手に変更しない。
- 時刻依存判定をTimeProvider等の注入可能なclockとWPF非依存のdecision serviceへ抽出し、本番から使用。Core/Application/Infrastructureの境界を保ち、実SQLite+fake notifier/clockで動作検証。既存通知key/設定/履歴互換。時刻・TZ・DST・終日・繰返し例外・期限・スリープ相当の時間飛び・時計逆行・同時編集/削除/完了・snooze・手動確認を境界試験。判断の由来/通知対象外理由を表示可能にする。
- 重要：現在はdispatch成功→SaveFiredStateAsyncの順（ReminderNotificationService.cs:445～472）。DB失敗/プロセス終了の間に重複通知の余地。外部popup表示とSQLiteは原子的にできずexactly-onceを保証しない。永続notification attempt/occurrence identity/stateの方式を比較し、最低限送信前claimと結果不明を区別する安全な実装を追加。非破壊migration、既存fired/snooze/history移行、同時claim、成功/明確失敗/結果不明、再起動、DB確定失敗、復元、履歴保存失敗、期限切れ、retryをテスト。結果不明の自動重複配送と無言の通知消失を避け、利用者が確認・必要時明示再通知できる導線。過剰な通知を有限retry/backoffで防止。snoozeによる意図的な再通知を重複と誤認しない。
- 通知センターに稼働状態、次回確認、未確認/失敗/通知済み、対象時刻、再通知・snooze等の操作を明示し、既存UI/履歴との互換を維持。既存のWPF右下popupをOS toastと混同しない。README/設定の通知方式の誤記を修正。実OS通知導入は依存・登録・Windows runtime検証が必要な場合は別候補とし、今回無理に新依存を入れない。音声有無・失敗・fallback・複数通知の扱い、画面のaccessibilityを改善。Windowsの複数monitor/DPI/音声/実通知表示は受入リストへ。
- スリープ復帰相当の時間変更で再評価。既存の開始後通知抑止を既定として維持し、取りこぼし対策が必要なら明示選択/履歴確認などを設計。通知発生時刻を無断変更しない。restore/maintenanceと通知stateの整合、通知本文/個人情報の不要ログを防ぐ。全通知状態を無言でリセットしない。
B独立commit。純判定だけでなく本番service/durable dispatchに接続、正常通知→再評価で重複なしと障害注入結果をCloudで確認。範囲外を明示。

## 4. C: 既存検索・同期・UIの限定残課題
A/Bに時間を確保した上で以下を進める。以前の全調査を繰り返さない。
- 検索: UI pagingは実装済み。EventSearchPagingは全件copyを保持する。真のdata paging/stream chunkを通常予定から段階実装し、安定順序とsnapshot/continuation、既存CurrentCultureIgnoreCase、recurrence/例外、全結果/選択/一括操作範囲を維持。全件materializeが残る場合は明記。quick searchのpagingと世代管理、途中cancel/reader解放、DB restoreとの競合も確認。既存100k benchmarkに初回page/全結果/日本語・recurrence密度を追加し、実測なしの改善主張禁止。FTSは互換性未確認なら採用しない。
- 同期: 現PreviewCreateReconciliationAsync(962付近)の例外経路がSingleOrDefaultで複数operation時に再例外となり得る点を再現・修正。OutcomeUnknown限定のread-only preview/承認/CASを維持し、既存Google ID/重複mappingと最新bindingを確定transactionでも検証。Heldでmarker一致だがremote field相違、restore/orphan/move等の安全な明示解決を一つずつ拡張。remote変更/ユーザー最新編集を消さず、404を未送信と断定せず、無断別ID再送・削除禁止。孤児をdirty行のみの一覧から見失わない。競合項目のbase/local/remote比較と利用者確認を実装できる範囲で進める。旧policy fallbackを再確認。全split/recurrence/race matrixは未完管理。
- UI: 既存toolbar wrap/右pane/編集scroll/focusを再利用。MonthEventLayerのkeyboard/AutomationPeer、検索/同期/通知の状態表示、システム色/文字コントラスト、狭幅・選択・フォーカス、既存menu/shortcut/IME/dragを確認。少なくとも通知センター/常駐状態の実操作をBへ接続。実画面が未確認であることを明記。
Cは成功した小sliceだけcommit。A/B未達で無関係な安全なCまで停止しない。

## 5. D: 監査・品質・引継ぎ
監査完了29/部分110/未調査143。実読解を優先し、今回は通知/常駐/起動終了と関連testを中心に未調査20ファイル程度の実読、部分調査から完了への昇格も目標（件数のための形式監査禁止）。対象ごとの入力/出力、正常/異常/競合/境界、test根拠、残観点を記録し、可能な修正を行う。基準282パス維持、追加/変更版はDELTA。監査で見つけた高優先度問題を台帳と次回再開点へ。PROJECT_STATUSの最新冒頭を326件以降の実績に整合、過去記録は履歴。I-022/023/024/029/030、I-002/004/009等を更新。既存資料を再生成しない。
各slice関連試験、最終Linux Core全suite（326件基準）、Release solution cross-build、git diff --check、migration/backup/rollback、Windows test compile、依存方向/資源解放レビュー。Windows runtime、実Google API/OAuth、実ユーザーDB、Actionsは禁止。main変更/PR merge/release禁止。A/B/C独立commit [skip ci]、可能ならci.skip付きPush、remote SHA一致確認。実行制約時は完成sliceを保存し未完の具体的関数/試験を記録。
報告：A/B/C/D完了可否、終了処理と競合検証、通知判定/永続化/復旧/設定UI、同期・検索・UIの残課題、テスト件数/失敗/skip、ビルド、監査増分、Cloud未完/Windows専用項目、commit/Push。次工程はPhase6残件とPhase7セキュリティ/データ保護/配布の刷新。Cloud作業が残る限りローカルへ引継がない。