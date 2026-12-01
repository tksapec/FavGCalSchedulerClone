# Phase 0B：Google Calendar同期監査

## 監査条件

- 対象ブランチ：`renewal/develop`
- 監査対象HEAD：`a50c24bc19a2a86b27d05125bc9a18ca9ca3da73`（開始時）
- 基準main：`ec1ebc34f290ef42844c4c852f7da2057bd3255a`
- 参照指示書：`renewal/instructions` の `fd5df6aa7c821f0398de8f7d5db2222b1b2a1bc5`。開発ブランチにはマージしていない。
- 監査方式：コード、既存モックテスト、Phase 0Aの指摘を照合。Google実アカウント・実データでの試験は未実施。
- Phase 0Aからのコード差分：なし。作業開始時の作業treeはクリーン。リモートSHAは `git ls-remote origin refs/heads/main refs/heads/renewal/develop refs/heads/renewal/instructions` で確認。

## 対象と調査範囲

次のファイルと、同期の呼び出し・永続化・表示境界を確認した。各ファイルの監査状態は `AUDIT_COVERAGE.csv` に記載し、同期関連箇所に限定したものは「部分調査」のままとした。

| 領域 | ファイル・箇所 | 確認した内容 |
|---|---|---|
| 同期オーケストレーション | `FavGCalSchedulerClone.App/Services/GoogleCalendarSyncService.cs:121-178, 410-437, 836-980, 995-1137, 1139-1355, 1357-1631` | 初回/差分同期、ページング、計画・適用、競合、410回復、取消し、失敗記録、通常予定と例外のPush |
| API境界 | `FavGCalSchedulerClone.App/Services/GoogleCalendarApi.cs:37-51, 97-172`; `IGoogleCalendarApi.cs` | OAuth識別子、Insert/Update/Delete、ETag、一覧・Instancesページング、APIクライアント境界 |
| マッピング・変更追跡 | `GoogleEventMapper.cs`; `EventDirtyFieldTracker.cs:5-84`; `TodoReminderPolicy.cs` | Google↔ローカル項目、dirty field、ToDo通知ポリシー |
| 永続化 | `CalendarRepository.cs:553-665, 797-890, 912-924, 1189-1198`; `CalendarRepositoryAtomicWriter.cs` | PullのCAS、Push後のdirty解除、syncToken・410回復マーカー、Google ID検索/index、atomic event write |
| 呼び出し・排他 | `MainViewModel.Sync.cs:17-110, 181-231, 234-377, 380-430`; `MainViewModel.CalendarNavigation.cs:93-143`; `MainViewModel.Todo.cs`; `MainViewModel.BackupRestore.cs` | 手動プレビュー、自動/ローカル変更同期、再入、編集・ToDo・移動・復元との排他、アカウント整合性チェック |
| 同期状態とUI | `SyncDiagnostics.cs`; `SyncViewModel.cs`; `Views/Dialogs/SyncDialogs.cs` | 失敗・未同期表示、診断保存内容、手動同期プレビュー |
| 既存テスト | `GoogleCalendarSyncServiceTests.cs`; `InitialSyncRecurrenceWindowRegressionTests.cs`; `SyncPullEditRaceRegressionTests.cs`; `SyncEditRaceRegressionTests.cs`; `SyncCalendarMoveRaceRegressionTests.cs`; `SyncConcurrentEditClassificationRegressionTests.cs`; `SyncTodoCleanupEditRaceRegressionTests.cs`; `RecurrenceExceptionRecoveryRegressionTests.cs`; `GoogleCalendarIdentityRegressionTests.cs`; `AutomaticSyncRerunRegressionTests.cs`; `SyncOperationGateTests.cs`; `SyncDiagnosticsResilienceTests.cs`; `SyncDialogUiRegressionTests.cs` | テスト名と実際のアサーションを確認。実行は行っていない。 |

`GoogleCalendarSyncService` は約2,073行で、計画・API呼出し・競合・繰り返し例外・ToDo通知・診断・トークン回復が同一クラスに集まる。リポジトリも同期関連以外の責務を含むため、Phase 0Cで全体を再監査する。

## 同期状態と永続化境界

```text
ローカルdirty行 / 設定スナップショット
        │
        ├─ ResolveTargetCalendarIds：カレンダー単位に同期
        ├─ Google events.list：syncTokenなし=全件、あり=差分。ページを全取得
        ├─ 410：sync token削除＋回復開始時刻を記録 → tokenなし全件取得
        ├─ ETag比較・競合ポリシーでSyncPlan作成
        │      ├─ Push: insert / get→If-Match update / delete
        │      └─ Pull: CAS付きUpsert。未取得/dirty変更時は適用を拒否
        ├─ 行単位のSQLite更新、またはpush成功後のMarkSynced(CAS)
        └─ 全ページ・全処理成功時にsyncToken保存。410回復では同一DB transactionで
           古いclean Google行を整理して新トークンを保存
```

