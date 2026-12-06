# Phase 10G–10H — 現行仕様の完成に向けた統合修正・受入指示

## 目的・優先指示
ユーザーはChatGPTの仕様改善提案SP-01～SP-10をすべて不採用とした。新機能追加や仕様拡張を行わず、既存仕様の正確性・データ保全・安定性を確保して完成へ収束させる。本指示は以前の提案（同期状態の新表示、自動バックアップ、検索拡張、ToDo拡張、追加ツールバー改善、繰り返しルール新規作成、複数Undo、ローカル専用カレンダー、同期センター新機能、テンプレート等）を実装する許可ではない。既にユーザーが依頼したPhase 10Fの1段ツールバーと編集画面の時間左・アラーム右配置は維持する。低解像度利用は予定されていないため、960 DIP厳密証明・全DPIマトリクス・専用寸法自動検査は必須受入外。通常環境での操作不能や既存機能の回帰は修正対象。
- repository tksapec/FavGCalSchedulerClone、renewal/develop。ChatGPTレビュー基準 ff4b7f7aac2fb58b1d3ea904f496a5309f09afa1。COMMON.md、AGENTS.md等、PHASE-10G-LAYOUT-AND-TEST-STABILITY-CLOSURE.md の更新版（指示書commit e981689601498392ad5928b506bf4cc91e8d6c13）、Phase 10B～10Fの関連指示、docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、各台帳を確認。本統合指示を優先する。
- Phase 10Gを既に開始/完了している場合、現worktree、remote、HEAD、差分、検証記録を確認し、その成果を保全・再利用する。旧基準へreset/checkoutし直さない。未コミットのユーザー変更を削除・上書き・混入しない。remoteの進行があれば確認し、指示範囲と衝突する場合だけ報告。Phase 10G未着手なら本指示で10G～10Hを連続実行する。
- GPT-6 Luna Low（軽）を原則、必要時のみMedium、サブエージェントも同制限。別/上位モデルはユーザー明示許可時のみ。Superpowersの実体を確認し、systematic-debugging、TDD、requesting/receiving-code-review、verification-before-completion等を適用する。使用できない手順/実効モデルは未確認として報告。全体監査を繰り返さず、変更経路と以下の具体的指摘に集中する。
- 現在のWindowsアカウント、既存worktreeとSDK 10.0.404を使用。別VM/account/Sandbox不要。合成fixture・acceptance mode・fake APIのみ。通常版/実ユーザーDB/設定/認証情報/実Google API/OAuthに触れない。GUIはユーザーが今回明示許可した受入版のみ操作。テストprocessをexe path・引数・instance ID・開始時刻で確認し、通常版を起動・操作・停止しない。Computer Useの停止を尊重し、画面取得不能なら非GUI作業を続ける。OS設定変更なし。
- renewal/developへの非force commit/pushのみ、全commit [skip ci]、push前workflow条件確認。main/候補/指示書branch変更、Actions、PR/merge、公開/署名/release、破壊的reset/clean、無断依存/TFM/schema変更、実運用移行禁止。生TRX、実データ、秘密、生成物はcommitしない。H0～H4を一括で実施し、独立した作業ごとにユーザー確認を要求しない。

## H0 — Phase 10G残件・作業の統合
- 更新版Phase 10G G0～G4に従い、Release全suiteの2失敗（prefetch再開5秒timeout、祝日Shift-JIS更新false）、SQLite lease cleanup、最終drain差分reviewを調査・解消。CR-04/06と重なるため同一作業として処理し重複しない。既に修正・検証済みなら同一blob/実行結果を確認して再利用。
- GUI 960 DIPの旧Highと寸法自動検査不足Lowはユーザーの対象範囲変更による非阻害として記録。通常使用環境の表示と操作性は確認。現行UIを維持し、SP-05の同期等を広幅で直接表示する追加仕様を実装しない。既存操作への到達不能が再現された場合のみ最小修正。
- 未確認項目と実行済み証拠を区別し、単独再実行passをfull suite passとしない。

