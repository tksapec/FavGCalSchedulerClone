# Phase 4C・5A～5C継続：利用者が操作できる機能を完成させる
COMMON.md、PHASE-4C-5A-5B.mdを参照。本書を優先。Cloudで可能な実装・静的監査・合成動作試験・性能計測・クロスビルド・配布構成確認を全て完了後にローカルCodexへ引継ぐ。Windows実行は別の受入ゲート。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。確認不能なモデルは断定しない。途中確認不要。

## 1. 基準・優先順位
renewal/develop開始SHA 42b934bd7d5661d2d22f7020377d1902cc2000bc、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。remote/作業ツリー/AGENTS.md確認、指示branch参照専用。318 Core.Tests成功、Release cross-build警告/エラー0との前回記録。基準監査282ファイル中29完了/93部分/160未調査で前回から進捗なし。
前回は検索全期間モードの作業budget/取消、Theme.xaml、右pane比率、同期診断の状態表示を実装。ページ移動・再照合操作・メイン画面再配置は未実装。これ以上同じ基盤整備を反復せず、以下の機能を小さな完結sliceとして優先順に実装する。
A: 詳細検索の実用ページ移動、B: 同期センターの再照合・明示承認、C: メイン操作領域と予定/ToDo編集の刷新、D: 実読解監査。A/Bに未達があっても独立したC/Dを止めない。文書のみ、未配線の純関数、ボタンのみ、既存機能停止では完了としない。

## 2. A: 検索ページ移動と残存競合（最優先）
- 現CalendarEventSearchService、EventListDialog、MainViewModel.Search、SearchEventListTests、既存concurrency testsを利用。まず詳細検索の結果に実際の前/次page、ページ番号、表示範囲/総件数、選択件数、検索条件、部分結果を実装。初期page size 200件程度を仮定し、変更可能なら既存設定に整合。0件/1件/端数/同時刻同件名/繰返しoccurrenceをテスト。全件materialize後のpage表示しかできない場合はUI pagingと明記し、data pagingと称さない。Coreのpure paging/stateとproduction接続を同じテスト対象にする。
- 既存の詳細一覧の選択/編集/日付移動/一括変更/削除の意味を維持。ページを跨ぐ選択の保持は明示できる場合のみ。表示中、選択中、全結果の対象件数を明確化し、隠れた行の破壊操作をしない。再検索/編集/DB更新で古いidentity/revisionを誤操作しない。安定順序を定義し、既存sort/文字列検索意味を維持。quick searchも同じpage契約に接続可能なら追加。
- 実data pagingの第一段階として、通常予定のDB chunk読み出し・逐次filterとbounded result、recurrence関連情報の安全な取得を検討実装。snapshot/continuationに同一検索世代を保証し、並行DB更新で重複/漏れを発生させない。全候補の全件sort/materializeを減らせた範囲を正確に記録。全件結果が必要な既存操作を勝手に制限しない。FTS未採用判断を維持し、互換性証明なしの追加indexは不要。
- RecurrenceSetExpander.ExpandOccurrencesはworkCountを各masterで数えるが、RecurrenceExpansionService側はremainingBudgetをoccurrenceStarts.Countで減算している可能性がある。実際のwork budget共有を確認し、複数master/EXRULE/重複/上限例外後の処理を累積予算に修正。未展開をmalformedと混同せず、部分結果を明示。Ical.Netの非協調処理は保証外。通常calendar表示を無断制限しない。EventListDialog.ReloadAsyncのCancellationToken.None・世代共有、編集/一括処理後reload、close/restore、quick search stale errorを確認し、残存競合を修正。途中cancel/reader解放/新旧結果・例外の決定的テストを追加。
- 前回search benchmark scriptを再利用。100kの同条件比較に加え、日本語短語、recurrence密度、初回pageと全結果、途中cancelを計測。allocとpeak RSSを混同しない。サンプル数を明記し、速度改善を計測なしに主張しない。
A完了条件: 詳細検索の前/次pageが本番UIに接続され、ページ選択と操作範囲の合成テスト、cross-build成功。data paging未達は残件として明記し、次工程を止めない。独立commit。

## 3. B: 同期センターで保留を解決する（最優先）
現SyncDiagnostics.SyncDirtyItemにCreateOperationState/Reason/StableRemoteId、SyncDialogsに表示と旧曖昧行の新規登録確認がある。未確定Createを表示するだけでなく操作可能な導線を完成させる。MainViewModel.SyncのRunExclusiveSyncDataOperationAsync、engine CreateBoundClientAsync、operation repository/CASを再利用。
- 最小のproduction use caseを作る：選択した単一operationの再照合preview→結果表示→明示承認→再検証→CAS transactionで確定。PreviewはGETとread-only DBアクセスのみ。状態/operation ID/account binding/canonical calendar/local ID/revision/remote stable ID/marker/ETagを取得・検証。remoteが存在しmarker一致・送信内容と正当に照合できる場合に限定して確定可能。Held/OutcomeUnknown/Orphaned/RestoreReconciliation/CancelledBeforeRequestを区別し、cancelled/404/別account/marker不一致/孤児/移動/競合は安全保留。復元未bindingを現accountへ勝手に帰属させない。
- 確定時はpreview後のlocal revision・operation version・binding・remote ETag/markerを再取得して整合。結果変化時は承認の再取得を要求し書込みしない。atomic remote link/snapshot/state/dirty CAS。remote側の後発変更やローカル新編集を消さない。確定可能なHeldに限定した遷移を実装し、一般のHeld→Readyや無条件POSTは許可しない。利用者キャンセル時は書込み0。別ID新規作成・無断remote削除禁止。
- 同期センターに「安定IDで再照合...」を実際に追加、選択時の有効条件・詳細結果・承認/中止・処理中無効化・終了後refreshを接続。dirty行がない孤児やclean操作も必要な範囲で一覧化し、同期保留原因を見失わない。既存「同期済み扱い」「ローカル変更破棄」「新規として登録」の未確定operationへの適用を再確認し、誤消失/安全guard迂回を防ぐ。
- 最低限の受入: response lost→Held/Unknown→read-only preview→承認→同じlocal row確定→通常sync再開、キャンセル、preview後local edit/remote edit/operation変更、404/mismatch/account差異、restore、DB確定失敗、複数operation/parallel、orphan/moved、既存正常create。実SQLite+fake API、Windows UI接続cross-build。解決不能ケースは理由と次の操作を表示し、他calendarは継続。安全な明示放棄やfield競合解決は余力で対応。未実装の操作を有効表示しない。
B完了条件: 上記正常回復と明示承認を本番engine/UIへ接続し、Cloud試験で確定前後を検証。3B/3C全完了とは区別。独立commit。

