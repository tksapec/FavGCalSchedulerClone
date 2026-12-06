# Phase 10G — UI寸法検証・Windowsテスト安定化・受入収束

## 対象・作業境界
- tksapec/FavGCalSchedulerClone、renewal/develop @ ff4b7f7aac2fb58b1d3ea904f496a5309f09afa1。Phase 10Fの8変更ファイルを起点とする。COMMON.md、AGENTS.md、Phase 10B/10E/10F指示、PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、関連台帳を確認。指示書branch参照のみ。現在のWindowsアカウント、既存worktree、SDK 10.0.404を利用。VM/別account/Sandbox不要。
- GPT-6 Luna Low原則、必要時のみMedium。他/上位モデルはユーザー明示許可時のみ、subagent同制限。Superpowers実体を確認しsystematic-debugging/TDD/独立review/verification-before-completionを適用、確認不能を明記。
- 目的はReleaseの2失敗とfixture終了待ちreviewの解消、通常使用環境でのUI確認。ユーザーは低解像度では使用しないと明示した。Phase10Fの960 DIP表示証拠を独立した必須受入条件とする方針は撤回する。低解像度・極小ウィンドウ・全DPI条件の網羅試験や寸法専用自動GUI検査を完了条件にしない。未検証を合格とせず、旧High/Lowはユーザーの対象範囲変更による再評価・非阻害扱いとする。解像度とウィンドウ幅は別であり、通常の使用環境でウィンドウを適度に狭めてもカレンダー上部が2段にならないという元の要望は維持。編集画面右側アラーム、1段操作バーを維持し、実用上の文字切れ/操作不能は修正する。UIの再設計や全コード再監査は不要。具体的な最低解像度はユーザー未指定のため勝手に規定しない。
- 既存通常アプリ、実DB/設定/OAuth/Google APIに触れず、合成acceptance mode/fakeのみ。GUIはユーザー明示許可時のみ。テストprocessをexe path/引数/instance ID/開始時刻等で照合し、通常版へ入力・終了しない。Computer Use停止要求を尊重。OSのDPI等の永続変更禁止。GUI取得不能時は実WPF STA Measure/Arrange等の証拠と実画面未実施を区別し、非GUI作業を先行。無断依存/TFM/schema変更、実運用移行、公開/署名、PR/merge、main/候補/指示書変更、Actions、force push/reset/clean禁止。[skip ci]付きrenewal/develop非force pushのみ。G0〜G4を一括で進める。

## G0 — 既存成果確認・失敗証拠
- git status/HEAD/remote/差分、SDK/Windows runtime、TRXと前回FDD/SCD成果物を確認。Release App 1037/1039 (2失敗、skip0)、対象3/3、追加fixture drain対象1/1、単独失敗再試行各1/1は別々の実績。前回10D/E合格を現在の全suite合格としない。
- 2失敗の正確なstack trace、待機箇所、環境・並列性を調査。安全なログを有効化し、失敗原因を捕捉。合成データだけを使用。時間待機を単純延長したりtestをskip/無効化したり、期待値を弱めて通過させない。

## G1 — 失敗2件とfixture寿命
1. MainViewModelViewModeTests.Navigation_ReturningToCachedMonthResumesInterruptedSnapshotPrefetchWithoutRebuildingWindow: 現行testは手動new MainViewModel、BeforePrefetchCalendarMonth内でreleaseFirstSnapshot.Task.Wait()、5秒WaitAsync、CurrentMonthを往復させる。first/resumedのどちらで失敗したか、cancel/再開・generation・cache状態・dispatcher/worker競合、scheduler負荷を確認。最初のhookを解放して直ちに月を戻す競合や、失敗時block解除/drain漏れも調べる。決定的な同期点で既存契約（wideWindowBuilds=1、prefetchLoads=1、cache充足、旧pipeline非重複）を維持。finallyでblock解放/停止待ち、ViewModel寿命を管理。製品raceが再現した場合のみ最小修正。
2. JapaneseHolidayServiceTests.UpdateFromOfficialSourceAsync_DecodesShiftJisAndWritesTheLocalOverride: fake Shift-JIS HTTP応答、専用GUID temp destination、logger=null。JapaneseHolidayServiceはFile.Move後にstatic _holidays更新とHolidaysChanged.Invokeを同じtry内で行い、例外時false。MainViewModelはstatic eventに購読しRefreshHolidayShellsを実行する。ファイルI/O/encodingと、並列testからのstatic state・未解除購読・別thread/dispatcher上のhandler例外を切り分ける。loggerに合成例外型/発生箇所を収集。これらは原因候補であり未確定。テスト終了時の購読解除、ViewModel寿命、shared state隔離を確認。製品において保存後の通知handler失敗がupdate=falseを返す問題が実証される場合は、永続化の成功と更新通知の失敗を区別する最小修正と回帰。例外握り潰し、祝日処理全体無効化、実公式サイト通信は禁止。並列実行を全体で無効化する安易な解決は避ける。
3. SyncOperationGateTests.RestoreAllCalendarsAsync_ReinitializesWithoutReenteringTheOwner...の最終追加drain 1行を独立review。成功時だけでなくassertion/例外時にもfinallyまたはfixture IAsyncLifetimeで停止待ちが保証されるか確認。同クラスとMainViewModelViewModeTestsの今回関連fixtureに同じ寿命漏れがあればまとめて最小修正。テスト用DB/leaseを使用中に削除しない。
- 各失敗について再現/反証、根本原因、修正、対象複数回実行、関連suiteと通常の全suiteで検証。再現できないものは不確定と記録し、単独passで閉じない。