これはサービス全体の原子的トランザクションではない。Pullはページ内の予定を逐次反映した後に次ページへ進む。後続ページの失敗・取消しで既反映行が残ることがあるが、通常の差分同期では旧トークンが残るため再取得できる。410回復中はトークンを先にnullにし、全件取得完了まで新トークンを保存しない。Pushもリモート成功とSQLite更新が別操作である。

| 状態/境界 | 実装挙動 | 既存保護と残る点 |
|---|---|---|
| 初回・差分取得 | `LoadRemoteDeltaAsync` は `ShowDeleted=true`, `SingleEvents=false`, 最大2500件、全ページを読む。最終ページだけの `NextSyncToken` を使う。APIアダプターはsyncToken付きでtimeMin/timeMaxを送らない。 | 初回・差分の検索条件とページングをテストで確認。 |
| 410 recovery | 通常同期は410を捕捉し、tokenを消して全件再取得。全ページ成功後、Repositoryがdirtyでない既存Google予定のうち回復開始前に同期された行を削除し、token保存と回復マーカー削除を同じSQLite transactionで行う。 | `InitialSyncRecurrenceWindowRegressionTests.cs:53-79,119-165` が消失clean行の整理、失敗時保持、dirty/ローカル行保護を確認。明示的な全テーブル消去はせず、ローカル変更と未対応データを保護する実装。 |
| Pull中の編集競合 | `TryUpsertSyncedEventAsync` は予定のID・`UpdatedAt.UtcTicks`を比較し、読み出し後に変わった行を拒否。拒否/skip時はトークンを進めない。 | `SyncPullEditRaceRegressionTests.cs`, `SyncConcurrentEditClassificationRegressionTests.cs` が競合と旧token維持を確認。Pull済みページの一部更新はロールバックされない。 |
| Push中の編集・移動 | `MarkSyncedAsync` はcalendar IDとUpdatedAt一致時にdirtyを解除。移動後の旧カレンダー応答で新しいIDを再関連付けない。 | `SyncEditRaceRegressionTests.cs`, `SyncCalendarMoveRaceRegressionTests.cs` に実挙動アサーションあり。リモート操作とDB反映の間のクラッシュは別問題。 |
| token進行 | `SyncAsync` はそのカレンダーのlookup失敗、操作失敗またはskipがあるとtokenを保存しない。Previewはtokenを永続化しない。Pull専用経路も全ページ完了かつskipなしで保存。 | 失敗・競合時のtoken維持を既存テストで確認。途中ページで処理済みの行は残り、再試行で再適用され得る。 |
| 並行・復元 | ViewModelで`Interlocked`による同期再入抑止/要求再実行とSemaphore gateを使用。復元・バックアップ等の同期データ操作と同期を直列化。 | `SyncOperationGateTests.cs`, `AutomaticSyncRerunRegressionTests.cs` あり。プロセス外・別アプリ実体間のDB排他はこの範囲では未確認。 |

## Phase 0A 指摘 I-001～I-008 の評価

種別は「確認済み挙動」「潜在リスク」「改善提案」に分けた。ソースとモックテストの根拠であり、通信障害等を実環境で再現したという意味ではない。