## H1 — CR-01～03: 同期・カレンダー移動・Undo（優先）
以下はChatGPTの静的レビューで得た候補。実際の現行コード、caller、既存test、intent状態遷移、同期・Undoの契約を照合し、合成データで再現または反証する。事実を確認する前に修正しない。既存の安全側保留を緩めない。
1. CR-01 同期前の新規予定のカレンダー変更。MainViewModel.EventEditing.cs SaveEventWithCalendarMoveAsync、MainViewModel.BulkUndo.cs PrepareCalendarMoveWrites、CalendarRepositoryAtomicWriter.cs 105～137行付近。GoogleEventIdなしの移動で新しいintentを追加する一方、同local IDに既存のactive intentがあると重複拒否。通常の新規作成→未同期状態で移動→同期が成立するか再現。既存のPendingBinding、Ready、InFlight、OutcomeUnknown、Confirmedを区別。未送信が確実なintentの変更・再生成はatomic/CAS/既存identity規則を維持し、送信結果不明は安全保留。単純に既存intentを削除・重複許容しない。通常予定/ToDo、同calendar再保存、同期前移動を複数回、移動直後Undo、再同期・再起動、source/target API操作数・重複なしを確認。
2. CR-02 繰り返し個別発生のカレンダー移動。MainViewModel.Recurrence.cs SaveSingleOccurrenceAsync 115～152行、PrepareCalendarMoveWrites。生成occurrenceは移動先でも元masterに紐付く可能性、同期済み例外はstandalone変換より前のIsRecurrenceException判定でcreate intentが作られない可能性、未同期例外も考慮。生成/既存例外/同期済み/未同期、同calendar変更、別calendarへの「この予定のみ」、Undo前後、元発生の抑止と移動先の一意な予定を、実際のrecurrence expansionと合成fake syncで検証。series全体移動の10D/E修正を壊さない。既存仕様で許されない操作は適切に副作用前拒否するか、既存契約を満たす最小修正を選択。任意recurrence作成や仕様拡張禁止。local saveのatomic性、remote partial failure、ETag/404/412、stable ID、OutcomeUnknown、再試行を確認。
3. CR-03 複数回のカレンダー移動後のUndo/削除。CalendarRepositoryAtomicWriter.cs 147～185行のhardDelete経路が全intent履歴を取得し2件以上で保留する条件、MainViewModel.BulkUndo.csのUndo経路、Confirmed履歴とactive intentの区別を確認。同期済みA→B→C、各段階のsync、Undo/削除、Aへ戻す場合、同じremote ID/別calendar、履歴ありの未送信/結果不明/確定状態で再現または反証。履歴が複数あるという理由だけで安全な操作を拒否する不整合がある場合は、履歴保存・重複防止・未確定操作保留・atomic/CASを保った最小修正。Undoを複数段階に拡張しない。確定履歴の一括削除や安全gate弱体化は禁止。
- 各指摘に現象、再現手順、根本原因、修正または反証、回帰テスト、残存制約を記録。テストではAPI resource数だけでなくローカル/remoteの論理的な予定一覧・内容・日時・削除状態・同期intent・ETag・dirty・Undoの結果を確認。既存テストの期待値を安易に変更しない。新たに確認した重大なデータ消失/重複/誤同期のみ関連範囲で対応する。

