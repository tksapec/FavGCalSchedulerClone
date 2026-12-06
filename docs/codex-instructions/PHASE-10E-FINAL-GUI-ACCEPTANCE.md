# Phase 10E — 最終GUI受入・残存証跡の収束（現在のWindowsアカウント）

## 対象・承認境界
- repository tksapec/FavGCalSchedulerClone、renewal/develop @ abb4ef256cbed8d18a37d6fdd9ae9a915acdf6df。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 b8a56a02505efeaa06d9dd1b16f841e073eff803、指示書branchは参照専用。COMMON.md、AGENTS.md等、Phase 10B～10D指示、PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.md、各台帳を読む。現在のWindowsアカウントと既存SDK/worktreeを継続。別account/VM/Sandboxの作成不要。
- 本指示書の登録だけではComputer Use再開の承認ではない。前回物理Escapeで停止されたため、ユーザーが新しい作業指示で受入モードのGUI操作を明示許可した場合に限り、合成データのテスト版だけのGUI操作を実施できる。再停止要求があれば直ちに従い、別手段で迂回しない。許可がなければ非GUI作業とユーザー向け手動チェックリストのみ。
- 実Google Calendar/API/OAuth、ユーザーが配置した実client JSON、実token/DB/予定/設定、通常版ウィンドウへの入力・起動・終了は引き続き禁止。実OAuthはread-onlyでも別承認。実運用移行なし。通常版の変更や停止を必須としない。合成fixtureのみ。DPI/IME/high contrast等のOS設定変更は勝手に行わない。
- GPT-6 Luna・低（軽）原則、必要時のみ中。サブエージェントも同制限・最新ユーザー許可に従う。上位/別モデルは明示許可時のみ。Superpowersの実体を確認してsystematic-debugging、TDD、requesting/receiving-code-review、verification-before-completion等を適用。実効モデル確認不能は明記。
- 10D実績: Windows Debug/Release各1037、Core各555、fail/skip0、Release build 0 errors/NU1510 ProtectedData 1 warning、FDD/SCD生成/全hash検証。独立差分review High/Mediumなしとの報告。不要な全監査・全suite再実行・配布再生成はしない。同一コードの実績を再利用し、今回の修正に応じ再検証。未実施は合格としない。
- git status/diff/remoteを確認、既存変更保全。renewal/developへの非force pushのみ、全commit [skip ci]。Actions、main/候補/指示書変更、PR/merge、公開/署名/release、無断依存/TFM/schema変更、破壊的reset/clean禁止。実データや資格情報、生成物、TRX生データをcommitしない。

## E0 — 短い事前確認・既存成果の利用
- 現在のSDK 10.0.404、pwsh、Windows Desktop runtime、remote HEAD、10D成果物の正確なパス/manifest/hashを確認。報告書記載の phase10d-artifacts/fdd と scd の FavGCalSchedulerClone.App.exe を確認し、10D実績と同一の成果物を優先。通常版/不明processに触れず、テスト版だけをPID、exe path、引数、instance IDで特定。
- 受入起動は明示の --acceptance-root と --acceptance-id、ユーザーtemp直下の新規ID結合root。通常AppData/IPCに到達しないこと、root初期化とDIの順、テスト版識別、実tokenなし、実Google接続なしを起動前に確認。read-only wrapperは実read/認証を委譲するので、単にscope制限だけでofflineとみなさない。GUI操作は合成fixtureとfake/既存安全gateに限る。実APIに達する操作は拒否/未実施とする。既存OAuthファイルを選択しない。
- 受入モードは既存root拒否のため同じDBでの再起動/同ID二重起動をそのまま実施できない。新規root起動を再起動成功とみなさない。既存harnessで同等の動作を実証できるか確認。必要な場合のみ、所有証拠付きのテスト専用root再開と同IDの安全なIPCを許す最小修正を検討、通常mode互換・root/alias/reparse/fallback拒否・実ネット非接触を回帰確認。任意既存rootを許可しない。追加実装が過大なら当該GUI項目未実施と記録し他を続行。
- D1でDBのLoadSeriesEventsAsyncにcalendar条件を追加済みだが、ResolveSeriesMasterAsyncのメモリ内remote master検索にもcalendar境界が適用されているか確認。必要なら同一remote ID/異なるcalendarの合成回帰を一件追加し最小修正。既に安全な経路と反証できるなら変更不要。新たな広範囲機能追加や監査を行わない。
- 事前の安全性/重大な機能問題がある場合、その操作のみ停止し安全な他項目を進める。実際に製品修正した場合、対象回帰、独立差分review、必要なCore/Windows suiteとRelease build、FDD/SCD再発行・hash/license検証を実施。変更なしなら10D証跡を再利用。