| ID | 評価・現在の根拠 | 再現条件・影響 | 次の扱い |
|---|---|---|---|
| I-001 | **確認済み挙動・未実機検証**。`GoogleCalendarApi.cs:123-125`のDeleteはIf-Matchを送らない。通常削除`GoogleCalendarSyncService.cs:916-932`、繰り返し例外削除`:1019-1032`の両方がこのAPIを使う。Updateは`:107-120`でETagをIf-Matchとして送る。 | 削除計画後、DELETE直前にGoogle側で編集されると、最新の内容を条件なしで削除し得る。 | 高。条件付き削除APIと412競合処理を一体で設計。 |
| I-002 | **潜在リスク**。Insertは`:97-100`でイベントIDを指定せずPOST。成功後に`:940-942`で返却ID/ETagをローカル保存。永続Outboxまたは再起動後に照合する要求IDは見つからない。 | サーバーが登録した後に応答喪失、またはローカル保存失敗。再試行はGoogle IDが空のまま新規Insertとなり、重複し得る。 | 高。通信成功後応答喪失・DB失敗のテストと、ID制約/409を含む冪等性設計。発生実績は未確認。 |
| I-003 | **確認済み挙動・条件未実機**。通常予定は既存IDでGet/Update中にNotFoundとなると`:954-958`でInsertする。`ResolveNotFoundAction`と既存テストも非削除予定を再作成と扱う。繰り返し例外は`:1044-1047`で404を再送出し、再作成しない。 | 404が対象予定削除だけでなく、カレンダーアクセス喪失等で返る場合にも通常予定の再登録へ進む可能性。 | 高。Google APIの404意味を識別できない場合は自動再作成せず保留/診断する案を比較。通常/例外を別々に検証。 |
| I-004 | **確認済みのポリシー挙動／改善提案**。dirty判定は予定全体の`LastSyncedGoogleEtag`とリモートETag比較（`:1158-1175`）。PreferLocalなら`:962-980`がSummary/Description/Location/日時/色/通知等、全アプリ管理フィールドを代入してPUT。`DirtyFields`で個別フィールドだけに制限しない。 | Googleとローカル双方に差分がある場合、PreferLocalは管理フィールド全体をローカル値で送る。これは設定された全予定単位の優先ポリシーだが、別フィールドのGoogle編集も失う結果になり得る。 | 高。3-way mergeの基準値が現行DBにあるか、フィールド/一体項目ごとに検証。開始/終了・終日・繰り返しを分割マージしない。 |
| I-005 | **確認済みスキーマ挙動**。`CalendarRepository.cs:1191-1194`は`(calendar_id, google_event_id)`の非一意index、`:912-924`の検索は`LIMIT 1`。 | 同一カレンダー・Google IDの重複行が存在すると任意の1行を選び、他方が同期から漏れ得る。現行データに重複があるかは未調査。 | 中、Phase 0Cで重複・NULL・繰返し例外の意味を調査後に制約判断。 |
| I-006 | **確認済み欠落**。APIアダプター`:156-172`はInstancesの最初の応答.Itemsのみ返す。呼び出し元`:1125-1136`は前後1日、`maxResults:20`で一致するoriginalStartを探すが、次ページを取得しない。 | 同じ1日範囲で20件を超え、対象例外が後ページにある場合ID解決失敗。再取得や例外Pushが失敗する可能性。 | 中。ページトークンを含むAPI契約に変更し、21件超・削除例外・時間帯境界を確認。 |
| I-007 | **潜在リスク**。`GoogleCalendarApi.cs:39-44`はOAuth user keyを固定文字列`personal-user`として同一トークン保存先を利用。`MainViewModel.Sync.cs:215-231`の整合性チェックは同期済み予定のGoogleEventId欠落を止めるが、GoogleアカウントIDを予定/同期tokenのキーに束縛しない。 | OAuthで別Googleアカウントへ切り替え、同じcalendar ID（例：`primary`）を使う場合、ローカル関連付け・syncToken・トークンの分離が十分でない可能性。実際の切替経路は未試験。 | 中。Googleアカウント識別、カレンダーID、資格情報の名前空間と切替/再認証を設計。 |
| I-008 | **確認済み情報露出経路**。`GoogleCalendarSyncService.cs:937`のDebug出力に件名・説明・場所・日時・Google ID・calendar IDを含む。診断モデル作成`:1799-1846`も件名、カレンダーID、イベントID、API/例外メッセージ等を保持する。 | DEBUGログ/診断保存が採取・共有されると個人情報を含み得る。実際のログ配置・保持期間・アクセス制御はPhase 0H対象。 | 中。アプリログとユーザー向け診断のデータ最小化、明示的なエクスポート前確認、保持方針を検討。 |

新規に分離して登録する追加指摘：I-016（アプリケーション側の再試行方針/一貫したリトライ可能性表示が確認できない。下記「エラーと再試行」）。既存I-006に対する重複登録は避けた。

## API/繰返し/フィールド上の所見

- `GoogleCalendarSyncService.cs:1357-1411`はevents.listを全ページ列挙し、最終ページのtokenを採用。410時はtoken付き再試行ループを避け、tokenなしで全件回復する。Phase 0Aで確認された「syncTokenなし410抑止」「skip時にtokenを進めない」は維持されている。
- 通常予定のUpdateはGoogleイベントを取得し、最新ETag付き更新を行う。Google管理フィールドは取得したリソースを土台に保持する。既存`GoogleCalendarSyncServiceTests.cs:1094-1139`は参加者/visibility/transparency/attachments/extended properties/conferenceData等を残すアサーションを含む。ただし、未対応の`eventType`固有フィールドや新しいGoogleフィールドについて網羅性はない。
- 繰り返し親取得は`SingleEvents=false`。例外は`originalStartTime`と親Google IDで特定し、`:1125-1136`のInstances検索結果からIDを選ぶ。APIアダプターのページ未処理がI-006。シリーズ分割と複数例外の部分成功は網羅テストを確認できず、後続テスト計画に残す。
- ToDo同期では`:1227-1245`がGoogle通知を無効化する更新を行い、条件付きクライアントならETagを付ける。失敗は予定単位診断にする。ToDoタグ/進捗の全フィールド互換性はPhase 0Dで調査。
- タイトル・時刻・場所一致の`FindExactRemoteMatchAsync` (`:1056-1100`) は存在するが、通常Insert経路から呼び出されない。テスト`:1606-1678,1681以降`は形状一致だけで既存予定へ誤紐付けず、新しいInsertを行うことを確認。したがって「同一内容の遠隔予定を自動採用しない」挙動であり、内容一致は安全な同一性証明ではない。
- Calendar IDはtoken・検索・DB lookupに使われ、`GoogleCalendarSyncServiceTests.cs:890-930`で異なるカレンダーに同じGoogle ID文字列を混同しないことを確認。アカウントIDとの組合せはI-007として残る。