## H2 — CR-04～06: 祝日・通知テスト・テスト寿命
- CR-04はG1と統合。JapaneseHolidayService.UpdateFromOfficialSourceAsyncでFile.Move・_holidays更新後にHolidaysChanged.Invokeが同一try内、subscriber例外でfalseになり得る。MainViewModelのstatic event購読、RefreshHolidayShells、dispatcher、購読解除・寿命、並列fixtureのstatic状態を確認。合成logger/fake HTTPで実例外を取得、ファイル保存結果と通知/表示結果の不整合を再現/反証。実公式サイト通信不要。現行仕様内の最小修正、正確な結果報告、他購読者への影響、例外隠蔽防止。必要な回帰を追加。
- CR-05 MainViewModel.Reminder.cs CreateTwoMinuteReminderTestEventAsync: 通知確認用予定がSaveEventAsyncでIsDirty=trueの通常DB行として保存され、stable create intentが見当たらない。現行README、画面案内、設計/testに基づき、通知テスト予定が現行仕様として通常予定で同期されるべきか、通知確認専用かを先に確認する。既存仕様に沿って保存/同期intent/通知/Undo/削除を整合させる。ローカル専用カレンダー、専用通知機能、自動消去機能等の新仕様は追加しない。意図が明確でなく設計判断が必要なら候補と影響を記録して保留、他作業を進める。ユーザーデータやGoogle APIを使った試験は禁止。
- CR-06 G1と統合。過去繰返し発生したViewModel背景処理・SQLite lease cleanup、static event寿命、失敗時もfinally/IAsyncLifetimeで停止・drainが保証されるかを確認。今回の関連fixtureで共通化が有効なら小さな既存test helperを使用/追加し、無関係な全test再構築はしない。pending barrierを解放してからdrain、DB/temporary root破棄、例外時のcleanupを確認。全体parallel無効化、単純timeout延長、skip、失敗隠蔽禁止。
- CR-01～06はあくまで候補として着手し、再現できないものを修正済みと報告しない。既存契約上の意図的保留である場合は、その根拠を示す。新しい仕様の採否はユーザー判断が必要であり、今回自律決定しない。

## H3 — 一括最終検証・受入
- H0～H2の対象testを先に実行、独立diff reviewで修正前の問題経路と修正後の回帰を照合。必要な修正・再review後に最終コード/fixtureでWindows App Debug/Release全suite、Core Debug/Release全suite、Release solution build。Phase 10F基準App1039/Core555、増減理由、pass/fail/skip、exit code、TRXをproject/構成別に記録。G1の2失敗は対象複数回と通常parallelの全suiteで確認。既に最終同一blobで実施済みの同じ検証は再利用。NU1510既知警告は記録し、無断依存変更なし。
- 製品コード/配布に影響する変更がある場合は最終成果でFDD/SCDを生成、manifest/checksum全件、license metadata fixture、runtime、実データ/秘密混入なし確認。test/docのみなら同一product blobの配布証拠再利用。アプリLICENSE未宣言・公開判断未了を保持。実GUIは合成acceptance modeのみ、前回済項目は再利用し、通常使用幅で既存1段toolbarと編集画面左右配置を確認。残GUI（移動/Undo/削除、繰り返し、通知、tray/IPC、入出力、FDD/SCD起動/終了等）は許可・操作可能範囲で続行。新規root起動を同一DB再起動合格としない。低解像度/DIP証明のみで延期しない。不安定なComputer Useで時間を浪費せず、未実施の重要手動操作を一括提示。実OAuth/Google/通常版は別承認。
- 今回の変更に関するHigh/Medium指摘、テスト失敗、実使用上の問題を優先。独立review対象、証拠、修正後の再review範囲を明確にする。全ファイル再監査や新しい改善提案を次工程へ無制限に追加しない。

## H4 — 成果の保全・完了判定
- docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.mdに統合結果を追記（必要ならCR別の簡潔な判定表を別ファイル）。PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、INDEPENDENT_REVIEW_COVERAGE.csv、TEST_CLASSIFICATION.csvを今回関連範囲で整合。旧履歴維持。CR-01～06別に再現/反証/修正/保留、G1失敗原因、独立review、最終テスト、製品SHA/文書SHA/配布元SHA、実GUI未実施、旧960 DIP対象外、SP-01～10不採用を明示。確認していないものは合格としない。
- 内部の適切な単位でcommit [skip ci]、renewal/developのみ非force push。remote一致、main/候補/指示書不変、Actions push履歴、worktree clean確認。作業全体を連続し、真の安全上の停止条件/利用制約がある場合のみ該当範囲を保留し他作業を進める。最終判定と残りの必要なユーザー操作を短く一括報告。ChatGPTの最終レビュー待ちで停止し、実運用/実OAuth/既存データ移行/main反映/公開は行わない。