## 4. C: Phase 5A～5C メイン画面・編集UXの実装
現Theme.xamlは47行、Button.FocusVisualStyle=null。MainWindow上部は固定32 DIP高さ、72/72/220/72/72幅と右検索固定幅。右paneは250～380 DIP比率に変更済みだが折畳みなし。既存UI_DESIGN_PROPOSALを再生成せず実コードへ反映。
- FocusVisualStyle=nullを廃止するか明確なkeyboard focus表示を定義。SystemColors/DynamicResource、フォーカス・選択・hover・disabled・高contrastを共通themeに整理。固定色との混在で読めなくならないよう、foreground/backgroundの組を確認。カレンダー固有の色/ユーザー設定を保持。共通resource変更が全dialogに及ぼす影響を確認。
- メイン画面の上部を固定幅1行からAuto高さ/可変幅/複数行またはwrap構成へ改め、月/週/日・今日・前後・期間移動、新規予定、ToDo、検索/中止、同期/同期センターを実際の既存commandに配線。頻用操作と現在状態を明示し、メニューとショートカットを保持。検索TextBoxのx:Name/IME/keyboard、現在期間、calendar選択、opacity、既存ドラッグ/ラベル操作を壊さない。960/1180/1600 DIPでの寸法設計、狭幅で右paneの折畳み/再表示を実装（検索結果を不可視にしたまま検索しない）。週/日表示に不要な空白paneを残さない。GridSplitter・選択日/ToDo表示の契約を維持。
- 予定/ToDo editor（ScheduleEditorDialog/該当ToDo dialog/共通DialogUiFactory）の現行構造を実読解し、日時/終日/繰返し/通知/カレンダー/場所/説明、ToDo進捗/優先度を理解しやすいgroupと読み順に改善。保存/取消/入力検証、日付・TZ/DST、系列scope、既存marker/通知契約を保持。長文/狭幅/縦画面でスクロール可能、保存ボタンを利用可能にする。既存UIの機能を整理の名目で削らない。
- AutomationProperties.Name/HelpText、keyboard focus順、色以外の状態、文字縮小で無理に収めない設計。MonthEventLayerの個別予定キーボード操作/AutomationPeerの実装可能範囲を確認し、性能/dragを維持。全実機確認はWindows受入に残す。Cloudで作成した見た目を実レンダリング済みと称さない。
- 既存XAML source testsの契約とイベントhandler/binding/command/リソースを点検し、テストを安易に弱めない。純画面状態・breakpoint判定のテストを可能な範囲で追加。UI提案だけで終えず、少なくともmain toolbarの実再配置と既存command配線を完成。
C独立commit。編集画面の残る項目は明示。UI全体刷新完了とは実装範囲に基づき判定。

## 5. D: 監査の実進捗・検証
監査台帳が停滞している。上記の関連ファイルに加え、未調査160件からUI/dialog/viewmodel/service/testを優先し、可能な範囲で少なくとも15ファイルを実読解する目標。入出力・正常/異常・競合・境界・既存テスト根拠・残観点を短く記録。件数を埋めるための形式監査禁止。完了条件を満たしたものだけ基準AUDIT_COVERAGE.csvを変更。新規/変更版はDELTAへ。282基準を維持。監査できなかった件数/理由を明記。既存資料の再生成は不要。PROJECT_STATUSの古い冒頭を最新状態に整合し履歴は残す。
各slice関連test、最終Linux全suite（318件基準）、Release solution cross-build、git diff --check、必要なmigration/backup/rollback、既存Windows test compile、XAML command/resource review。検索benchは再現可能なfixture。WPF実行/画面/IME/DPI/DPAPI/実Google API/OAuth/実DB未使用。Actions起動禁止。main変更/PR merge/release禁止。独立commit [skip ci]、可能ならci.skip付きPush、remote SHA確認。
報告はA/B/Cごとの機能完了可否、具体的に使える操作、テスト/性能、監査増分、未達と次の再開箇所、Cloud残作業/Windows専用受入、commit/Pushを簡潔に。時間制約なら完結sliceを保存。検索・同期・UIの全部の未達を再列挙するだけで停止しない。次回は残るUI/編集機能とPhase6通知・常駐へ進む。