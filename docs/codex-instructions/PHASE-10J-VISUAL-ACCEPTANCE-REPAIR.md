# Phase 10J — 実画面受入で発見したUI不具合の修正

> 使用モデルは原則GPT-6 Luna・低（軽）、必要時のみ中。サブエージェントも同じ上限。他モデルは明示許可時のみ。Superpowersのsystematic-debugging、TDD、requesting-code-review、verification-before-completionを適用。frontend-designが利用できる場合は使用し、利用不能なら理由と代替の実画面レビューを記録する。

## 目的・作業境界
- 対象: renewal/develop @ 167b4e1e2f004d2c1f4a57ff099a81ac2a9b354a。COMMON.md、適用されるAGENTS.md、PHASE-10I-FINAL-ACCEPTANCE-HANDOFF.md、docs/renewal/PHASE_10I_FINAL_CANDIDATE_REVIEW.mdを確認。現在の差分を保全。
- 実画面受入で見つかった4件を修正する。全体の再設計、追加機能、同期仕様変更、既存の低解像度試験の復活は不要。通常解像度の実画面（報告画像はメイン1920×1020 px、予定追加1164×712 px。DPIは未確認）を基準とする。
- 実ユーザーDB、通常アプリ、通常設定、OAuth、実Google Calendarに触れない。合成受入モードのみ、起動ごとに新GUID・新temp root。既存root再利用不可。GUI操作は安全に許可された範囲で実施し、Computer Use失敗・利用者の停止を迂回しない。実画面が確認できなければ未確認と記録して手動手順を提示。
- GitHub Actions禁止。必要な変更のみrenewal/developにcommit/push [skip ci]。全workflowの起動条件を確認し抑止できる場合のみpush、push/pull_request実行履歴を確認。main・候補・指示書branch、Actions設定、PR、公開、実運用を変更しない。

## J1 上部ツールバーの可読性・グルーピング（UI-01/02）
現象: 濃紺の背景に非選択ボタンの黒文字が表示され、境界・間隔もほとんどない。月表示選択だけ青。横幅に余裕があるのに操作が左側に密集して見づらい。
- MainWindow.xaml 27行付近 ChromeBrush、65行以降 MonthNavButton/MonthPeriodButton/MonthNavCompactButton、356–386行 ToolBarTray/ToolBar、Resources/Theme.xaml の暗黙Buttonスタイル、ToolBar.ButtonStyleKeyと実効値を比較。現行は濃紺ChromeBrushと標準ToolBarスタイル、選択時のみSystemColors指定。根本原因の候補を実画面の実効Foreground/Background/Template/Padding/Marginで確認する。
- メニューバーと調和する明るいニュートラルな背景＋濃い文字を推奨（Windowsシステム色を尊重）。既存の濃紺を維持するなら全状態で白系文字と可視境界を明示する。どちらの場合も通常/選択/hover/pressed/disabled/keyboard focus/overflow表示の前景と背景を対で整える。通常文字4.5:1を目安とし、高コントラスト時のシステム色を壊さない。色だけで選択状態を区別しない。
- 上部を「表示切替: 月・週・日」「期間移動: 今日・前期間・現在期間・次期間」「追加: 予定・ToDo」「検索: 入力・検索」「補助: overflow」に視覚的にグループ化。既存の一段配置を維持し、グループ間を区切り線または余白、各ボタンに適度な内外余白・視認可能な境界を設ける。目安として高さ28–32 DIP、ボタン内左右6–10 DIP、隣接2–4 DIP、グループ間6–10 DIP程度（固定値強制ではない）。無用な大サイズ化・文字縮小はしない。利用可能幅に応じ補助項目のoverflowを利用し、既存コマンド、ショートカット、表示期間、選択、検索、右ペイン操作を失わない。overflow内の前景/背景、検索入力の文字・caretも確認。
- 通常ウィンドウ幅で一段、幅を通常範囲で縮めても可読性と操作性を確保。固定の全画面サイズ限定修正は不可。

