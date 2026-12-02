# UI設計提案（Phase 0E）

対象は既存機能を保った段階的WPF刷新案。ここでのwireframeは情報設計の提案であり、実装・利用者調査・画面検証は未実施。

## 基本方針

- WPFを維持する。月表示drag、キーボード操作、既存編集/同期/Undo/バックアップを使い続けながら、domain logicと画面stateを分離する。
- 色は補助にし、文字・アイコン・状態chipで同期/期限/カテゴリを示す。固定寸法を減らしてresponsive gridとvirtualized listを使う。system high contrastとOS text scalingを優先する。
- calendar、ToDo、Search、Sync Centerを共通のshell/navigationに整理し、現行の月/週/日表示と短いkeyboard flowを残す。
- 破壊的操作、部分import、未同期変更、競合は件数と影響を確定前に示す。サーバー状態とローカル保存状態を混同しない。

## メイン画面

### 標準幅 (>=1180 DIPの仮案)

```text
┌─────────────────────────────────────────────────────────────────────┐
│ [≡] Calendar ▾   [検索____________________] [日付へ] [同期状態 ●] │
│ [月] [週] [日] [今日]  2026年 6月  [‹] [›]     [+予定] [+ToDo]    │
├───────────────────────────────────────┬─────────────────────────────┤
│ 月 / 週 / 日カレンダー                 │ 選択日 6/18                 │
│                                       │ 09:00 顧客会議              │
│ [予定chip] [予定chip] [+3件]           │ 14:00 レビュー              │
│                                       ├─────────────────────────────┤
│                                       │ 未完了ToDo (4) | 完了 (2)   │
│                                       │ □ 見積書  60%  P:A          │
│                                       │ □ 議事録  0%                │
└───────────────────────────────────────┴─────────────────────────────┘
│ Sync: 同期済み 10:32  | 未同期 2 | [詳細]                         │
└─────────────────────────────────────────────────────────────────────┘
```

### 狭幅 (960 DIP前後 / split pane不可)

```text
┌───────────────────────────────┐
│ [≡] Calendar       [同期 ●]   │
│ [検索____________________][⌕] │
│ [月][週][日]   [今日][+追加]  │
├───────────────────────────────┤
│ カレンダー (pane切替)          │
│ 予定/ToDoは下部sheetで表示     │
│ [選択日一覧 4件]                │
└───────────────────────────────┘
```

### 広幅 (>1600 DIPの仮案)

左nav (Calendar / ToDo / Search / Sync / Settings)、中央calendar、右の選択日/ToDo詳細の3列を許容。右paneは幅変更と一時非表示をサポートし、カレンダーを圧迫しない。breakpointは利用者調査とDPI試験後に決める。

## 予定・ToDo編集

```text
┌ 予定を編集 ──────────────────────────┐
│ 件名 [_____________________________] │
│ 日時 [終日] [開始____] → [終了____]  │
│ タイムゾーン [Asia/Tokyo ▾]           │
│ 繰り返し [しない ▾] [詳細...]         │
│ カレンダー [仕事 ▾]   色 [● ▾]       │
│ 場所 [_____________________________] │
│ 説明 [_____________________________] │
│ 通知 [10分前 ▾]   [Google通知...]     │
│ 同期状態: 未同期 / 競合 / 同期済み    │
│                          [キャンセル][保存]│
└───────────────────────────────────────┘
```

ToDoは「期限」「優先度」「進捗」を専用groupに表示しつつ、保存互換として現行`#todo…%` markerとcalendar event representationを保持。DST overlapはtimezone選択の下に「この時刻は2回発生します: UTC-4/UTC-5」の選択を出す。全体/以降/今回の系列編集scopeは、対象件数と例外影響を保存前に表示する。

## 統合検索

```text
┌ 検索 ─────────────────────────────────────────────────┐
│ [語句___________________________] [検索] [取消]       │
│ 範囲 [全期間 ▾] 期間 [____]–[____] 種類 [すべて ▾]   │
│ カレンダー [表示中 ▾] [タグ ▾] [進捗 ▾] [条件追加 +] │
│ 結果: 23件  並び [日時 ▾]   検索中/取消可能           │
│ 日時      種類 件名                場所   カレンダー  │
│ ...                                                     │
└────────────────────────────────────────────────────────┘
```

検索語の日本語正規化/AND条件は検索仕様の選択肢。原文は変更せず、範囲・処理状態・結果件数を表示。検索対象期間外の予定を返すときは暗黙に「全期間」と呼ばない。

## Sync Center

