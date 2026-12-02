# Phase 3C継続・4A～4B：同期の残存安全性と検索機能の刷新
COMMON.md、PHASE-3B-FINAL-3C-INTEGRATION.mdを参照し、本書を優先。Cloudで可能な実装・全コード静的監査・合成動作試験・性能測定・クロスビルド・配布構成確認をすべて終えてからローカルCodexへ引継ぐ。Windows専用受入は別ゲート。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。確認できないモデル/推論強度は断定しない。途中確認不要。

## 1. 基準と進め方
renewal/develop開始SHA 52fb484ea24de4c859ff77da13c72373362b3c19、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時remote/作業ツリー/AGENTS.md確認。指示branch参照のみ。
前回307 Cloud tests成功、Release cross-build警告/エラー0。schema v3 reason code、split順序、Create回復、clean pull/通常Update snapshot v2、通常テキスト3-way mergeを再利用。3B/3C未完、基準282ファイル中30完了/91部分/161未調査。
今回は同期をA、検索をB/Cの独立sliceとして進める。Aに未達があっても安全な検索開発を中断しない。前回までの受入行列・既知の未達を再整理するだけで作業を終えない。実装とテストに時間を配分し、検索Bを必ず着手する。全項目完了を偽らない。

## 2. A：Phase 3B/3Cの残存安全性（範囲限定）
### A1. 送信前のlocal revision/identity確認とmerge確定
開始SHAのGoogleCalendarSyncEngine.TryMergeTextConflictAsync(1789～1900)は計画のlocal snapshotでHTTPを実行し、後段のTryCommitMergedTextEventAsyncでCASする。実送信直前にも最新local revision・calendar/remote ID・dirty/deleted・binding・基準snapshotの整合を再確認する。HTTPをSQLite transactionで待たない。チェック後の競合を完全排除できないため、送信中編集・移動・削除、remote成功後DB確定失敗/412の回復契約も検証。古いmergeで新編集を消さず、同じremote結果を次回整合できること。remote変更を失ったと誤判定しない。
### A2. 非テキスト変更・基準不明の競合
現在IsTextOnlyMergeCandidate/SameNonTextFieldsは非テキスト変更があるとNotApplicableになり、ExecuteSyncPlanAsyncの旧予定単位PreferLocal/PreferGoogleに戻る。件名local＋日時remote、日時local＋場所remote、色等で独立変更が消えるリスクを再現する。
- 信頼済みsnapshotで独立したフィールドを判定し、色、開始終了/終日/TZの不可分グループを安全に対応できる範囲で追加。Google Event/CalendarEventの正規化、all-dayのexclusive end、UTC ticks、offset/TZ、null/空、Google管理属性を保持。ToDoタイトル/説明marker、通知、recurrence、削除対編集、移動は独立性を確認できない限り自動統合しない。
- 既存snapshot不明/旧v1/restore/stale/corrupt、未知event type、複合項目未対応の場合に予定全体を黙って上書きするfallbackは廃止または明示的な利用者確認を要求。利用者が選択した既存PreferLocal/PreferGoogleの意味をUIと整合させ、真の競合項目だけの優先を目指す。通常の非競合更新を停止させない。安全に判定不能なら理由と解決導線を示し、dirty/token保持。full/incremental/preview/retry/pull/410に共通判定。
- 実remote応答のsnapshotとlocal CASを同一transactionで確定。remote属性保持、If-Match、同時local edit、DB failure、old snapshot、ToDo/recurrence/reminder regressionsの試験。既存テストを安易に保留期待に置換しない。
### A3. 3B未達から一つ以上の具体的な解決機能
前回未完成の結果不明操作の利用者向け解決を優先し、既存同期センターに「安定IDで再照合」を実装。Held/Orphaned/OutcomeUnknown/CancelledBeforeRequest/RestoreReconciliationの区別、同じ認証・canonical calendar・marker・ETag・revision、明示承認とCAS transaction。remote存在が確認できない場合の自動別ID再送禁止。判別不能は理由を表示し他calendar継続。必要なら安全な明示放棄導線（履歴維持、remoteを勝手に削除しない）を実装。splitの部分失敗/restart/undo/DSTや依存順序も前回fixtureを再利用して追加試験し、安全に修正できる範囲を進める。全race matrixを一回で網羅できない場合は対象別の残項目と具体的再開点を記録。3B/3C未完が検索停止理由にならない。
A独立commit。合成テスト・cross-build。実API/OAuth禁止。時間制約時はA1/A2を優先しA3を次工程へ残してよい。

