# Phase 10F — スケジュール編集画面とカレンダー操作バーのコンパクト化・受入継続

## 対象・目的
ユーザーの今回の明示要望: スケジュール編集画面の開始時間/終了時間エリアを調整し、現アプリのようにアラームエリアを右側へ配置。カレンダーエリアの縦方向表示面積をできるだけ多く確保し、ウィンドウが狭いと上部ボタン群が2段になる問題を改善する。既存機能・操作性・表示の可読性を維持。Phase 10EのGUI受入は部分実施で未完了。
- repository tksapec/FavGCalSchedulerClone、renewal/develop @ 22a3701090d4f4500a795cba41eae472eb24547c。指示書branchは参照専用。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補branchは変更禁止。COMMON.md、AGENTS.md等、Phase 10B～10E指示書、PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.md、各台帳を読む。既存Windowsアカウント、worktree、SDK 10.0.404を継続。新規VM/Windows account/Sandbox不要。
- GPT-6 Luna・低（軽）原則、必要時のみ中。サブエージェントも同制限、別/上位モデルは明示許可時のみ。Superpowers実体を確認し、UI設計・TDD・systematic-debugging・requesting/receiving-code-review・verification-before-completion等を利用可能範囲で適用。実効モデル/独立レビュー/スキル確認不能は明示。
- 変更対象は今回のUI配置とその直接影響範囲、検証中に実証された不具合のみ。既存機能/同期/DB/認証仕様/テーマ等の無関係な変更禁止。現在のユーザーで合成acceptance modeのみ使用。実Google API/OAuth、実client JSON/token/ユーザーDB/通常設定/通常アプリの操作禁止。Computer Useはユーザーの明示許可範囲（テスト版GUIのみ）内、停止指示を尊重。画面認識不良・前景切替時は誤操作せず対象window/PIDを再確認、続行不可なら非GUI作業を進める。通常版を停止しない。Phase 10Eの残存PID 15096は再利用され得るため、PID単独で判定せずexe path/引数/開始時刻/acceptance rootを確認。安全な通常終了が許可範囲で可能ならテスト版のみ終了。不明processに触れない。
- Git status、remote、差分、worktree確認。非force push renewal/developのみ、全commit [skip ci]。Actions、main/候補/指示書変更、PR/merge、公開/署名/release、無断依存/TFM/schema変更、破壊的reset/clean禁止。成果物、秘密、TRX生データ、実ユーザー情報をcommitしない。F0〜F4を一括で連続実施。

## F0 — 現行実装・旧UI参照・設計
- GitHub静的確認済み: FavGCalSchedulerClone.App/Views/Dialogs/ScheduleEditorDialog.cs は timeGroup (timeGrid: star/28/star/star列、5 Auto行) と alarmGroup (alarmGrid) を upper Grid のAuto行0/1へ縦積み。formScrollViewerは縦Auto/横Disabled。予定詳細は下。CreateOwnedDialog 1180x720 physical、min 760x500 physical、fitToWorkArea。DialogUiFactory.X/Yはowner DPIからDIP換算、CreateDatePickerWithTodayButtonはDockPanel＋Today button。ReminderListEditorの実装と共通利用先も確認。
- MainWindow.xaml 355～378行付近の上部WrapPanelは月/週/日/今日、前年/前期間/期間タイトル/次期間/翌年、予定/ToDo追加、SearchTextBox Width=170、検索/中止/クリア、同期/同期センター、RightPaneToggleButtonの全要素を折返す。MainWindow MinWidth=960 DIP、Height720 Width1180、MinHeight600。実際のリソースstyle・margin/padding、ViewModel labels、MainWindow.xaml.csのキー/ボタン/右pane表示、menu、既存テストを確認。
- 旧アプリの参照UIがリポジトリや既存資料で確認できる場合は開始時間/終了時間とアラームの配置・操作バーを参照。通常版プロセス/実ユーザーデータを開いて参照しない。旧画面を確認できなければユーザー明示配置を優先し、旧UIを確認したと主張しない。レイアウト比率やoverflow優先順位は次項の案を出発点とし、実測で調整。フォント/テーマ全面変更不要。

