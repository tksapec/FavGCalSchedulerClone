# Phase 3A残作業～3B：アカウント安全ガード・旧データ確認・新規登録の冪等化

COMMON.mdおよびPHASE-3A-3C.mdを参照する。ただし今回は以下を優先し、3Cのmerge本番適用は対象外。原則GPT-6 Luna・軽、必要時のみ中。上位モデルは明示許可なしに使わない。モデルを確認できない場合は断定しない。3A-1、3A-2、3Bを連続実施し、途中確認は不要。全体設計の再作成や既存265件の個別再調査は不要。

## 1. 基準・実装状況
開発 renewal/develop、開始HEAD 56abcb0842f48e20cc0639ab937ecc210e34e907、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時にリモート、作業ツリー、AGENTS.mdを確認。指示書ブランチは参照のみ。
前回はschema version 1、sync_create_operations、sync_event_snapshots、ISyncOperationRepository、SaveNewEventWithCreateOperationAsync、TryUpdateSyncCreateOperationAsyncを実装済み。265 Linux tests成功、Release cross-build成功。ただし本番未接続。既存実装を活用し、台帳やschemaを作り直さない。I-002/004/005/007未解決。
公式仕様：CalendarList.get("primary")で現在認証ユーザーの主カレンダーを参照可能。返却された実IDは照合ガードとして利用できるが、不変のGoogle account subjectとはみなさない。新たなOAuth scopeは今回原則追加しない。
https://developers.google.com/workspace/calendar/api/v3/reference/calendarList/get
https://developers.google.com/workspace/calendar/api/v3/reference/calendarList
https://developers.google.com/workspace/calendar/api/v3/reference/events/insert
https://developers.google.com/workspace/calendar/api/guides/extended-properties
https://developers.google.com/workspace/calendar/api/guides/errors
Google実API・OAuth認証は実行せず、fake SDK HTTPと実SQLiteで検証。

## 2. 3A-1：単一DB・単一アカウントの紐付け安全ガード
今回は多アカウント対応を作らず、既存DBに対する単一アカウントの誤同期防止を実装する。
- GoogleCalendarClientAdapterにCalendarList.Get("primary")等の読み取り専用照合を追加し、実primary IDとPrimary情報を取得・検証。空、alias文字列、矛盾、取得失敗は照合不能。GoogleCalendarInfo/port変更は最小限。同期に使用する同一clientで照合し、別のclient/古いcacheの結果を使い回さない。
- DBに永続binding ID、確認済み実primary ID、確認状態を保存（既存settingsの専用keyでも可）。初回のみ、現在のDBと候補アカウントを既存設定画面または同期センターで明示確認する。確認前はローカル編集・閲覧可能、Googleイベントの読み書き/ローカルへの同期反映/token更新は禁止。候補取得の読み取りは可。自動同期から確認なしにbindingしない。キャンセル時もデータ保持。初回承認はアカウント対応の確認であり、旧dirty行のCreate承認とは別。
- 同期/preview/retry/通知metadata更新/手動解決/取得等すべての実入口を棚卸しし、共通guardでアカウント不一致・不明時にイベント操作/DB同期反映を防止。primaryと実IDを同一identityとして扱う一方、既存calendar_idを無断書換えしない。共有calendarのIDをアカウント識別に使わない。既存bindingを自動上書きしない。OAuth再認証/クリア/設定変更/restoreで必要な再確認を要求し、別アカウント移行は新規DB等の別工程として保留。バックアップ復元後のbinding/操作台帳は現在の認証を照合し、復元操作の再送を自動承認しない。
- 既存のMainViewModel.Syncと設定/同期ダイアログのコールバックを利用して最小限の実用的UIを作る。アカウント候補、確認/キャンセル、保留理由と再確認方法を日本語表示。一般ユーザーにDBを手編集させない。認証情報をログに出さない。Windows UI実行は未検証とし、純.NET判断・viewmodel可能範囲・cross-buildを確認。
- テストfixtureはfake primaryを明示し、binding承認のあるfixtureとないfixtureを区別する。本番でguardを無効化するテスト用分岐や「fakeなら常に許可」を禁止。既存テストの期待を無意味に緩めない。未承認、確認拒否、承認、再起動、別primary、空/取得失敗、primary alias、共有calendar、復元、token/remote書込みゼロを実SQLiteとfakeで検証。
完了条件：実際の同期入口がguardされ、ユーザーが確認可能、既存予定/dirty/token保持。後続工程未完成なら個別の安全な機能は保存してよいが、Create経路の不完全な有効化はしない。

## 3. 3A-2：旧データの曖昧性と重複remote IDの解決
- version 0/1から移行された既存のremote IDなしdirty行（通常予定/シリーズmaster、例外は別契約）を、確実な新規保存に由来する永続intentと区別する。作成日時やタイトル等から未送信と推測しない。アカウント承認だけでCreate許可しない。旧行は「登録状況不明」と表示して保留。既存IDありの行を無条件に旧新規扱いしない。
- 旧曖昧行の解決を同期センター等で可能にする。利用者がGoogle側に登録済みでないことを確認し明示的に「新規として登録」を選択した場合のみ、CAS付きtransactionでintentを作成する。対応済みのremote IDを明示指定する機能は、正しいcalendar/権限/IDの読み取り検証と既存対応の重複検査が安全に成立する場合のみ実装可。無理なら保留継続と理由・解決方法を表示する。自動類似マッチ・既存行の削除は禁止。解除のない黙った永久保留にしない。
- canonical calendar identity（primary aliasを含む）とGoogle event ID単位で重複ローカル行、操作台帳の重複/孤児を検出し、対象を保留・診断。違うcalendarの同一IDを誤って重複扱いしない。既存BuildSyncPlanのToDictionary例外、LIMIT 1による曖昧な選択、pull/upsert/deleteでの誤関連付けを防止。対象calendarのtokenを不当に進めず、他calendarを可能な範囲で継続。単なる全データ消去やunique index強制適用は禁止。
- 保留の診断は件数・理由・解決操作を明確にし、同一エラーを繰返し記録しすぎない。Previewはユーザーが解決するまでは読み取りのみ。旧データ保全と新規登録明示確認をテストする。
- 変更対象：existing schema migration、atomic writer、save/edit/duplicate/import/recurrence master/series split/undo/moveの入口を追跡し、本当に新規作成した行を一貫したrepository境界でintentと同transactionに保存できるようにする。CSV/FavGCalScheduler import等、元データにremote存在可能性がある入口は単純な新規作成と区別する。通常予定の新規create、bulk save、再編集、取消/移動/削除を試験。未対応の入口は安全に保留し、旧IDなしInsertへのfallbackを禁止。全体の機能を黙って失わせない。
完了条件：明示確認済み新規と曖昧旧行を区別、intentとイベントが原子的、曖昧行/重複が誤同期されずユーザーから確認できる。各条件をLinux動作テストで検証、UI cross-build。3A-1/2をそれぞれ独立commit。