## 3. B：Phase 4A 検索アーキテクチャ・キャンセル・正確性
開始SHAのMainViewModel.CalendarNavigation.cs:157～220はLoadEventsAsync→ExpandForRange→ApplyDisplayColors→visibility/kind/day directive→SearchText.Contains(CurrentCultureIgnoreCase)→全件sort。Search.csはgenerationのみ。EventListDialog.cs:175～190はReloadEventsAsync、request delegateにCancellationTokenなし。EventSearchOptions.csにDay/Month/Year/Custom/AllとCalendarId/kind。CalendarEvent.SearchTextはTitle/Description/Locationを空白連結。実装を確認して次を行う。
- Core/ApplicationへWPF非依存の検索use caseを抽出し、EventListFilter等を必要最小限で移す。既存App API/検索UIの操作・結果・selectionを維持するadapter。Repository.LoadEventsAsyncは既にCancellationTokenあり。本番検索サービスを実SQLite+Core.Testsから実行する。テスト専用の別実装は不可。SearchEventListTests、QuickSearchConcurrencyRegressionTests、EventListSearchConcurrencyRegressionTests、recurrenceテストの実assertionを再利用。
- 現行検索の意味（CurrentCultureIgnoreCase、連結文字列内のsubstring、空検索、visible calendars、explicit calendar、kind、#holiday/#workday除外、期間重なり、Custom両端inclusive、sort、生成/移動/削除例外）をgolden fixtureで固定。日本語・英数・半角全角・かな・記号・絵文字・1～2文字・複数語・フィールド境界・null/空を測る。正規化やAND検索を無断で既定に変えない。必要なら別オプションとして後続実装。
- I-010: Allの1900～2100固定範囲を見直す。有限の保存済み単発予定は真の全期間を検索できるようにする。無期限繰返しの展開を無限にしないため、対象期間/上限・打切りを明示し、既存UIに明確な表示を追加。CalendarEvent/DateTimeOffsetのmin/max、AddDays/AddMonths/AddYears overflow、DST/終日/長期イベントをテスト。仕様変更は文書化し、隠れた打切り禁止。
- I-011: quick searchとEventListDialogの検索更新/閉じる/再検索/DB restore/終了までCancellationTokenを伝播。世代guard保持。検索CTSの所有・dispose競合、古い例外・結果・status・busy状態、operation gate、selection/編集/一括操作、画面closeを確認。明示的検索ボタンは維持し、既存入力方式を勝手にライブ検索に変えない。ライブ検索がある場合IME確定後のdebounce、長い処理をUI threadで同期実行しない。WPF実画面は後続Windows受入。
- RecurrenceExpansionService/RecurrenceSetExpanderにcancelを伝播し、OperationCanceledExceptionを破損ルールfallbackとして握り潰さない。ルール評価自体のIcal.Net内での非協調処理限界を正直に記録。複数calendarでのremote master ID混同を合成試験で確認し、再現すれば修正。例外の関連付けを索引化してmaster×exception×occurrenceの繰返し探索を削減。削除/移動例外、malformed/orphan/終日/DSTの現行意味を維持。明示的な検索件数/展開予算と取消を設計し、通常calendar表示に不必要な上限を押し付けない。限界超過は明示。
B完了条件：本番Appが非WPF検索サービスを使用、Linux実SQLiteの正常/競合/cancel/boundaryテスト成功、UI接続cross-build。I-010/011の実装済み/未確認範囲を記録。独立commit。

