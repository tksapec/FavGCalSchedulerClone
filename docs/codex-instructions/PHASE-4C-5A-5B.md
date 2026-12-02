# Phase 4C・5A～5B：検索の仕上げとUI/UX刷新の開始
COMMON.md、PHASE-3C-4A-4B.mdを参照、本書を優先。Cloudで可能な実装・静的監査・合成動作試験・性能計測・クロスビルド・配布構成確認をすべて完了後にローカルCodexへ引継ぐ。Windows実行は別の受入ゲートとし、Cloud開発を止めない。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。確認不能なモデルは断定しない。途中確認不要。

## 1. 基準と今回の進め方
renewal/develop開始SHA bc4201576fd41bfffb0e129ed51abc1a1893e275、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。remote/作業ツリー/AGENTS.md確認、指示branchは参照専用。前回316 Core.Tests成功、Release cross-build警告・エラー0。基準282ファイル中29完了/93部分/160未調査。前回比で完了が減った理由（変更で再監査等）を確認し、実績を正確に管理。
検索はCore production CalendarEventSearchService、DB calendar絞り、4 index、Allの単発全期間・繰返し1900～2099年/50,000 occurrence budget、cancel伝播済み。10万件合成All比較 median 705.629→322.626ms、allocation 169,050,572→86,024,944 bytes。4試行、半数選択calendar、peak RSSではない。FTS未採用。
今回A=検索残課題、B=UI基盤/メイン画面刷新、C=検索・同期センターUXを独立sliceで実装。A未達や同期の全課題未解決をB/Cの停止理由にしない。既存調査の再作成を避け、実装優先。3B/3Cの残存リスクはCで利用者解決を中心に進める。大幅改善を目的とするが既存データ・操作・機能・互換性を維持。

## 2. A：Phase 4C 検索の仕上げ
### A1 安全な展開上限・取消・境界
開始SHAのCalendarEventSearchService.SearchAsyncではAllのみ50,000上限、Custom等はint.MaxValue。RecurrenceSetExpander.ExpandOccurrencesはincluded unique countのみbudget、EXRULE/exDatesの計算量、重複ルール、budget超過後の別master計算は別途確認が必要。EventListDialog.ReloadAsync（410付近）はCancellationToken.Noneで編集/一括操作後のreloadを行い、検索世代を共有していない。QuickSearch.RunSearchForYearAsyncは取消例外のみ捕捉し、旧要求の一般例外が表示される可能性を確認。
- 検索専用の全期間モード共通の有限作業budget（候補・列挙・結果を区別）を設計。巨大Custom/長期・高頻度RRULE/EXRULE、複数master、重複候補、RDATE、削除/移動例外、malformed、終日/DST、日付境界、DateTimeOffset最小最大、rangeStart-duration underflow等を実fixtureで確認。通常月/週/日表示に同一の制限を無条件適用しない。上限到達は検索結果の一部省略と明示し、全件取得と誤認させない。Ical.Net内の非協調処理限界を記録し、無条件の強制中断保証はしない。
- quick search/詳細検索/編集後reload/一括操作後reloadを共通の世代管理・CTSライフサイクルに統合し、close/restore/clear/再検索で旧結果・例外・busy/status更新を抑止。現在の結果と選択保持、既存編集/一括処理gateの安全性を維持。検索中の明示取消と状態表示を用意。純.NET coordinatorと実SQLiteで中途cancelを決定的に試験、reader解放/再検索、旧要求の失敗/完了、cancel時間計測。WPF固有の動作はcross-buildとWindows用試験を用意。CPU処理でUI dispatcherを長く占有しない設計。

