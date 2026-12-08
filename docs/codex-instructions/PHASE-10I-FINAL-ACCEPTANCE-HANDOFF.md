# Phase 10I — 現行仕様の最終受入・手動確認への引継ぎ

## 目的と制約
- 対象: tksapec/FavGCalSchedulerClone、renewal/develop @ 49ef049ceff18fb0397c82efbacdda050d4d68d4。Phase 10G～10Hの成果を引き継ぐ。COMMON.md、AGENTS.md、PHASE-10G-10H-CURRENT-SPECIFICATION-CLOSURE.md、PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.mdを確認。現worktree/remote/差分を確認し、既存変更を保全する。
- SP-01～SP-10はすべて不採用。現行仕様を維持し、新機能・追加UI改善・全体再監査・低解像度の網羅検証を行わない。今回の目的は残る具体的な検証ギャップと手動受入の引継ぎだけ。960 DIPの厳密証明は必須外。
- GPT-6 Luna Low（軽）原則、必要時のみMedium、subagent同制限。他/上位モデルはユーザー明示許可時のみ。Superpowersの実体を確認し、必要なsystematic-debugging、TDD、独立差分review、verification-before-completionを適用。実効モデル/スキル確認不能は明記。
- 現在のWindowsアカウント、既存worktreeとSDK 10.0.404を使用。別account/VM/Sandbox不要。実ユーザーDB/通常設定/通常版process/実OAuth/client JSON/token/実Google APIに触れない。合成fixture/fake APIのみ。今回はComputer Useによる再試行を必須としない。GUI操作は別途ユーザーの明示許可がある場合だけ。停止や操作失敗を別ツールで迂回しない。残存テストprocessはPIDだけでなくexe path/引数/instance ID/start timeを照合し、通常版・不明processに触れない。ユーザーによる受入版の操作に引き継ぐ。
- renewal/developのみ非force commit/push [skip ci]、Actions/main/候補/指示書変更、PR/merge、実運用、公開/署名/release、無断依存/TFM/schema変更、破壊的reset/clean禁止。実データ/secret/生TRX/生成物はcommitしない。

## I1 — CR-02の限定補足検証
- 10G～10Hで追加された CalendarMoveUndoRegressionTests.GeneratedOccurrence_MovedToAnotherCalendar_IsExcludedAtSourceAndCreatedStandalone と ExistingOccurrenceMovedAcrossCalendars_ExcludesSourceAndUndoRestores は主にローカル移動後・同期前のUndoを確認している。既存の別テストで同一経路が十分に検証済みならその証拠を提示し再利用。未カバーなら、既存CalendarMoveApi等の合成fake APIで「この予定のみ」の別calendar移動→同期→Undo→再同期を対象に限定して検証する。
- 生成occurrence、および既にGoogle IDを持つ変更済み例外を対象とする。source masterのEXDATE、source例外の削除/復元、destination standaloneの作成/削除、実際のrecurrence expansionで移動前・移動後・Undo後の予定内容/日時/件数を照合。Google側でsource occurrenceの削除後に旧IDが404/cancelledになる場合など、fakeの意味を明示。現在のUndoLastChangeAsyncでmasterのcalendar自体が変わらない場合はseries move専用再構築経路に入らないこと、PushRecurrenceExceptionAsyncで旧remote IDを使用する経路も確認。これは未実証の検証ギャップであって既知不具合とは断定しない。実APIへの接続は禁止。
- 安全側保留、ETag、stable intent、同期結果不明、既存の削除状態を維持。再現した既存機能の欠陥のみ最小修正、回帰、独立差分レビュー。仕様判断が必要なら保留して根拠を記録。試験目的で安全gateや期待値を弱めない。広範な新しい監査項目や機能を追加しない。

## I2 — 配布候補・手動GUI受入の引継ぎ
- 10G～10Hの Windows App Debug/Release各1047、Core Debug/Release各555、fail/skip0、prefetch3回成功、Release build、FDD/SCD manifest/checksum、独立レビュー2回（Critical/High/Mediumなし）の既存証拠を同一製品/テストblobで再利用する。変更がなければ全suite・ビルド・配布生成を繰り返さない。I1で追加テスト/修正した場合は対象回帰と必要な全suite、Release build、製品変更時のみFDD/SCD再生成・checksum/license確認。既知NU1510 1件、アプリLICENSE未宣言は記録維持。
- 既存成果物の実在とmanifest/checksum、製品SHAとの対応を確認。10G成果の報告先は %USERPROFILE%\\.codex\\toolchains\\phase10g-artifacts\\fdd と scd の FavGCalSchedulerClone.App.exe。新成果を生成した場合は最終候補の正確なパスを報告。
- ユーザーが現在のWindowsアカウントで実行できる安全な受入版起動手順を用意する。新規GUIDに対応する新規temp root/acceptance-idを用い、通常版・通常AppDataへのfallbackがないことを明示。FDDとSCDは別の新規root。実認証JSONを指定しない。実Google APIに達する操作は行わない。すでに起動済みの合成版は同一コード/安全性が確認できる場合だけ使用可能。旧root再利用禁止仕様を守る。ユーザーに既存通常版の終了やOS設定変更を求めない。
- 手動チェックリストは通常使用環境で必要な操作をまとめ、過去10E/Fの済項目は証拠を再利用しつつ最終版変更の影響を優先。FDD起動、月週日・上部1段表示、予定編集で時間左/アラーム右、合成予定/ToDoの作成・編集・検索・移動・Undo・削除、繰り返し例外操作、通知/スヌーズ、トレイ・終了、合成import/export、SCD起動・終了。再起動/IPCで既存root不可の制約があれば未実施と明記。実同期/実データ移行は別承認。チェック項目は利用者が操作できる形で簡潔にまとめる。確認済みでないものは合格扱いしない。

## I3 — 完了報告
- PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.mdと必要な台帳を関連範囲だけ更新。I1の実証/反証/未実施、最終SHA、実際の検証結果、配布候補、残GUI/実OAuth、LICENSE未宣言を記録。Phase全体の最終GUI受入とコード/自動検証の合格を区別。
- 必要な変更のみrenewal/developへcommit/push [skip ci]、remote一致、他branch不変、Actions履歴、worktree状態を確認。既存成果が十分でコード変更なしの場合も根拠を報告し、不要な変更を作らない。ユーザーに手動確認手順と残項目を一括提示し、ChatGPTレビュー待ちで停止。通常版起動、実運用移行、実OAuth、main反映、公開は別承認。