## F1 — スケジュール編集ダイアログ
- upper Gridを横2列基本に変更し、左に「開始時間／終了時間」、右に「アラーム」を同じ行で配置。標準サイズと十分な横幅では必ず左右配置、目安左55〜60%/右40〜45%、間隔は既存10px程度。実際の最小必要幅とDPIで決定。開始/終了日DatePicker＋今日、開始/終了時間、日数、終日、30分/1時間/2時間、DST候補をコンパクトに整列。現timeGridの未使用に近い右star列などの過剰幅を削減し、終日や期間shortcutの位置も調整。DatePickerの日付、編集可能ComboBoxの値/矢印、ラベルを切らない。
- 右alarmGroupはアプリ内通知、Googleメール通知のチェック、各複数通知時間の選択/追加/削除、Googleメール通知の状態表示を維持。過度な横stretchや余白を抑え、追加/削除を同じ行にまとめる等は複数通知編集の操作性を保てる場合に限る。ReminderListEditorの他画面への副作用を避ける。行増加/状態表示長文でも必要に応じ縦scroll可、切れ/横スクロール依存なし。予定詳細(件名/場所/色/カレンダー/内容)をできるだけ初期表示に収め、内容欄に縦領域を割り当てる。保存/登録・キャンセル・validation messageは画面下部で常に操作可能。
- 最小760x500 physical相当、高DPI、小workareaで実寸が不足する場合のみ、内部グループの配置や余白を調整し、どうしても横並びで可読性/操作性が成立しない場合に限り上下配置への安全なfallback。通常1180x720、添付相当1361x712では左右配置。ウィンドウ最小サイズを無根拠に拡大しない。横幅・DPI変更後にも正常配置、スクロール、focusを維持。文字の縮小や固定座標で問題を隠さない。
- 既存のrequest/result/validation、日付/時間計算、DST gap/overlap、終日、通知値/複数行、保存/取消/未保存警告、tab order、AutomationProperties、キーボード、IMEを維持。レイアウトの変更とロジックの変更を分離。必要に応じてSTAでactual Measure/Arrange/visual tree・レイアウト位置を確認できる回帰テストを追加。

## F2 — カレンダー上部の1段操作バー
- 上部WrapPanelによる縦折返しを廃止し、1段のコンパクト操作バーにする。WPF ToolBar/overflow、Grid/DockPanel＋幅依存overflowなど、既存styleとWPF機能に適した最小実装を選ぶ。標準1180 DIP、min960 DIP、1600 DIPで常に1段。狭い幅でもボタンを単にClip/Hiddenして機能を消失させない。ユーザーの目的は縦方向のカレンダー面積最大化。上部menu/statusbar/右paneの既存機能を壊さず、余白・縦padding・操作バー高さも合理的に圧縮する。カレンダーGridは残り縦領域を最大使用。無駄なヘッダー段/空白段を追加しない。
- 優先表示: 月/週/日切替、今日、前/次期間、現在期間タイトル、予定/ToDo追加、検索へのアクセス。前年/翌年の長いラベルは簡潔化/overflow可。現在期間の長い日/週表示は無理な固定幅を避け、完全な期間はtooltip/UIAに保持、タイトルクリック今日へ戻る動作保持。予定/ToDo追加は短い明確な文言/アイコンとtooltip、UIA名を付す。同期、同期センター、右pane切替、検索中止/クリア、年単位移動などは必要に応じoverflow「…」へ。頻度の高い操作を優先し、検索実行中の中止/状態が見つけられること。幅が広がれば自然に元の表示へ戻す。検索欄はstretch/縮小（最小入力幅）または幅不足時検索入口から同等入力/操作へ到達する方式。Ctrl+Fのfocus、Enter、IME、キャンセル、クリア、検索query/結果を保持。既存メニューと重複を整理してもコマンドを削除しない。
- RightPaneToggleButtonのx:Name/Click handler、検索TextBoxのx:Name/KeyDown、Command binding/CanExecute/IsEnabled、tooltips/AutomationProperties、F5/F6/F7/Home/PageUp/PageDown/Ctrl+G/F8/Ctrl+Z/Ctrl+N/Ctrl+Shift+N/Ctrl+Fを確認。overflowでDataContextやcommand target、状態/focusを失わない。右pane表示・非表示、splitter、月週日各view、長い期間文字列、同期中/検索中、DPI/IME/high contrast、keyboardで操作できること。色/テーマの不要な変更なし。最小幅を上げて解決しない。
- レイアウト案: 月 週 日 | 今日 ‹ 現在期間 › | +予定 +ToDo | 検索 | 同期 | … 。概念例であり厳密な文言/順序の固定ではない。実際の操作性を優先し必要に応じ配置改善。比較対象の旧画面がなければその旨記録。

