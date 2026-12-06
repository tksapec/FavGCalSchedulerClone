# Phase 10G — UI寸法検証・Windowsテスト安定化・受入収束

## 対象・作業境界
- tksapec/FavGCalSchedulerClone、renewal/develop @ ff4b7f7aac2fb58b1d3ea904f496a5309f09afa1。Phase 10Fの8変更ファイルを起点とする。COMMON.md、AGENTS.md、Phase 10B/10E/10F指示、PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、関連台帳を確認。指示書branch参照のみ。現在のWindowsアカウント、既存worktree、SDK 10.0.404を利用。VM/別account/Sandbox不要。
- GPT-6 Luna Low原則、必要時のみMedium。他/上位モデルはユーザー明示許可時のみ、subagent同制限。Superpowers実体を確認しsystematic-debugging/TDD/独立review/verification-before-completionを適用、確認不能を明記。
- 目的はPhase10Fの未解消High（960 DIP表示証拠）、Low（寸法自動検査不足）、Releaseの2失敗とfixture終了待ちreviewを閉じること。UIの再設計や全コード再監査は不要。ユーザー要望の編集画面右側アラーム、1段操作バーを維持。
- 既存通常アプリ、実DB/設定/OAuth/Google APIに触れず、合成acceptance mode/fakeのみ。GUIはユーザー明示許可時のみ。テストprocessをexe path/引数/instance ID/開始時刻等で照合し、通常版へ入力・終了しない。Computer Use停止要求を尊重。OSのDPI等の永続変更禁止。GUI取得不能時は実WPF STA Measure/Arrange等の証拠と実画面未実施を区別し、非GUI作業を先行。無断依存/TFM/schema変更、実運用移行、公開/署名、PR/merge、main/候補/指示書変更、Actions、force push/reset/clean禁止。[skip ci]付きrenewal/develop非force pushのみ。G0〜G4を一括で進める。

## G0 — 既存成果確認・失敗証拠
- git status/HEAD/remote/差分、SDK/Windows runtime、TRXと前回FDD/SCD成果物を確認。Release App 1037/1039 (2失敗、skip0)、対象3/3、追加fixture drain対象1/1、単独失敗再試行各1/1は別々の実績。前回10D/E合格を現在の全suite合格としない。
- 2失敗の正確なstack trace、待機箇所、環境・並列性を調査。安全なログを有効化し、失敗原因を捕捉。合成データだけを使用。時間待機を単純延長したりtestをskip/無効化したり、期待値を弱めて通過させない。

## G1 — 失敗2件とfixture寿命
1. MainViewModelViewModeTests.Navigation_ReturningToCachedMonthResumesInterruptedSnapshotPrefetchWithoutRebuildingWindow: 現行testは手動new MainViewModel、BeforePrefetchCalendarMonth内でreleaseFirstSnapshot.Task.Wait()、5秒WaitAsync、CurrentMonthを往復させる。first/resumedのどちらで失敗したか、cancel/再開・generation・cache状態・dispatcher/worker競合、scheduler負荷を確認。最初のhookを解放して直ちに月を戻す競合や、失敗時block解除/drain漏れも調べる。決定的な同期点で既存契約（wideWindowBuilds=1、prefetchLoads=1、cache充足、旧pipeline非重複）を維持。finallyでblock解放/停止待ち、ViewModel寿命を管理。製品raceが再現した場合のみ最小修正。
2. JapaneseHolidayServiceTests.UpdateFromOfficialSourceAsync_DecodesShiftJisAndWritesTheLocalOverride: fake Shift-JIS HTTP応答、専用GUID temp destination、logger=null。JapaneseHolidayServiceはFile.Move後にstatic _holidays更新とHolidaysChanged.Invokeを同じtry内で行い、例外時false。MainViewModelはstatic eventに購読しRefreshHolidayShellsを実行する。ファイルI/O/encodingと、並列testからのstatic state・未解除購読・別thread/dispatcher上のhandler例外を切り分ける。loggerに合成例外型/発生箇所を収集。これらは原因候補であり未確定。テスト終了時の購読解除、ViewModel寿命、shared state隔離を確認。製品において保存後の通知handler失敗がupdate=falseを返す問題が実証される場合は、永続化の成功と更新通知の失敗を区別する最小修正と回帰。例外握り潰し、祝日処理全体無効化、実公式サイト通信は禁止。並列実行を全体で無効化する安易な解決は避ける。
3. SyncOperationGateTests.RestoreAllCalendarsAsync_ReinitializesWithoutReenteringTheOwner...の最終追加drain 1行を独立review。成功時だけでなくassertion/例外時にもfinallyまたはfixture IAsyncLifetimeで停止待ちが保証されるか確認。同クラスとMainViewModelViewModeTestsの今回関連fixtureに同じ寿命漏れがあればまとめて最小修正。テスト用DB/leaseを使用中に削除しない。
- 各失敗について再現/反証、根本原因、修正、対象複数回実行、関連suiteと通常の全suiteで検証。再現できないものは不確定と記録し、単独passで閉じない。