```text
┌ 同期センター ───────────────────────────────────────┐
│ 接続: オンライン / 認証が必要 / オフライン           │
│ 最終成功 ____   未同期 4   競合 1   エラー 1          │
│ [全件同期] [選択を再試行] [診断を保存...]             │
├ 状態   予定              変更元     操作             ┤
│ 競合   顧客会議          Google     [差分を見る]     │
│ 待機   提案書            このPC     次回送信          │
│ 失敗   出張               Google     [詳細][再試行]   │
└──────────────────────────────────────────────────────┘
```

競合差分をfieldごとに示す。安全にmergeできない日時/系列/削除は明示的な選択にする。diagnostic exportには個人情報と保存先/共有注意を提示。

## 画面状態・キーボード

- Empty: 「予定なし」だけでなく「予定作成」「CSV取込」など今いる文脈の操作を出す。
- Loading: stale結果を確定結果と誤認させないspinner/status、取消操作。最新検索要求だけを表示。
- Error/offline/auth:原因と回復手順、ローカル編集保存状態を分けて表示。
- Conflict/partial import:対象、影響、保留行、成功/失敗件数を表示し、無言で破棄しない。
- Keyboard:既存F5/F6/F7/Home/PageUp/PageDown/Ctrl+G/F8/Ctrl+Z/Ctrl+N/Ctrl+Shift+Nをmaintain。Escapeでdialog閉じる前にdirty guard、保存後は起点へfocusを戻す。IME composition中に検索/確定ショートカットを奪わない。
- Accessibility:AutomationProperties.Name/HelpText、logical reading order、high contrast state, text alternatives, UI Automation tests。見た目の測定はWindowsで行う。

## 移行順序と評価

1. theme/resource dictionary、共通navigation/status/commandsを定義し、既存WPFを色/token化。
2. Search/Syncのstate表示と空/読込/エラーを段階移行。既存コマンド・repository contractを維持。
3. Calendar/ToDo paneとevent editorをkeyboard/Automation対応し、WPF UI automationとsnapshot testを追加。
4. Windows DPI/multi-monitor/screen readerのmanual acceptanceを実施。

KOrganizerはcalendarとToDoを統合するPIM機能の参考、WPF UIはWPF内theme/navigation/dialog componentsの参考に限る。OSS codeは転用せず、採用前に個別依存・保守・license reviewを実施する。

## 実装進捗 (2026-12-02 / Phase 5A–5B)

共通ResourceDictionary `FavGCalSchedulerClone.App/Resources/Theme.xaml`を追加し、Window/TextBox/ComboBox/DataGridの標準リソース、system colorに追従するsemantic brush、DataGrid recycling virtualizationを定義した。App.xamlでmergeし、MainWindowは比率レイアウトのカレンダー/右ペイン（右250–380 DIP）とsystem surfaceを使う。既存のcalendar event-specific色tokenと設定opacityは維持。

Phase 5Aは部分実装。ツールバーのwrap/reflow、pane collapse/toggle、all controlsのhigh contrast/color migration、AutomationPropertiesとscreen-reader/keyboard runtime acceptanceは未実施。Phase 5Bは部分実装。検索中止/再検索の状態、Create intentの安定ID・操作状態・理由表示を加えた。結果page controls、競合のbase/local/remote比較と安全な解決UI、明示承認を伴うcreate reconciliation UIは残る。Cloud Release buildではWPF XAML compileのみ確認可能で、Windowsの実描画・DPI・IME・高コントラストは未検証。

## Phase 5C implementation follow-up (2026-12-02)

Implemented: MainWindow toolbar now wraps and exposes current month/week/day, today/navigation, new schedule/ToDo, quick search/cancel, sync/sync center, and right-pane visibility; right pane can collapse/reopen. Schedule and ToDo editors use flexible column sizing and scrolling; major fields expose AutomationProperties. Common button keyboard focus visual is defined, and dialogs use the OS window background resource.

Detailed search now has visible page navigation at 200 results/page. This is UI paging over a fully materialized result, and only current-page selection participates in bulk operations. Stable row order includes event ID. Sync center exposes explicit stable-ID reconciliation only for one selected OutcomeUnknown create, with preview details and user approval.

Release WPF cross-build succeeded. No WPF runtime is available in this Linux environment; 960/1180/1600 DIP, multi-monitor, IME, high contrast, keyboard traversal, screen reader, and actual editor operation remain Windows acceptance items. Editor behavior/data contract is retained, but visual polish is partial rather than a completed whole-app redesign.