## エラー、再試行、ライフサイクル、UI

`GoogleCalendarSyncService`はキャンセルを通常失敗へ変換せず上位へ伝播する箇所がある（例：`:885-906, 1397-1410, 1617-1628`）。MainViewModelは同期再入を抑止し、非自動の重複要求を後続実行へまとめる（`MainViewModel.Sync.cs:234-377`）。同期サービス呼出しでは明示的なCancellationTokenを渡さず、アプリ終了/スリープ復帰時のキャンセル接続はこの経路で確認できなかった。

APIアダプターは各リクエストを`ExecuteAsync`へ渡すだけで、アプリ独自の共通リトライ/Retry-After/jitter/上限ポリシーは見えない。使用中のGoogle API .NETクライアント内部の自動再試行挙動・既定値までは今回確認していないため、「通信再試行が一切ない」とは断定しない。失敗表示の一部は`:1754-1770`で一律に「再試行可能」と表示され、HTTP statusごとの分類との一貫性を確認できない。I-016として中優先度で記録。

| HTTP/障害 | 現行コードで確認した扱い | 監査上の注意 |
|---|---|---|
| 401/403/429/5xx | 個別の再認証・quota・Retry-After・指数バックオフ分岐はアプリコードから確認できず、一般失敗診断へ流れる。 | Google APIのエラー理由も確認して再試行可能性を分類。下位クライアントの挙動は未確認。 |
| 404 | 通常予定のUpdate/Get後にInsertへ進み得る。例外更新は再作成せず失敗。Deleteの404は既に削除済みとしてローカルclean化。 | 404は対象消失と権限/アクセス問題を区別できないことがあり、通常更新の再作成は要注意。 |
| 409 | Insert衝突を同一操作の再取得・照合で解決する分岐は確認できない。 | 安定IDを採用する場合、409は既存IDの内容/所有権を照合してのみ回復する。 |
| 410 | syncToken付きListでのみ回復full syncを実施。 | 410全てをsyncToken期限切れとみなさず、対象API/理由を限定する必要。現行捕捉はList経路。 |
| 412 | UpdateのIf-Match失敗はPush失敗としてdirtyを保持し、tokenを進めない。 | 独立したユーザー向け競合解決表示と再取得後の選択は未確認。DeleteにはIf-Matchなし。 |
| 切断/timeout/途中ページ | 失敗としてtoken更新を止める。すでに適用済みページ/Push成功は取り消さない。 | 再起動後にInsert再送・部分Pushをどう回復するかOutboxなし。 |

手動プレビューはpush/pull/delete/conflict/errorを示し、キャンセル可能。実行はプレビューからの確認後に行う（`MainViewModel.Sync.cs:27-63`）。診断は実用的だが、未同期・失敗・競合・保留の分類を個別に理解させるUIは詳細な画面操作監査をPhase 0Eに残す。`GoogleCalendarApi.cs:46-51`で生成するCalendarService/クライアントの破棄契約は、呼出し後のdisposeも含めて追跡しきれておらず未確認事項とする。

## 公式仕様とOSS比較

### Google Calendar公式資料

2026-12-01に参照。主張は下記公式資料の該当仕様に限る。