## G2 — 960 DIP・editor寸法の実証
- MainWindow.xamlの実装はToolBarTray、主要項目OverflowMode=Never、低頻度項目Always、SearchTextBox Width=128 MinWidth=96、期間タイトルMinWidth=150。固定WidthはMinWidthを指定しても自動縮小を保証しない。Alwaysは広幅でもoverflowのまま。現在の機能を維持し、実測で必要と判明した場合だけ調整する。原則1段、960 DIP最小幅で主要操作・overflow入口が見切れずアクセス可、月/週/日と長い期間タイトル、検索中止/クリア、Ctrl+F/Enter/IME、右pane toggle、全コマンド/CanExecute/UIA名/tooltipを検証。余裕のある横幅では同期等の操作を直接利用できるAsNeeded方式も検討するが、変更はユーザー目的と実測に照らして必要な場合のみ。同期実行はfakeのみ、実Google禁止。
- 960 DIPはスクリーンショットpixel幅と同一ではない。実Window.Width/ActualWidth、VisualTreeHelper.GetDpi(window).DpiScaleX/Y、PresentationSource transform（必要ならWin32 GetDpiForWindow）、Toolbarとclient contentのActualWidth/Heightを記録。960/1180/1600 DIPを設定してlayout完了後に実測。OS/monitorのworkarea制約があれば記録。外枠pixel/クライアントpixel/DIPを区別。添付相当の画像は実測値と対応付ける。画面取得困難時、実MainWindowまたは同じ実装を用いたSTA WPF Measure/Arrange/UpdateLayoutと実template/visual treeから、全主要controlのbounds、toolbar行数・overflow、clip、カレンダー表示領域高さを確認。単なるXAML文字列検査や推定値はHighの解消証拠にしない。実GUI証拠がreviewerの要求なら未取得を明記し、その条件に合わせる。
- ScheduleEditorDialog.csのupper.ActualWidth>=ui.X(900)で横配置、左1.45*:右1*。timeGridのstar列、DatePicker+今日、日数、終日、時間、DST候補、アラーム複数行、Google通知状態、予定詳細と保存/キャンセルを実測。標準1180x720 physical、添付相当1361x712 physical、min760x500 physical、小workarea。境界900 physicalはupper content幅であってwindow外枠幅ではない。scrollbar出現/消失、resize往復、初期layout、DPIを考慮し、切替の振動/見切れ/focus消失がないこと。横配置が可読な時に縦積みに戻さない。過大な最小幅や過度なフォント縮小禁止。日付入力/終日/複数通知/保存取消を維持。
- Low対策として、既存WPF/STAテスト基盤で実寸と位置を測る小さなregressionを追加できるなら追加。実production layoutを通り、960 DIPで1段/主要control可視・overflow到達、editor横/縦境界を検証。大量の新しいUI automation frameworkや依存を追加しない。試験できない場合は理由と手動証拠、残Lowを記録。

## G3 — 最終検証とGUI残項目
- 最新コード/fixtureで対象回帰、Windows Release build、App Debug/Release全suiteとCore Debug/Release全suiteを実行。基準App1039、Core555。TRXはproject/構成別ファイルで上書きなし。通常のparallel設定を保つ。失敗した場合は全結果保持して原因を調査し修正後の全suiteを確認。最終成果SHAで件数/失敗/skip/exit codeを記録。既知NU1510 ProtectedData警告は維持し無断依存変更なし。独立reviewはG1/G2の変更・最終fixture差分、High/Medium/Low個別判定を実証し、未確認は未確認。
- 製品コード変更があればFDD/SCDを最終コードで再発行、license fixture/manifest/checksum/runtime/秘密混入なし確認。テスト/資料のみなら10F成果物と製品blob同一性を確認し再利用。FDD/SCDの最終候補起動/正常終了は許可された合成acceptance GUIのみ。既存root再利用は制約があるため新規起動を再起動試験と称さない。
- Phase10E〜Fの済項目を再利用し、GUI許可・安定した画面取得がある範囲で残りの合成操作（移動/Undo/削除、recurrence、通知、tray/IPC、import/export、SCD等）を進める。不安定なComputer Useを繰返して時間を費やさず、未実施項目を短い手動チェックリストにまとめる。実OAuth/Googleは別承認、通常版への切替なし。未実施を合格扱いしない。

## G4 — 結果・台帳・停止
- PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、INDEPENDENT_REVIEW_COVERAGE.csv、TEST_CLASSIFICATION.csvの今回変更/過去未反映パスを実証範囲で更新。旧履歴を維持し最新判定を明示。960 DIP測定条件/結果、失敗2件の原因と証拠、最終drain review、テスト/成果SHA、未実施GUI、LICENSE未宣言と公開権利判断未了を記録。生TRX/実データ/秘密/生成物はcommitしない。
- renewal/developのみ非force commit/push [skip ci]、remote一致/他branch不変/Actions履歴/clean確認。指示書branch変更禁止。今回のHigh/Mediumと全suite失敗を解消できたか明確に報告。GUI残項目の完了/未完了は別判定。ChatGPTレビュー待ちで停止し、通常版の起動・実運用・実OAuth・main反映・公開は行わない。