### A2 ページング・メモリ
- 既存CurrentCultureIgnoreCaseのSearchText連結substring、期間/calendar/kind/day directive、recurrence suppression、sort、編集対象identityを維持。表示用色の付与は必要結果に限定。現在の結果全件配列/ObservableCollection.ReplaceAllを見直し、安定sort（日付・件名・同値時ID/occurrence identity）、page size、次/前/追加読込、total countまたは不明/上限表示、再検索時resetを設計する。
- 実データページングを優先し、単に全件を生成してUIへ分割表示しただけならUI pagingと明記。DB/stream chunkで通常予定候補を逐次取得、必要なmaster/例外を欠落させず展開、bounded selection/heap等を比較。検索時点のsnapshot/continuationとDB更新による重複・漏れ、古い検索の一括操作防止を定義。表示中/選択中/全検索結果の操作範囲を明示し、未表示データを黙って削除/変更しない。既存全件操作が必要なら明示的全件処理の安全な別経路。
- FTSは必須にしない。現在の日本語/英数字/短語/記号/文化依存部分一致を保ち、候補indexがfalse negativeを出さない証拠がない場合は導入しない。オプション正規化（幅/かな/複数語AND等）は原文を変更せず、既定変更なし。余力があれば明示検索モードと互換性fixtureを追加。既存の絞り込み・取消・選択・編集/一括操作を優先。
- scripts/search-benchmark.shを再利用し、同条件100k baseline/after、選択calendar割合、検索語長・日本語・例外密度・初回page/全結果・cancel、allocと可能ならpeak RSSを比較。測定対象とサンプル数、同値結果を明記。現実的な時間内で10回程度の反復を目安、タイミング依存の不安定CIは作らない。性能改善を計測なしに主張しない。
A独立commit。実装できたpagingの種類、残課題を明記。B/Cへ継続。

## 3. B：Phase 5A UI共通基盤とメイン画面
既存docs/renewal/UI_UX_AUDIT.md、UI_DESIGN_PROPOSAL.md、MainWindow.xaml/コードbehind、DialogUiFactory、App.xaml、設定・コマンド・既存UIテストを確認。現行App.xamlはResourcesほぼ空、MainWindow.xamlにresource/固定色/固定幅多数、MinWidth960、右pane330、上部nav固定幅＋検索。Phase0E wireframeをたたき台として実際にWPFを刷新する。WPFを維持、別UI framework/追加大型依存は導入しない。必要なら既存純状態モデルをCore/Applicationに抽出。
- 目標：高密度で見やすい日本語デスクトップ予定管理。余白/文字サイズ/状態/フォーカス/選択/hover/disabled/高コントラストを一貫させ、色のみで意味を伝えない。過度な余白・大きすぎるカード・アニメーションは避ける。OSの高コントラスト・システム色、既存フォント/透過率設定を尊重。予定色・土日祝/勤務日指示・週番号を保持。既存の色を無断でデータへ書き戻さない。
- App共通ResourceDictionary（brush/token/typography/button/input/grid/焦点・状態）を作り、現行style/templateに段階接続。コードbehind生成dialogも共通styleを再利用。ユーザーの設定可能なfont size・event色を上書きしない。WPF controlsのSystemColors/DynamicResource等を適切に用い、静的contrastチェックを可能な範囲で実施。XAML resource/command bindingの欠落、重複定義、runtime-only failureを静的検査。
- メイン画面を「予定管理ナビゲーション（月/週/日、今日、前後、期間移動）」「新規予定/ToDo」「検索」「同期状態/同期センター」「選択日・ToDo pane」で整理。頻用操作を上部に明示し、既存menu/keyboard shortcutは保持。画面幅に応じたflexible grid/wrap/pane可変幅・折畳み・狭幅切替。仮の評価幅960/1180/1600 DIP、100/150/200% DPIでのレイアウト要件を定義。実画面を見ていないのにレンダリング確認済みと言わない。
- 現行month/day/week、月の複数日バー/drag/ラベルコピー切取貼付/右クリック、7日agenda、ToDo priority/progress、検索行click→日付移動/Enter編集、選択保持、設定、Undo、tray等の既存契約を棚卸し、変更前後の操作表を作り実装を確認。x:Name/event handlers/automation IDsを維持するか関連テストと一緒に移行。旧source文字列テストを無意味に弱めず、より行動に近い検査へ置換。既存ショートカット、IME、フォーカス、screen reader用Name/HelpText、tab順、可視化状態、empty/loading/errorを整える。MonthEventLayerの描画最適化を壊さず、キーボード選択/AutomationPeer設計を進める。完全なUI Automation実機は後続。
B独立commit。実際のXAML/共通style/画面構成を変更し、提案文書だけで完了しない。Cloud cross-build・静的チェック・純状態テスト。画面確認はWindows専用残項目。

