# Phase 0E: UI/UX・画面操作監査

監査日: 2026-12-01。Cloud Linux上のXAML/C#静的確認のみ。Windows表示、スクリーンリーダー、DPI、マルチモニター、実マウス/IME操作は実測していない。

## 現行構成と維持対象

`MainWindow.xaml`は月・週・日表示、選択日の予定、未完了/処理済みToDo、年内検索結果を一つの画面に構成。既定1180x720、最小960x600、Meiryo UI、固定light palette、window opacity設定を持つ (`MainWindow.xaml:8-12,26-40,620-741`)。F5/F6/F7で月/週/日、Homeで今日、PageUp/Downで月移動、Ctrl+G日付移動、F8同期、Ctrl+Z Undo、Ctrl+N予定、Ctrl+Shift+N ToDoのショートカットがある (`MainWindow.xaml:13-24`)。月予定のdrag、右側詳細、context actions、一覧のmulti-select/bulk edit-delete、sync preview/diagnostics、backup/import/exportも現行機能として維持する。

検索結果は日時/件名/カレンダー列で、行クリックで日付移動、Enter/ダブルクリックで編集と画面に案内する。DataGridは標準テンプレートを使うが、data virtualizationや上限なし検索結果の負荷は別問題 (0F)。色で予定calendar/category/overdue/sync kindを表す箇所があり、視覚的な色分けだけに依存しないtext/icon/state labelやcontrastは実機で検証されていない。メイン画面やダイアログは寸法固定が複数あり、min width 960pxのメインと900pxのevent listは小画面/高拡大率の圧迫要因となる可能性がある。WPFのdevice-independent unitsと実DPI挙動は実機確認が必要。

## 操作導線・状態表示

|領域|現状/コード上の根拠|改善案|
|---|---|---|
|カレンダー|月/週/日、月の予定重なり、右側に選択日・ToDo。既存keyboard shortcuts|予定密度が高い日の隠れ予定数を行動可能にし、選択予定とフォーカス位置を一貫させる|
|予定/ToDo編集|個別dialog、scope selector、保存/キャンセル。Editorはform ScrollViewer|必須/不正値、all-day/zone/繰り返しを逐次説明し、保存前の変更・競合警告とCancel保持を整える|
|検索|画面上の年検索と高度なSearch/EventList dialog|現在対象範囲、calendar/kind、進捗/取消を明示。検索結果からカレンダーへ戻る/選択を保つ|
|同期|sync preview、diagnostics、失敗再試行/未同期一覧|同期中、offline、認証切れ、部分成功、競合、再試行待ちを区別した一箇所のsync centerへ整理|
|一括/削除|一覧のbulk edit/delete、Undo、confirm|対象件数と変更内容を事前表示し、復元期限とUndo対象を明確化|
|設定/import/restore|多数の別dialogとtab|設定検索/カテゴリ整理。破壊的restore/部分取込の結果を実行前後に要約|
|キーボード/IME|Window bindingsとdialog PreviewKeyDownがある|ショートカット一覧、Tab順/フォーカス復元、IME composition中の誤確定防止をUI Automationと実入力で試験|
|accessibility|WPF標準controlが多い。予定層にcustom controlあり|Automation Name/Role/HelpText、screen reader、high contrast、非色状態、200% scalingで確認|
|高DPI/monitor/theme|設定opacity、WindowPlacement実装・testsあり。テーマtokenは静的palette|100/125/150/200%と異なるmonitor間移動、復元座標、dark/high contrastを実測|

実装済みのwindow placementやkeyboard shortcutsは土台として再利用する。Cloudでは画面描画/操作確認ができないため、ここで示す課題は未実機確認の仮説を含む。

## WPF刷新と技術変更の比較

|案|利点|コスト/リスク|暫定評価|
|---|---|---|---|
|A: 現行WPFを段階刷新|Windows native controls、既存XAML/commands/drag/editor、現行機能/利用習慣を活かす。platform-specific shellを残しDomain/Application分離と並行可能|XAML resource/theme/automation整備、既存画面の状態分割とvisual regressionが必要|推奨初期案。機能互換と移行安全性を優先|
|B: WPF内で画面を再構成|現行Windows stackと資産を保ちながらIAを直せる|画面操作習慣、実装部品、UI testsを再検証|機能単位の段階移行としてAに含める|
|C: WinUI/Avalonia等へ全面移行|別のcontrol/theming/跨OS実行などの利点候補|WPF custom controls、Win32 tray/notification/DPAPI、event data/sync workflowsの大規模移植と長期二重実装|明確なWPF制約と費用比較が出るまで採用根拠なし|

## OSS比較（コード転用なし）

確認日2026-12-01。GitHub rawのREADMEとLICENSEを確認。cloneした実装コードや実機UIをレビューしたわけではない。

- [KOrganizer README](https://github.com/KDE/korganizer)は予定/イベント/ToDo/Journalとpending task reminders、open standards/group schedulingを一体のPIM機能として説明 (`README.md`相当のraw、冒頭29行)。GPL-2.0-or-later license textを確認。候補になるのはカレンダーとToDoを別画面に分離しすぎず横断する情報設計。Windows/WPF画面の採用根拠にはしない。
- [WPF UI README](https://github.com/lepoco/wpfui)はWPF向けFluent themes、navigation、Dialog、Snackbar等の共通controlを説明 (README冒頭)。LICENSEはMIT。既存WPFを維持したtheme/control候補として比較できるが、新しいNuGet依存、保守状況、accessibility、依存樹/ライセンスの精査なしに採用しない。
- README記述は各プロジェクトの機能説明であり、UI操作の品質、実装内容、license of every fileを検査した結論ではない。コード転用はしていない。

## Windows受入れ手順（未実施）

1. Windows 10/11で100/125/150/200% scale、primary/secondary monitor異DPI、最小ウィンドウを確認。
2. 月の高密度週、複数日予定、予定overflow、ToDo 100+件、検索大量結果を合成DBで表示し、keyboard/mouse/scroll/selectionを確認。
3. NVDA等screen reader、Tab/Shift+Tab/矢印/Enter/Escape、IME入力・変換確定、Ctrl+N等を操作しfocus/name/role/stateを記録。
4. light/dark/high contrast、非色アイコン/text state、contrastと予定色を確認。
5. offline/認証切れ/同期競合/partial result/restore警告をmock状態で画面遷移確認。

## Phase 0E判定

静的画面構成監査、現行機能維持一覧、Windows用の実機受入れ計画、WPF維持を推奨する設計比較を完了。スクリーンショット/実操作/アクセシビリティ/DPI検証は未実施。Phase 0Eの調査成果は完了、visual auditは未完了。