## J2 予定登録・編集の日付欄（UI-03）
現象: 開始日/終了日の年月日の末尾がカレンダーアイコンに隠れ、年/月/日が完全に読めない。時間左・アラーム右の配置自体は維持する。
- ScheduleEditorDialog.cs の timeGrid（213–261行付近、3つのStar列＋区切り列、開始日・終了日が各1列）、ApplyUpperLayout（287–325行付近、1.45:1比と物理px基準）、DialogUiFactory.cs の CreateDatePickerWithTodayButton（147–168行付近、DockPanel右の今日ボタン）、AddLabeledField、X/Y変換と実効DatePicker/DatePickerTextBox/カレンダーbuttonの幅を確認。日付の表示幅不足が主仮説。実際の表示形式・フォント・DPI、スクロールバー分を含めて必要幅を測定。
- 開始日/終了日を十分な幅の2列として確保し、日付文字全体とカレンダーアイコンと今日ボタンが互いに重ならない。時間/終日/日数/ショートカットは別行等に再配置し、余計な第3等幅列が日付幅を奪わないようにする。日付コントロールはテンプレート内の文字幅とアイコン・余白を含めたMinWidth/列幅で決める。単にウィンドウや文字サイズだけを変えて回避しない。DialogUiFactory共通修正はToDo期限等の他呼出しへの回帰を確認し、必要なら予定編集に限定。
- 横並びの必要幅を実際の各グループの最小使用幅から決め、狭い場合のみ既存縦配置へ切り替える。通常幅では時刻左、アラーム右。年月日手入力、カレンダー選択、今日ボタン、日数・終日、時刻ショートカット、DST候補、複数アラーム、登録/保存/キャンセルを維持。長い日付（例2026/12/31、2027/01/01）、開始/終了の異なる日、日付の編集と登録後の値を検証。

## J3 最下部ステータスバーの欠け（UI-04）
現象: メイン画面最下部で同期・通知状態の文字が下方向に切れている。
- MainWindow.xaml 388–408行付近 StatusBar Height=26。MainWindow.xaml.cs CustomizeStatusBar/CreateStatusButton（256–286行付近）により同期・通知ボタンとエラー表示が追加され、Theme.xamlの暗黙Button MinHeight=30、Margin=3,2等が適用される。親26 DIPに対して子の要求サイズが大きいことが有力原因。ActualHeight/DesiredSize、StatusBarItem padding、DockPanel割当、DPI、ウィンドウのclient/work areaを確認し根拠を記録。
- 固定26 DIP制約を廃止し、内容に合わせて測定される高さ（Auto/適切なMinHeight）とステータスバー専用のコンパクトで読みやすいボタンスタイルを用いる。文字とボタン、進捗表示が縦方向に完全表示され、中央揃えになること。過度に高さを増やさずカレンダー領域を最大化する。
- 日付・週番号、動作状態、表示警告、同期進捗/状態、通知状態、エラー表示の意味とクリック操作を保つ。横幅不足や長いエラー表示では適切な省略とtooltip/詳細表示を用い、同期/通知などの主要表示が消失しないこと。通常/処理中/未同期/エラー等は合成データで確認する。

## J4 検証・配布候補
- 4件について修正前の再現根拠、原因、最小修正、修正後の実画面証拠を対応付ける。自動テストは可能ならWPFの実際のMeasure/Arrange、実効スタイル、表示領域、日付入力を確認。XAML文字列存在だけでレイアウトの合格を宣言しない。既存UIテストを維持し、新しい広範なUIハーネスを作らない。
- Windowsの通常使用環境でメイン最大化・通常幅、月/週/日、選択/hover/focus、overflow、ステータスバー、予定追加/編集を優先確認。報告画像と同程度のサイズを目安にするが実際のDPI/ピクセル/DIPを区別。既存解像度/DPI設定を無断変更しない。GUIの証拠は合成画面のみ、機密・個人情報をGitに含めない。4件の修正済みと最終GUI受入全体の合格を区別。
- 独立差分レビュー、App/Core Release全suite（基準1083/559）、Release solution build、変更後のFDD/SCDを新規出力先へ生成、manifest/checksum/license照合。既存候補を上書きしない。既知NU1510/アプリLICENSE未宣言を記録。
- 管理資料にUI-01～04、実測・未確認、最終source SHA、成果物パス、テスト件数、独立レビュー、残リスクを記録。前回資料の既存acceptance root再利用を想起させる表現は今回の作業記録で訂正。その他FR-01～04の製品修正は今回対象外。手動再確認は4件を中心に短くまとめる。
- GitHub反映条件を満たしてpushした場合はremote一致・worktree・Actions push/pull_request 0件を確認。指示書・main不変。ChatGPT最終レビュー待ちで停止。