## 4. C：Phase 4B 検索高速化・日本語実測
Bの検索契約を維持してI-009を改善する。SQLite provider 10.0.8/bundle3.0.5の現環境で実機能を確認。公式 https://www.sqlite.org/fts5.html のtrigram/LIKE/MATCH/外部content・trigger・rebuild・integrityの該当箇所を確認。旧probeは英語tokenで、実アプリの性能証拠にしない。
- 最初に本番検索use caseのbaselineを合成1k/10k/100k行、日本語混在・通常/series/例外、選択calendar/期間/短語/長語で測る。seed固定、warmup、複数回median、可能ならp95/alloc/DBサイズ/query plan/取消時間を記録。1Mは時間・メモリ予算に余裕がある場合のみ。比較対象・環境・件数を明記。
- 候補をDBでcalendar/date/kindで絞る。FTS5 trigram等は候補抽出のために採用を比較する。CurrentCultureIgnoreCaseのUnicode/文化依存同等性、連結フィールド境界、短語、特殊記号、NUL、幅/かな、正規化でfalse negativeを発生させない。index候補の完全性を証明できないquery/culture/入力では安全なbounded scanへfallback。最終判定は既存検索契約。FTS MATCHはparameterizationに加え構文安全化。LIKE wildcardを検索語として扱う場合エスケープ。候補は必要なrecurrence master・全suppression/moved例外を含め、単純にtext不一致の例外を除外して生成予定を復活させない。無限繰返しの全件DB保存は禁止。
- FTS採用時は非破壊schema migration、index整合を同一transactionで保証（全upsert/atomic writer/import/undo/delete/pull/merge/backup restore経路を監査、trigger優先候補）。派生indexは再構築可能、欠損/破損/FTS未対応時は安全なfallback、旧DB移行/rollback/rebuild/restore/同時読み書き検証。既存データを破壊しない。性能や意味の優位がない場合はFTSを無理に採用せず、SQL候補絞り/recurrence改善の成果を保存。
- 全結果メモリsort/大量表示を抑制する検索結果ページング/limitを検討し、安定したsort keyとsnapshot/continuation、一括操作の範囲（表示中/全検索結果）を明示。ユーザーが全件結果や一括処理を必要とする既存機能を黙って縮小しない。まず本番検索サービスのbounded result契約を作り、WPFリスト仮想化/追加読込は既存操作を保てる範囲で実装。件数上限/不完全結果を明示。任意のp95目標を実測値と混同しない。
- baselineと同条件でafter測定し、検索結果ID/時刻/表示意味の一致をassert、index build/update時間、DB増分、取消を比較。旧実装と新実装をテストで比較し、検索性能改善を計測なしで主張しない。ベンチは一時DB/合成データ、再現可能scriptまたはtest fixtureを保存、タイミング依存で通常CIを不安定にしない。
C完了条件：実装に対応する性能測定と検索意味の回帰、migration/backup/restore/atomic更新テスト、Linux全suite成功。未達なら安全なBとCの成功sliceを保存し、次回の具体的再開点を記録。独立commit。

## 5. 監査・検証・保存
- 変更と関連コードの実読解を基準282のAUDIT_COVERAGE.csvへ反映し、新規/変更版はDELTAへ。前回91部分/161未調査のうち検索/recurrence/関連テストを優先し、監査観点と根拠を記録。全コード監査は未完了。管理文書を全面再生成せず、I-002/004/009/010/011、SEARCH_PERFORMANCE_AUDIT、PROJECT_STATUS、TEST_AUDITを短く更新。前回I-002の306と最終307件の不整合は現行記録を明確化。
- 各slice関連test、最終Linux全suite（前回307件基準）、Release solution cross-build、git diff --check、schema/backup rollback、WPF参照混入/既存Windows test compile、実装差分レビュー。既知のWindows runtime不足やNuGet CLI内部例外は無駄に反復しない。Cloudで実行可能な確認をWindowsへ先送りしない。
- 実Google API/OAuth/実ユーザーDB/Actions起動禁止。main変更/PR merge/release禁止。A/B/C独立commit、[skip ci]と可能ならci.skip付きPush、remote SHA確認。作業制限で部分完了なら次の具体的関数/試験を記録し、成功sliceを保持。
- 報告：各slice完了可否、同期残課題とmerge適用範囲、検索の実装・cancel・範囲仕様、FTS採否/根拠、baseline/after実測、テスト件数/失敗/skip、build、監査増分、Cloud残作業とWindows専用項目、commit/Push。次のUI/UX全面刷新・通知刷新には今回は進まない。