## 4. C：Phase 5B 検索画面・同期センターの改善
- 検索はquery/range/date/calendar/kindを整理し、件数・検索中/取消・部分結果・Allの繰返し範囲・page/選択件数・エラーを明示。既存quick searchと詳細検索を無理に廃止せず操作の一貫性を持たせる。行編集/日付移動、フィルタ維持、再検索、選択一括操作を保つ。Bの共通テーマとAのpaging/cancelを接続。A未完なら現在の契約で安全なUI改善を先に実装し、未接続機能を装飾だけで表示しない。
- SyncDialogs/ MainViewModel.Sync/GoogleCalendarSyncEngine/operation ledgerを利用し、同期センターを「接続/アカウント」「最終成功」「未同期」「競合」「エラー/復旧待ち」に整理。同期済み/ローカル保存済み/Google結果不明を区別し、選択行の理由・対象・次の操作を明確にする。既存再試行/ローカル変更破棄/旧行新規確認は安全条件を保持。
- Phase3Bの残件である利用者向け安定ID再照合を優先。read-only照合→結果表示→利用者承認後CAS transactionで確定できる純use caseを作り、WPF接続。Held/Orphaned/OutcomeUnknown/RestoreReconciliation/CancelledBeforeRequestを区別し、同一binding/canonical calendar/ID/marker/ETag/最新revisionを確認。候補不一致・404を未送信扱いしない。別IDで再登録・remote自動削除は禁止。安全に未確定を解除できない場合は手順と理由、他calendar継続。既存コードやAPIの確認可能な範囲で実装し、未対応を誤って解決済みにしない。
- 3Cの競合詳細はbase/local/remoteの利用可能な値と競合項目、基準不明/未対応日時/recurrence等を表示。明示選択を安全に実行できる場合のみ操作を提供し、ETag条件/送信前revision/identity/atomic snapshotを維持。全項目上書きのfallbackを増やさない。開始SHAのTryMergeTextConflictAsync/NotApplicable/SkippedUnsupportedFields経路を再確認し、信頼snapshotなし・未知非テキスト変更時の無言上書きが残るなら回帰テストと安全保留/明示確認で修正。ユーザーが選んだpolicyを無断で変えない。自動merge適用範囲拡大やsplit全異常行列は安全にできる範囲のみ。I-002/004未完は正直に管理。
C独立commit。実SQLite+fake APIによる解決操作/取消/競合/再起動テスト、UI状態/コマンド接続検査、cross-build。画面を良く見せるために同期安全性を犠牲にしない。

## 5. 監査・品質・引継ぎ
- 基準282のAUDIT_COVERAGE.csvを実際の読解で進め、今回関連する検索/UI/controls/dialogs/commands/testを優先。少なくとも未調査から着手したファイルを具体的に記録し、完了判定に必要な観点を満たしたものだけ完了。新規/変更版はDELTAへ。静的監査と動作試験を区別。監査だけの大量文書化はしない。
- 既存316件の回帰、sliceごとの対象test、最終Linux全suite、Release solution cross-build、git diff --check、migration/backup、依存方向・XAML compile、静的accessibility/command coverage、検索ベンチ。Windowsテストはcompileのみ。UI実行/スクリーンショット/NVDA/IME/DPI/実Google API/OAuth/DPAPIを実施したと称さない。Windows専用項目を別リストに累積し、Cloudで可能な未完項目を先送りしない。
- 更新対象：PROJECT_STATUS、ISSUE_REGISTER(I-002/004/009/010/011/021/025等)、SEARCH_PERFORMANCE_AUDIT、UI_DESIGN_PROPOSAL（実装と提案を区別）、TEST_AUDIT、監査台帳。既存資料を再生成しない。
- 実ユーザーDB/実Google API/OAuth/Actions起動禁止。無関係な依存更新、main変更、PR merge、release禁止。A/B/C独立commit、[skip ci]と可能ならci.skip付きPush、remote SHA確認。制限時は完成sliceを保存し、未完関数と具体的再開点を記録。Aが未完でもBに着手し、可能な限りCまで進む。
- 最終報告：各sliceの完了可否、検索の上限・pagingの種類・ベンチ、メイン画面と検索/同期UXの実装内容、既存機能維持/残課題、同期安全性、テスト件数/失敗/skip、build、監査実績、Cloud残作業/Windows専用項目、commit/Push。今回通知/常駐や配布全面刷新には進まない。