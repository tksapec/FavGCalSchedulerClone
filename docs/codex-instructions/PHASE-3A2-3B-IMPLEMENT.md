# Phase 3A-2～3B：新規登録機能の回復と冪等化（実装優先）

COMMON.md、PHASE-3A-CLOSURE-3B.mdの安全要件を維持し、本書の優先順・実装範囲に従う。原則GPT-6 Luna・軽、必要時のみ中。上位モデルは明示許可なしに使用しない。確認できないモデル/推論強度は断定しない。途中確認不要。

## 1. 今回の目標と基準
開発ブランチ renewal/develop、開始SHA a7ebc83e8ffe4aa852cb1954a5eb184d01c1d1ba、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。リモート、作業ツリー、AGENTS.mdを確認。指示書は参照のみ。
前回までのschema v1、SyncCreateOperation、ISyncOperationRepository、SaveNewEventWithCreateOperationAsync、GoogleCalendarSyncBinding、CreateBoundClientAsyncを再利用。Linux 274件成功。3A-1のprimary ID照合は実装済み、3A-2の旧行保留のみ実装済み。
重大な機能退行：GoogleCalendarSyncEngine.GetUnlinkedDirtyNormalEvents（1956行付近）は新規作成された予定も全部曖昧として扱い、カレンダー単位でSync/Pull/Retry/Previewを停止する。前回変更で既存の新規作成成功テストが保留期待に置き換わった。PushNormalEventAsyncには依然ID未指定Insertが残っている。安全性のため一時的に保留しているが、完成状態ではない。
今回の最優先は「実際のアプリで通常の新規予定を保存し、同期で正しく1件作成でき、応答喪失後も同じ操作を回復できる」縦方向の一貫実装。単なる追加テーブル・診断・文書・テスト件数増加で完了としない。3Cのmerge、全体UI刷新、広範な再設計は今回対象外。

## 2. Slice A：確実な新規と旧曖昧データの区別（3A-2）
- MainViewModel.EventEditing/Todo/BulkUndo/Recurrence/ImportExport、CalendarRepository.SaveEventAsync、CalendarRepositoryAtomicWriter.SaveEventsAsync、IEventRepository等を実際に追跡。利用者が明示的に新規作成した予定・ToDoを、同一SQLite transactionでevent＋PendingBinding intentに保存する。通常予定とToDoを必須とし、明らかな複製・新規シリーズ等は同じ安全契約が成立する範囲で対応。出所不明のimport/undo/移動/旧行を単に「DBに存在しないID」だけで新規認定しない。必要なら新規作成専用portまたは明示provenanceを追加し、既存呼出しの意味を維持する。bulkのatomicityとcaller object rollbackも保持する。前回のSaveNewEventWithCreateOperationAsyncは失敗時の入力オブジェクト復元も確認する。
- 操作はlocal event IDと作成意図に紐づき、再編集で別操作を作らない。初回送信前は最新local revision/送信payload/対象calendarをCASで確定し、操作の古いrevisionで新しい編集を消さない。送信開始後はpayload/remote ID/marker/bindingを不変にする。変更履歴のない旧dirty行へ自動的にintentを付与しない。
- 旧曖昧行は同期センターで対象予定を識別でき、Google側に未登録であることを利用者が確認した場合に限り「新規として登録」を明示選択できるようにする。確認は選択したlocal ID＋revision＋calendar＋bindingに限定。CAS付きtransactionで意図を記録し、キャンセル/変更済み/確認失敗時は何もしない。登録済みの予定は自動類似照合しない。安全な既存ID指定が難しければ、保留理由と解決手順を表示し、今回自動関連付けはしない。既存「ローカル変更破棄」がIDなし行をhard deleteする経路（Engine 350行付近）も、未確定Create/旧曖昧行を通常破棄と混同しないよう確認。無確認の消失を防ぐ。
- 重複Google IDはdirtyだけでなくcleanを含めて検出。primary aliasと実primary IDを正規化して同一カレンダーとして比較し、異なるcalendarの同一event IDは別扱い。既存calendar_idを一括書換えしない。同じ実カレンダーの重複・不整合・複数operationは診断し、曖昧なpull/upsert/delete、ToDictionary例外、LIMIT 1による誤選択を防ぐ。対象カレンダーは保留、他calendarは継続。自動削除・merge・強制unique constraintで既存DBを壊さない。
- 3A-1の既存guardを再利用。確認済みbindingと同一clientのprimary取得結果を比較。設定の古いsnapshotや復元時の再確認でguardが迂回されないか確認。新規機能も共通guardを通す。アカウント不一致を自動的に再紐付けしない。
- このsliceは3B接続前なのでまだ新規送信を有効化しない。テスト：真の新規イベント/ToDoとintentの同時保存、rollback、再編集、旧行確認/取消/CAS、重複/alias、別calendar、復元、不一致。最小限の既存WPF同期センターUIとコマンドを追加しcross-build。Windows実画面は未検証と明記。