## E1 — 最終GUI受入（ユーザー明示許可時のみ）
- 最終候補FDDを合成acceptance modeで起動。画面が表示されたこと、初期化完了、実際のwindow/PID、保存先を確認。エラー時は原因を特定。通常版に入力を送らない。画面操作は許可されたテスト版のみ。FDD/SCD各起動・初期化・終了は別々に確認。
- 優先順位: (1) 起動/終了/設定/表示、(2) 合成予定とToDo新規・編集・削除・複製・移動・Undo、(3) 月/週/日等対応view・日付ナビゲーション・検索ページ（201件超、query変更、取消）・drag、(4) 繰り返し/例外/削除済み発生/カレンダー移動・Undo/部分表示警告、(5) 通知popup/音/snooze・tray・shutdown・二重起動/IPC・再起動、(6) CSV/ICS/旧FavScheduleの合成preview/import/export/取消・失敗時案内・保存済みwarning、(7) keyboard/UIA/画面幅/日本語IME/アクセシビリティ。WINDOWS_ACCEPTANCE.mdの残項目と照合し実際の操作/期待/結果を記録。合成APIがGUIにつながらない場合、実Googleに切り替えず当該sync UIを未実施。独立した合成service testとの区別を維持。
- DPI/複数monitor/high contrast/通知等は現在のPC設定で確認できる範囲を優先。必要な設定変更やユーザー操作だけを最後に一括提示。設定を無断変更しない。合成fixtureのみのscreen capture、実データ/個人情報の写り込み禁止。実DB/本番tokenに触れない。
- W2のWindows復元/ACL/DPAPI/IPCなど、10Dまでの実行済み証拠を照合。別ユーザーDPAPI拒否は同一アカウント条件のため未実施。未確認の合成非GUI項目で実行可能なもののみ補完。実資格情報が必要とは決めつけない。
- 不具合発見時は再現→最小修正→独立review→対象/全回帰（影響に応じて）→必要な配布再発行→関連GUI再検証。大量の新機能/外観再設計禁止。既知NU1510とアプリLICENSE未宣言は記録済み。依存削除/公開権利判断を無断実施しない。I-044/I-052は既存の非阻害候補として保持。

## E2 — 台帳修復・結果整理・引継ぎ判断
- D3で取り残された台帳の実整合を必ず完了する。10D時点で独立台帳のAppPaths.csは旧blob 417464... の「変更なし」、AcceptanceReadOnlyGoogleCalendarClient.csとPHASE_10C_FAILURE_DISPOSITION.csvは行なし。git ls-files/ls-treeと監査/独立台帳を突合し10B～10Eの変更/追加パスを現在blob・実review範囲・reviewer・証拠に更新。実証済み同一blobの再読は不要。未確認/部分/明示除外の区別、台帳自身の自己参照除外を維持。必要な限定独立reviewのみ。未確認を完了と偽らない。
- PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.mdとWINDOWS_ACCEPTANCE.md、PROJECT_STATUS.md、ISSUE_REGISTER.csv、TEST_CLASSIFICATION.csvを更新。最新判定を先頭に置き、旧W0別profile必須条件・W1未実施は歴史記録と明示。実GUI結果、テスト/配布SHA、実施/合格/不合格/環境制約/未実施、残存リスクを区別。実OAuthと既存ユーザーデータ移行は別承認。アプリ自身のLICENSE未宣言、公開/配布判断未了を保持。
- 重大な機能/データ保全不具合がなければ合成GUI受入の可否を判定。未実施が残る場合は理由・影響・代替証拠を明示し、必要なユーザー操作を短い一括リストにする。実OAuth/Google APIを今回合格条件に含めない。実運用承認とは区別。
- 必要な変更だけをcommit [skip ci]、renewal/developへ非force push、remote SHA/他branch不変/Actions履歴/clean確認。全結果を日本語で報告しChatGPTレビュー待ちで停止。通常版起動、既存DB移行、実OAuth、main反映、公開は別承認。