## 4. 3B：安定IDを使うCreateと障害復旧（3A gate成立後）
前指示PHASE-3A-3C.mdの3Bを適用するが、今回は通常予定の新規Createから優先し、シリーズmaster・移動・複製等は同じ安全契約が成立する範囲で対応。未対応を無条件で旧Insertへ戻さない。
- 既存operation_id/markerを再利用し、初回送信前にremote IDを永続化（lowercase Guid N等、Google ID制約5～1024文字・a-v/0-9）。アカウントと実calendar bindingを固定。private extendedPropertiesのアプリ固有keyを使用し、ID/marker/identityを確認。成功応答のID/markerも検証。409はGETで照合し、一致時のみ回復。衝突検出がGoogle側で絶対保証されないためexactly-onceを主張しない。
- SQLite側で不変payload・revision・identityと送信開始をtransaction/CASで確定し、HTTPはtransaction外で実行。未送信Readyと一度でも送信開始したInFlight/OutcomeUnknown/Heldを区別し、結果不明のHeldからReadyへ戻してpayloadを再作成しない。現TryUpdateSyncCreateOperationAsyncはHeld→Readyを許しReadyではpayload変更可、remote ID必須や単調更新時刻も十分か確認。送信履歴を消せない状態遷移、安定remote ID、payload freeze、同一operationの並行claim防止、単調なCAS versionを実装（必要なschema v1→v2等は非破壊migration）。
- 送信成功後の応答喪失・DB書込み失敗・cancel/kill/restartは結果不明を保持。GET一致で回復、404/権限/取消/marker欠落・不一致など判別不能はholdし、別IDで自動Createしない。同一ID再送も公式仕様/証拠から安全と判断できないケースは利用者確認に委ねる。HTTPエラー分類と有限再試行。Google SDKの内部retry契約は必要な箇所のみ確認し未確認は明記。
- Create成功のremote ID/ETag/operation state/必要なsnapshot/dirty更新を原子的に確定するrepository APIを追加。現SaveSyncEventSnapshotAsyncは単独upsertのため、単純に別呼出しを並べて完了としない。旧revisionで最新編集をcleanにしない。編集/削除/移動/undo/hard-deleteによる遅延成功は安全に照合、必要なら孤児保留。未確定operationに対応するremoteがpull/410/full syncで先に見つかった場合も、重複local行を作らず所有権確認と同一transactionで回復する。復元された古い台帳の自動再送を防ぐ。Previewは意図保存やstate変更なし。
- 先に必要な失敗テストを作成し、実SQLite+fake API/SDK HTTPで、登録成功後応答喪失、DB確定失敗、再起動、409一致/不一致、結果不明404、pull先行、並行claim/再編集/移動/削除、旧バックアップ復元、binding不一致、安定ID/marker/body/件数をassertする。送信回数だけでなく実DB row数と状態も確認。未検証のケースを実装済みと混同しない。
3B完了条件：実際のAppが利用するengineのCreate経路が永続intentを使い、回復/保留の実動作試験に成功。3A gate未達なら本番有効化不可。安全な純ロジック・repo/API試験を先に作ってもよいが、I-002を解決済みとしない。I-004の3-way mergeは今回未着手（snapshot基盤を利用する次工程）。

## 5. 効率・監査・保存
- 上記の機能実装とテストを優先。既存監査文書を再作成しない。変更対象と関連する未調査/部分調査の実コードを読み、基準282件の台帳（現30完了/90部分/162未調査）を実績に合わせて更新する。新規ソースは別管理。全監査は未完了のまま。実装と監査で進捗が変わらない場合は理由を明記。
- 各sliceで対象テスト、最後にLinux全suite、Release cross-build、git diff --check、migration/backup/rollbackと依存方向のレビュー。旧265件を保持し必要な期待値変更は理由を記録。Windows実行不能やNuGet CLI内部例外を繰返さない。
- 作業制限が近ければ最小の完成sliceをcommitし、再開点・未達項目・対象ファイルを記録。無理な一括実装や安全ゲート緩和は禁止。3A-1/3A-2/3Bを独立commit、[skip ci]と可能ならci.skip付きPush、remote SHA確認。main変更、PR merge、release、Actions起動、実ユーザーDB/Google API/OAuth使用禁止。
- 報告：各slice完了可否、binding/旧行/重複の実装とUI導線、Create有効化範囲・未達条件、実テスト数/失敗/skip、回帰・build、監査件数、I-002/004/005/007状態、commit/Push、次回再開点。今回は3Cの本番適用、UI全面刷新、検索刷新には進まない。