## F3 — 検証・GUI受入継続
- F1/F2実装前の基準画像/実測は合成acceptance modeのみ、実GUI取得不能なら現行コードとWPF測定結果を記録。変更後は代表サイズでレイアウト検証: main 960/1180/1600 DIP、600/720以上の高さ、editor 760x500/1180x720 physical/添付相当1361x712、利用可能な100/150/200% DPIとsmall workarea。システム設定の無断変更禁止、現在のDPIで実確認、他DPIは安全な測定/合成検証または未実施。横並び/1段が実際に成立、文字切れ・重なり・操作不能なし、カレンダー縦高さを改善前後で同条件測定し記録（架空数値禁止）。実GUIを取得できないときはWPF実測と未実施を区別。
- スケジュール追加/編集、終日、日数、時刻shortcut、DST、通知複数追加/削除、保存/取消/未保存確認、検索/overflow/各コマンド/右pane切替の回帰。既存source assertionを新レイアウトの契約に合わせて更新する場合は、機能の欠落/失敗隠蔽をしない。可能ならbehavior/STA layout testsを優先。
- 前回Phase 10E: App Debug/Release各1038/1038は最終fixture調整前、最終対象Release1/1、Core Debug555/555、build NU1510 1件、FDD/SCD整合性確認。今回の変更後に対象test、Windows Release build、最終コードのCore/Windows全suite（必要なDebug/Release）を実行、独立差分review、FDD/SCDを再生成しmanifest/hash/license確認。新しいUI不具合は再現→最小修正→回帰→レビュー。実行していない試験は合格としない。
- Phase 10E済: 合成予定作成/編集保存/検索1件、合成ToDo作成/完了、月週日反映、FDD起動。変更影響範囲を再確認し、可能な範囲で残GUI（予定/ToDo移動/Undo/削除/複製、recurrence、通知、tray/IPC、import/export、再起動、SCD起動）を続行。既存root拒否のため同じデータ再起動はそのまま成立しない。既存合成harnessの証拠または安全な方法がなければ未実施と明示し、任意root再利用や大規模追加はしない。GUI制約を繰り返しユーザーに要求せず、必要な手動操作だけ一括報告。実OAuthは別承認。画面認識不調時は無理に継続せず、非GUI検証を先行する。

## F4 — 完了報告
- PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.md、PROJECT_STATUS.md、ISSUE_REGISTER.csv、監査/独立review/テスト台帳を必要な差分のみ更新。UI改善前後の画像（合成のみ、通常画面/個人情報を含めない）または測定証拠、対象サイズ、DPI、検証結果、overflowの仕様、残存制約、最終コードSHA/配布SHAを記録。前回台帳の未反映パスがあれば実レビュー証拠に基づき補完。レビュー未実施を完了としない。
- commit [skip ci]、renewal/developへ非force push、remote HEAD、他branch不変、Actions実行履歴、worktree状態を確認。日本語で今回のUI変更、実行した試験、未実施、残存リスクを簡潔に報告。実運用/通常版起動/実OAuth/既存データ移行/main反映/公開は別承認。ChatGPTレビュー待ちで停止。