## 3. Slice B：本番Createの接続・永続操作の安全な状態遷移（3B）
Slice Aの前提を満たしたら同じ実行で進む。既存IDなしInsertを無条件に実行するコードを残さない。
- 安定Google IDは既存operation_idのlowercase Guid N等を利用し、private extendedPropertiesにopaque markerを設定する。Calendar IDは実IDへ解決するが、local側のaliasを無断変更しない。Google仕様は前指示の公式資料を利用。初回送信前にidentity/ID/payload/revisionを永続確定し、HTTPはtransaction外。未送信Readyと一度でも送信した操作を明確に区別する。現在のHeld→Readyでpayload再変更可能な問題を解消し、InFlight claimをCASで一度だけ許可。必要なら非破壊v1→v2 migration。時刻CASは単調性を確保するか明示versionを使う。
- 成功時はlocal event ID、remote ID/ETag、操作Confirmed、dirty/CAS、必要な同期基準snapshotを単一transactionで確定する。DB確定失敗時は操作が回復可能な状態に残ること。新しいlocal editはdirty保持。移動/削除/undo/hard delete後の遅延成功は孤児/保留として記録し、別calendarに誤リンク・自動削除しない。
- timeout/cancel/応答喪失/5xx/DB失敗/再起動後は同じremote IDをGETし、binding＋calendar＋ID＋markerが一致する場合のみ回復。409も同様。欠落/不一致/cancelled/権限不明/404等は保留し、別IDで再Insertしない。送信結果不明を単なる未送信に戻さない。必要な再確認・再試行操作を既存同期センターで明示する。絶対的exactly-onceとは主張しない。
- Full/Incremental/Pull/410/Retryの全入口で未確定intentとremoteを照合し、別local rowを作らない。曖昧な旧行や重複のある対象calendarの保留を維持する一方、確実な新規intentだけでカレンダー全体が止まらないようGetUnlinkedDirtyNormalEventsを置換。Previewは読み取りのみ。未対応新規作成経路は旧Insertへfallbackせず明示保留。設定されたカレンダー、未表示カレンダー、primary alias、移動を確認。
- backup復元では復元時点のReadyも、バックアップ以降に送信された可能性があるため自動未送信扱いしない。未確定intentを同一IDで照合して安全に解決するまでは送信しない。復元/restart/失敗時に旧DBやデータを破壊しない。実Google API/OAuthは使わない。

## 4. 必須受入テスト（完了の判断基準）
最初に重要なテストを用意し、実SQLite＋実engine＋fake API/SDK HTTPで修正前後を確認。従来のa7ebc83より前のGoogleCalendarSyncServiceTests.csにあった正常Create→Update→Deleteの回帰、別calendar送信、Retry、成功/失敗混在、同形状remote誤リンク防止等のassertionを参照し、新しい明示create fixtureで正常系を復活させる。旧曖昧行の保留テストも保持する。既存テストを減らしたり成功期待を保留期待へ変えるだけでは完了しない。
必須：
1. 本番の通常予定・ToDo作成経路でintent同時保存→正常sync→remote/local各1件、dirty解除、ID/ETag保存。
2. 初回通信成功後応答喪失→repository/engine再作成→GET一致→同一local rowに回復、remote重複なし。
3. remote成功後DB確定失敗→再起動→回復、旧revisionの成功で最新local editを消さない。
4. 409一致/不一致、結果不明404、marker不一致、並行claim、cancel、移動/削除後遅延応答→誤登録/誤紐付け/誤削除なし。
5. pull/410でremoteが先に返る、backup復元、primary alias、別account、duplicate Google ID、旧曖昧行明示承認/取消→安全な結果とtoken/dirty保持。
6. fake SDK HTTPでPOSTの安定ID・marker、GET照合、既存条件付きUpdate/Deleteを確認。
まず1～3を縦方向に実装できるよう作業量を配分し、4～6の安全ゲートを満たすまで本番Createを有効化しない。時間/利用枠不足なら実装と失敗/成功テストを安全な状態で保存し、残る具体的なテスト・関数・入口を報告。資料だけを増やすこと、機能停止を完了扱いすることは禁止。

## 5. 作業管理
- 今回の許可：既存bindingの限定修正、3A-2の利用者解決/重複guard、intentのatomic保存・状態遷移・Create回復、非破壊schema migration、関連する最小UI/テスト。3-way merge・全画面刷新・無関係な依存更新は対象外。
- 既存274件の回帰と追加テスト、Release solution cross-build、git diff --check。失敗の原因を調べ、テストを弱めて通さない。既知のWindows runtime不足やNuGet CLI障害は反復不要。Windows実行/実Google API/OAuth/実ユーザーDB/Actions起動禁止。
- 関連コードの監査は実装と一緒に記録し、基準282ファイルのAUDIT_COVERAGE.csvを実績で更新。未確認のファイルを完了にしない。I-002/005/007、PROJECT_STATUS/TEST_AUDIT等に短く追記。I-004は未解決。管理文書の全面書換え不要。
- A/Bを安全な独立commitとして[skip ci]、可能ならci.skipでrenewal/developへPush。remote SHA確認。main変更/PR merge/release禁止。途中確認不要。
- 最終報告：各slice完了可否、通常新規予定/ToDo同期の復旧可否、旧曖昧行の確認UIと重複guard、成功後応答喪失とDB失敗の再現/回復結果、追加/全テスト件数、cross-build、監査進捗、未解決項目と再開箇所、commit/Push。3Cは次回。