- [Incremental synchronization](https://developers.google.com/workspace/calendar/api/guides/sync)：同期tokenは全ページ取得完了後に保存し、失効時の410ではtokenを破棄して全件再同期する。差分一覧では同一クエリパラメーターを維持する。
- [Versioned resources / ETags](https://developers.google.com/workspace/calendar/api/guides/version-resources)：ETagをIf-Matchに付けた更新・削除で古い版の上書きを検出でき、競合は412になる。
- [API errors](https://developers.google.com/workspace/calendar/api/guides/errors) と [Quotas](https://developers.google.com/workspace/calendar/api/guides/quotas)：quota/一時エラーには指数バックオフ等が必要。404はアクセス不可と存在しないリソースの双方で起こり得るAPI文脈があるため、自動再登録の根拠に単独で使うべきでない。
- [Events resource](https://developers.google.com/workspace/calendar/api/v3/reference/events), [insert](https://developers.google.com/workspace/calendar/api/v3/reference/events/insert), [list](https://developers.google.com/workspace/calendar/api/v3/reference/events/list), [instances](https://developers.google.com/workspace/calendar/api/v3/reference/events/instances), [update](https://developers.google.com/workspace/calendar/api/v3/reference/events/update)：InsertのイベントID指定、一覧/Instancesのページトークン、Updateリソースの意味を今後の冪等性・ページング設計で照合する。今回は実Google API呼出しなし。

### オープンソース比較（設計参考のみ、コード転用なし）

| プロジェクト | 取得した実装根拠 | ライセンス/採否 |
|---|---|---|
| [WinDozCal](https://github.com/tozzilla/WinDozCal) | 取得時HEAD `03221ccdc3e6b66b6a358f91c9d92eab273ba21b`。`src-tauri/src/sync/mod.rs:124-266`とSQLite sync repository/provider境界を確認。Google providerは該当時点で完成同期実装ではなくstub/TODOを含む。 | MITおよびApache-2.0ライセンスファイルを確認。ローカルファースト、同期エンジン/プロバイダー境界の構造のみ参考。Google同期の正しさの根拠にはしない。 |
| [gdata-provider](https://github.com/kewisch/gdata-provider) | 取得時HEAD `eff914999cd6c1f57c02fc6749c89fd973beba18`。`src/background/calendar.js:267-305,357-390,410-498`でETag付きPATCH/DELETE、ページングとsyncToken進行を確認。 | MPL-2.0。動作設計の比較資料に限る。今回コード転用なし。 |

## 再設計の比較と推奨

| 案 | 方式 | 強み | 主なコスト/リスク |
|---|---|---|---|
| A：現方式を段階強化 | Google API/現Repositoryを維持。Delete If-Match、Instances paging、HTTP分類/再試行、挿入回復、診断分類、サービス境界のテストを追加。 | DB移行が小さい。現行の同期token、dirty保護、CAS、競合ポリシーを再利用できる。 | サービス肥大化と同期状態の分散が残る。リモート成功とDB成功の間のクラッシュを永続的に記録しにくい。全予定単位ETag競合の粒度も残る。 |
| B：ローカルファースト＋永続Outbox＋3-way merge | ローカル変更とOutbox操作をSQLite一トランザクションで記録。account/calendar/event単位で安定した操作IDを持ち、再送・結果照合を行う。同期基準スナップショットとremote ETagを保存し、フィールド単位で競合を記録してユーザー解決を支援。 | 応答喪失/再起動後の回復が明示的。Push/Pullの状態遷移、競合、再送がテスト可能。 | DBスキーマ移行、outbox重複/順序/キャンセル、旧データへのsnapshot bootstrap、UI競合解決のコスト。GoogleのイベントID制約・409・権限を考慮した所有権照合が必要。 |

**推奨：Bを最終アーキテクチャ候補とし、移行はAの低リスク対策から段階実施。** 次の設計段階では、現行CalendarRepositoryとdirty trackingを壊さず、スキーマ移行・バックアップ互換性を先に定義する。Outbox導入時は、①ローカル編集＋outbox記録を同一transaction、②アカウント/カレンダー別キー、③リモート更新/削除にETag、④remote成功後ローカル保存失敗を再照合、⑤基準snapshotを使う3-way merge、⑥日時/終日/繰り返し等の不可分グループを明示、⑦410時はclean remote cacheだけを再構築してdirty/outboxを保持、⑧全ページ成功後のみtokenを進行、を必須要件とする。これらは今回の設計提案であり、実装決定/検証済みではない。

## 既存テストの評価と優先検証計画

既存テストは合成データ・fake APIを用いた動作テストが多い。テスト名だけで判定せず、token値、remote fake state、SQLite行、dirty flag、ETag、操作呼出しのアサーションを確認した。今回テスト実行は行っていない（Phase 0Aで既知のWindows Desktop依存制約を反復しない方針）。

| 既存の実証範囲 | ファイル/代表アサーション |
|---|---|
| 初回/差分/410/ページング/token | `GoogleCalendarSyncServiceTests.cs:474-558,692-724`; `InitialSyncRecurrenceWindowRegressionTests.cs:13-165`。fakeの要求token/pageToken、保存token、既存予定の保持/除去をassert。 |
| 参加者等のGoogle管理フィールドを残したUpdate | `GoogleCalendarSyncServiceTests.cs:1094-1139`。更新後のfake eventでフィールド値をassert。 |
| 412相当条件付きUpdate失敗・local dirty維持 | `GoogleCalendarSyncServiceTests.cs:1142-1173`。旧ETag利用/失敗とdirty/token状態をassert。 |
| 通常予定404後のInsert、繰返し例外404の失敗 | `GoogleCalendarSyncServiceTests.cs:1176-1210`; `RecurrenceExceptionRecoveryRegressionTests.cs`。fake呼出しとローカルID/dirtyを確認。 |
| 同期中のPull/Push編集、移動、ToDo通知編集 | `SyncPullEditRaceRegressionTests.cs`, `SyncEditRaceRegressionTests.cs`, `SyncCalendarMoveRaceRegressionTests.cs`, `SyncTodoCleanupEditRaceRegressionTests.cs`。イベント順序をfakeで止めて更新状態をassert。 |
| カレンダーID分離、再入、診断/UI | `GoogleCalendarSyncServiceTests.cs:890-930, 2482-2685`; `AutomaticSyncRerunRegressionTests.cs`; `SyncOperationGateTests.cs`; `SyncDiagnosticsResilienceTests.cs`; `SyncDialogUiRegressionTests.cs`。 |
| タイトル等一致による誤リンク回避 | `GoogleCalendarSyncServiceTests.cs:1606-1705`。remote IDを採用せずInsert操作・新規IDをassert。 |

Fake APIはGoogleサーバーの通信層、認証、quota、切断、ライブラリ内部のリトライを再現しない。また、APIアダプターのEvents.Instances生レスポンスにNextPageTokenがあるときの実際の次要求、If-Match付きDelete、永続障害後の再起動も検証していない。

| 優先 | 追加すべき合成動作テスト | 合格条件 |
|---|---|---|
| P0 | Insert成功後応答喪失、DB書込み例外、アプリ再起動後の再送 | 同一操作の重複eventを作らない、または安全な曖昧状態として保留/診断。 |
| P0 | 通常予定・繰返し例外のDeleteに古いETag、412 | remote更新を消さず、local tombstone/dirtyとtokenを保ち、ユーザーに解決可能な競合を表示。 |
| P0 | 404が削除/権限喪失/移動で起きる場合、通常更新と例外更新 | 意図しない再作成をせず、判別不能は保留。 |
| P0 | 差分複数ページ目のtimeout/失敗、キャンセル、DB失敗 | 新tokenを進めず、既反映分を再適用しても整合。PushはOutbox等で再照合可能。 |
| P0 | dirty local＋remote別フィールド変更の3-way merge、同一フィールド変更、編集対削除 | 独立変更を保持し、同一変更と複合フィールドは競合保存。 |
| P1 | Insert 409・stable client ID・同ID既存イベントの内容/所有者違い | 安全な同一操作のみ採用し、誤リンクしない。 |
| P1 | 410全ページ回復中の失敗/再起動、dirty行・local-only行・削除済み | clean remote cacheのみ更新し、ローカル変更/outboxを失わず、最終tokenを遅延保存。 |
| P1 | 複数カレンダーで同じGoogle ID、同一calendar IDの別アカウント切替 | account+calendarキーでtoken/event/資格情報が混ざらない。 |
| P1 | 繰返し例外21件超、page token複数ページ、originalStartのDST境界、削除例外 | 正しい例外だけを特定し、親・例外・series split部分成功を回復可能にする。 |
| P1 | ToDo Google通知cleanupの412、通信失敗、同時ローカル変更 | ローカル通知設定とdirty fieldsを保ち、Google通知を誤って消さない。 |
| P2 | 401/403 quota/429/5xx・Retry-After、キャンセル、スリープ復帰 | 再試行対象/待機上限を分類し、認証や権限エラーを無限再送しない。 |
| P2 | 参加者、conferenceData、eventType、新規Googleフィールド、タイムゾーン | ローカル所有フィールド更新時にGoogle管理フィールドを保持し、未対応eventTypeは保守的に扱う。 |
| P2 | 診断の保持/エクスポート、UI状態（failed/conflict/pending/retryable） | 機密を最小限にし、失敗と競合と再試行可能性を利用者が区別できる。 |

## 未確認・次Phaseへの境界

- 実Google APIでの通信成功後切断、権限喪失時404、quota/Retry-After、CalendarServiceの実際の自動再試行/破棄は未実施・未確認。
- 現行テストコードは変更・実行していない。Windows依存のCloud制約はPhase 0Aの結果を再利用し、再試行していない。
- Google ID重複の現行DB調査、DBトランザクション/ロック/バックアップ全体、データモデルの日時・繰り返し互換性はPhase 0C/0Dへ引き継ぐ。
- OAuth実アカウント切替、トークン保管、診断ログの保護/保持はPhase 0Hへ引き継ぐ。
- Preview/Diagnosticsの操作性とアクセシビリティはPhase 0Eへ引き継ぐ。
- ファイル単位で全体監査を完了したものではない。`AUDIT_COVERAGE.csv`と`ISSUE_REGISTER.csv`を参照。

## Phase 2B Linux動作検証（2026-12-01）

本番同期実装を`FavGCalSchedulerClone.Application/Services/GoogleCalendarSyncEngine.cs`へ分離し、既存のAppサービス名はApp側の互換facadeで保持した。`ICalendarSyncRepository`をCore portとして定義し、既存SQLite `CalendarRepository`を利用。fake APIおよび本番SQLiteを組み合わせ、既存同期テストと以下のregression sourceをLinuxで実行した: `GoogleCalendarSyncServiceTests`（ViewModelに依存する7件はLinux条件付き除外）、`InitialSyncRecurrenceWindowRegressionTests`、`SyncPullEditRaceRegressionTests`、`SyncEditRaceRegressionTests`、`SyncCalendarMoveRaceRegressionTests`、`SyncConcurrentEditClassificationRegressionTests`、`SyncTodoCleanupEditRaceRegressionTests`、`RecurrenceExceptionRecoveryRegressionTests`。`GoogleCalendarIdentityRegressionTests`はMainViewModelを検証するためWindows側に残した。

`GoogleCalendarClientAdapter`はInfrastructureへ分離し、Google SDK `CalendarService`を実際に使うfake `HttpClientFactory` testを追加。PUT URL、`If-Match`値、gzip圧縮を解いたJSON bodyを確認した。通信先はテストhandlerのみでOAuthやGoogleへの外部通信はない。Linux Core.Testsは247 passed/0 failed/0 skipped。Solution Release cross-buildは0 warning/0 errorで、Windows test assemblyもコンパイルできた。

Phase 2Bは既存挙動を変更せずテスト可能にした段階であり、確認された未修正経路も残る。通常予定UpdateのNotFound時にInsertへ進み、公開テスト`ResolveNotFoundAction_RecreatesRemoteForLocalEdit`もこの挙動を期待している（I-003、2Cで修正対象）。例外UpdateのNotFoundは再作成しないregression testがある。現行API adapterのInstancesはまだ1ページしか取得せず、条件付きDeleteもまだ未実装（2C対象）。Insert曖昧結果/I-002とfield overwrite/I-004は今回の分離では解消していない。


## Phase 2C対策と検証（2026-12-01）

### I-001 条件付き削除・更新

Google公式の[resource version/conditional modification guide](https://developers.google.com/workspace/calendar/api/guides/version-resources)は取得済みETagを`If-Match`に渡したUpdate/Deleteを条件付き変更として定義し、版不一致をHTTP 412として扱う。通常予定・recurrence exception削除は`GoogleCalendarSyncEngine`の共通helperから`IConditionalGoogleCalendarClient.DeleteEventConditionallyAsync`を通じ実行し、Etagは実行計画のremote event版を優先し、そのremote snapshotがない場合はlocal `LastSyncedGoogleEtag`を使用する。ETag欠落またはconditional操作を提供しないclientでは例外を記録して保留。無条件Deleteへのfallbackはない。Google SDK adapterはEvents.Delete requestへ`If-Match`を設定。

条件付きUpdateの旧fallback（conditional client以外は無条件Update）も除去し、missing ETag/nonconditional clientは保留。Google ToDo reminder cleanupも同じconditional helperを使用。412は失敗診断`PreconditionFailed`に分類し、failed countとconflict count双方へ反映。dirty/tombstoneを同期済みにせず、同期計画が失敗するためsyncTokenも進めない。

通常予定/例外の条件付き削除成功、ETag欠落、412、delete 404の合成SQLiteテスト、Google SDK fake HTTPによるDELETE path/method/If-Matchを確認。Delete 404は一律成功にしない。Google remote Eventのstatusが明示的`cancelled`としてplanに含まれる場合は既削除確認としてlocal tombstoneを同期済み化できる。

### I-003 既存IDの404自動再作成

`PushNormalEventAsync`のNotFound catch→Insertを除去。Google event IDを持つローカル編集のGet/Updateが404なら診断失敗で保留し、remote identity、ローカル本文/dirty、tokenを保持する。新規ローカル（Google IDなし）のInsert branchは維持。Recurring exception 404も既存どおり再送出されて再作成しない。削除ではAPIの404だけを根拠に成功扱いしない。明示的remote `cancelled`は別の確定情報として扱う。

Fake APIでGet 404、Get成功後Update 404、conditional Delete 404を検証。Insert呼出しなし、既存ID/dirty state/local title/token維持を確認。公開の`ResolveNotFoundAction` testも通常/削除とも`HoldForResolution`へ変更。Google公式[API errors guide](https://developers.google.com/workspace/calendar/api/guides/errors)が区別するHTTP status/error bodyのうち、本testは404をsyntheticで返す。実環境の404が削除/権限/移動のどれかを示すかは本Cloud testでは確認していない。

### I-006 Instances pages

公式[Events: instances reference](https://developers.google.com/workspace/calendar/api/v3/reference/events/instances)は`maxResults`単位のresult pageと`nextPageToken`を定義し、[pagination guide](https://developers.google.com/workspace/calendar/api/guides/pagination)は同じrequestに返却tokenを付けて後続ページを取得するよう説明する。Infrastructure adapterはtimeMin/timeMax/showDeleted/maxResultsを各requestで維持し、`pageToken`を順に渡し、全itemを集約。返却tokenの循環/再利用は例外として停止、cancellationは各requestへ伝播する。

Google SDK fake HTTPで2ページ目、empty/repeated-token path、filter継続を検証。本番SQLiteと同期engineを用いるテストでは2ページ目にある正しいrecurrence exception IDを解決し、そのeventだけを条件付きUpdateする。Page token loopを無限待機しない。Google API実データ、DST/終日/削除例外の実環境結果は未検証。

### I-008 Debug出力の縮小

同期Debug outputからtitle/description/location/date-time/Google event ID/calendar ID/local event IDを取り除いた。aggregate request/update countsだけを残す。保存されるユーザー向けsync diagnosticsにはtitle/calendar/ID/error textが引き続き含まれ、アクセス/保持/エクスポート運用の見直しはPhase 0Hに残す。実ログ採取は行っていない。

Phase 2C終了時のLinux suiteは258 passed/0 failed/0 skipped、Solution Release cross-build 0 warning/0 error。SQLite schema/SQL/migrationは変更していない。I-002 ambiguous Insert recovery/outboxとI-004 field-level 3-way mergeは未解決。


## Phase 3A〜3C差分（2026-12-01）

### Phase 3A部分基盤

対象開始HEAD `d7447ebd463d47e6d1d006aa47c399f8a3614482`。`FavGCalSchedulerClone.App/Services/CalendarRepository.cs`にschema version checkとv0→v1 transactionを追加。`PRAGMA user_version`が現在versionより大きい時、journal mode/schema変更より前に拒否する。v0では現行legacy migrationに加え、`sync_create_operations`と`sync_event_snapshots`を作りversionを確定する。既存eventsのGoogle ID/ETag/dirty/tombstone/recurrence/time/reminder列を書き換えない。将来version testとmigration failure rollback testを合成SQLiteで確認。

新規`Models/SyncPersistenceModels.cs`、`Repositories/ISyncOperationRepository.cs`がCreate intent/stateおよびschema-version付きremote field snapshotを定義。`SaveNewEventWithCreateOperationAsync`は新規local eventと未binding `PendingBinding` operationを一transactionで保存し、operation marker unique制約エラー時のtransaction rollbackを確認。更新時はoperation ID/marker/local event/revision/created+updated timestampのCASを使い、null bindingは一度埋められるが異なるaccount/calendar値へは差替えられない。operationにはOAuth token/credential fieldを持たない。Snapshot PKはlocal event/account binding/calendar/remote eventのcomposite key。

### 安全ゲート評価

この基盤は未接続。現行UI create call sitesはatomic APIを呼ばず、engineはoperation tableを参照しない。既存DBにbindingを確認させるUI/設定もなく、Google API `calendarList.primary`の実IDを使ったaccount切替・primary alias guardも未実装。旧dirty/unbound rowsをambiguousとして分類・明示解決する導線とGoogle ID重複diagnostics/holdもない。従ってPhase 3Aは**部分完了**であり、Phase 3Bのproduction Create変更およびPhase 3C merge pathを開始しない。3Aのschema migrationだけで既存の行や同期処理を削除/無効化していない。

3Bで必要なstable remote ID/private marker・成功後応答喪失/409/404照合・pull/410/restore対応、3Cのfield-level merge/legacy snapshot bootstrap/unsupported field holdはいずれも未実装。I-002/I-004は未解決。I-005 duplicate mapping、I-007 OAuth固定user keyも未解決。

現行作業tree tests: `./scripts/cloud-env.sh test` 265 passed/0 failed/0 skipped（Phase 2C baseline 258に7追加）。Solution Release cross-build 0 warning/0 error。全テストはsynthetic SQLite、Google API/OAuth/実ユーザーDBなし。