## G2 — 通常使用環境での表示・操作確認（低解像度検証は必須外）
- Phase10Fで確認した通常1167x714 px、拡大1536x820 px、狭幅947x714 pxの画面証拠を活用し、現PCの通常使用状態と普段想定するウィンドウ幅で確認する。キャプチャpixel幅とDIPを同一視しない。容易に取得できる場合のみ実Window.Width/ActualWidth、DPI scale、toolbar/client content寸法を記録。960/1180/1600 DIP等の固定寸法マトリクス、DPI切替、低解像度環境の再現、専用寸法harness新設は不要。960 DIPの厳密な証拠がないだけで受入を保留しない。画面取得不能時は既存10F証拠と今回未実施を区別する。
- MainWindow.xamlのToolBarTrayによる1段表示を維持し、通常使用幅と適度な縮小時に主要操作/検索欄/overflow入口が操作でき、カレンダーの縦表示を確保する。月/週/日、期間移動、予定/ToDo追加、検索、Ctrl+F/Enter、右pane、同期へのアクセスなど既存機能を維持。低解像度への対応だけを目的とする文字縮小、過剰なoverflow、最小幅変更、追加UI設計をしない。広幅の表示改善も実用上必要な場合だけ。同期実行はfakeのみ、実Google禁止。
- ScheduleEditorDialog.csは標準的な使用幅で時間エリア左、アラーム右の配置を維持し、予定詳細・保存/キャンセルも操作できること。Phase10Fの横並び/縦積み確認を再利用。現行の狭幅fallbackは安全な既存動作として維持し、低解像度専用の追加最適化は不要。日付/時間/DST/終日/複数通知/保存取消の回帰を優先。
- 既存のUI回帰テストを維持する。通常環境で実際に再現する機能不良には必要な回帰を追加するが、寸法自動検査不足のみを理由に新規GUI自動化を実装したり受入を延期したりしない。過去High/Lowの理由・ユーザー変更による対象外/非阻害判定と、確認済み/未確認を台帳に明記。

## G3 — 最終検証とGUI残項目
- 最新コード/fixtureで対象回帰、Windows Release build、App Debug/Release全suiteとCore Debug/Release全suiteを実行。基準App1039、Core555。TRXはproject/構成別ファイルで上書きなし。通常のparallel設定を保つ。失敗した場合は全結果保持して原因を調査し修正後の全suiteを確認。最終成果SHAで件数/失敗/skip/exit codeを記録。既知NU1510 ProtectedData警告は維持し無断依存変更なし。独立reviewはG1/G2の変更・最終fixture差分、High/Medium/Low個別判定を実証し、未確認は未確認。
- 製品コード変更があればFDD/SCDを最終コードで再発行、license fixture/manifest/checksum/runtime/秘密混入なし確認。テスト/資料のみなら10F成果物と製品blob同一性を確認し再利用。FDD/SCDの最終候補起動/正常終了は許可された合成acceptance GUIのみ。既存root再利用は制約があるため新規起動を再起動試験と称さない。
- Phase10E〜Fの済項目を再利用し、GUI許可・安定した画面取得がある範囲で残りの合成操作（移動/Undo/削除、recurrence、通知、tray/IPC、import/export、SCD等）を進める。不安定なComputer Useを繰返して時間を費やさず、未実施項目を短い手動チェックリストにまとめる。実OAuth/Googleは別承認、通常版への切替なし。未実施を合格扱いしない。

## G4 — 結果・台帳・停止
- PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、INDEPENDENT_REVIEW_COVERAGE.csv、TEST_CLASSIFICATION.csvの今回変更/過去未反映パスを実証範囲で更新。旧履歴を維持し最新判定を明示。通常使用環境でのUI確認結果、低解像度検証を必須外としたユーザー判断と過去High/Lowの再評価、失敗2件の原因と証拠、最終drain review、テスト/成果SHA、未実施GUI、LICENSE未宣言と公開権利判断未了を記録。生TRX/実データ/秘密/生成物はcommitしない。
- renewal/developのみ非force commit/push [skip ci]、remote一致/他branch不変/Actions履歴/clean確認。指示書branch変更禁止。対象範囲内のHigh/Mediumと全suite失敗を解消できたか明確に報告。旧960 DIP証拠不足・寸法自動検査不足だけを受入阻害理由にしない。GUI残項目の完了/未完了は別判定。ChatGPTレビュー待ちで停止し、通常版の起動・実運用・実OAuth・main反映・公開は行わない。
