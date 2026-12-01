# Phase 3A～3C：永続同期操作・重複登録防止・安全なフィールド単位マージ

COMMON.mdを適用。原則GPT-6 Luna・軽、必要時のみ中。上位モデルはユーザーの明示許可なしに使用しない。選択・確認不能ならユーザー設定に従う。3工程を連続実施し、途中確認不要。前工程の安全ゲートを満たした範囲で次へ進み、失敗した場合は成功済み成果を保存する。

## 1. 基準・目的
開発 renewal/develop、開始基準 d7447ebd463d47e6d1d006aa47c399f8a3614482、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。リモート・作業ツリー・AGENTS.mdを確認、指示書は参照のみ。
現状：Core/Application/Infrastructure/Appの依存分離、Linux 258件成功、Release cross-build成功。I-001/003/006修正済み、I-008 Debug縮小済み（永続診断は残る）。I-002/004が未解決。静的監査は30完了/90部分/162未調査、基準282。全体設計は暫定。今回は以下の限定実装を許可。
GoogleCalendarSyncEngine.cs: 新規InsertはID未指定でMarkSyncedAsyncが別操作。BuildSyncPlanはGoogle IDで照合、既存ETagと比較し予定全体で優先。ApplyAppOwnedFieldsは全管理フィールド上書き。CalendarRepository.MarkSyncedAsyncは更新時刻のCASでdirty保持する一方、同calendarならremote ID/ETagを保存する。これらの契約、競合、移動、Retry/Preview/手動解決/通知cleanup/410を実コード・テストで追跡する。
公式仕様（該当箇所のみ確認、引用URL記録）：
https://developers.google.com/workspace/calendar/api/v3/reference/events/insert
https://developers.google.com/workspace/calendar/api/guides/extended-properties
https://developers.google.com/workspace/calendar/api/guides/errors
https://developers.google.com/workspace/calendar/api/guides/version-resources
https://developers.google.com/workspace/calendar/api/guides/sync
https://developers.google.com/workspace/calendar/api/v3/reference/calendarList
Google IDはbase32hex文字・長さ制約、分散系で衝突検出を保証しない旨を確認。409を成功とみなさず所有権照合を必須とする。実APIを使わない。

## 2. Phase 3A：非破壊的な永続同期基盤（I-002/I-005/I-007の前提）
- SQLiteに明示的なschema versionと、必要最小限の永続操作台帳（Outboxの第一段階：Create intent）、同期基準snapshotの保存領域を追加。既存events/settings/tags・ID・Google ID・ETag・dirty・recurrence・通知・日時・設定は変更/削除しない。旧スキーマからのmigrationをtransaction内で実施、失敗時rollback、再実行可能にする。未知の新schemaは誤って初期化せず安全に拒否。既存DBの検証・バックアップ・復元の契約、旧版に戻す際は事前backupへ戻す方式を文書化（旧版で新DBを開いて同期して安全とは断定しない）。
- 操作IDは永続・不変。アカウント境界、実calendar ID、local event ID、revision、remote ID、操作種別、状態（未送信/送信結果不明/確定/保留等）、送信payloadまたは必要な不変情報、診断、更新時刻を設計する。機密・トークンを操作台帳に入れない。再送対象の識別子と送信意図を同一transactionで保存し、ネットワークをSQLite transaction内で待たない。操作は通常予定の新規Createから段階導入し、汎用Outbox全機能完成と称さない。ローカル新規イベント保存とintentをatomicに作る方法を優先。アカウント未確定/オフライン時のintentを後で安全にbindingする契約を定義する。少なくとも初回HTTP前にCAS付きtransactionで永続化する。
- 既存DBの未同期/未紐付け行には旧版でInsert成功済みだが応答を失った可能性があり、無条件で新規送信対象としない。履歴から判別できないものは曖昧として明示保留、利用者が確認後に既存対応付けまたは真の新規として明示再開できる設計。今回、移行済み既存dirty行を黙って同期不能にするだけの変更も不可。必要なら既存同期センターの最小限の状態/解決導線を追加（外観全面刷新は後続）。既存IDと旧データを維持し、タイトル/時刻一致だけで対応付けない。
- アカウント境界：固定personal-userや文字列primaryを一意なGoogleアカウントと扱わない。現在の権限で取得可能な実primary calendar ID（CalendarList.primary/id）を識別のガード候補とし、真の不変account IDと断定しない。既存認証/DPAPI/スコープをむやみに変更しない。既存DBと初回bindingはユーザーの明示確認が必要（legacy remote stateを勝手に新アカウントへ帰属させない）。binding不明/不一致/取得失敗時は書込み・token更新・回復・削除を保留し診断、ローカル編集は保持。実calendar IDとprimary aliasの同一性、共有calendar、認証切替、復元後のbindingを検討。今回は単一アカウントの安全なbinding/不一致検出を最低目標とし、複数アカウントUI・全DB移行を強行しない。必要なら段階フラグ（未有効化）を設け、実際に有効化されていない機能を修正完了扱いにしない。
- 既存(calendar_id,google_event_id)の重複を合成DBで検出。重複や孤児の診断・対象同期保留を優先し、自動削除/merge/一意制約でmigration失敗させない。BuildSyncPlan.ToDictionaryによる曖昧な対応の失敗も確認。既存データで重複が存在するとは断定しない。
- 実SQLiteで旧fixtureの移行、内容/件数/dirty/ETag/recurrence/設定維持、失敗注入、再実行、schema version、backup/restore、同時編集、binding不一致・不明時のリモート操作ゼロ、曖昧なIDを検証。復元された古い操作台帳が未確認のまま再送されないこと。migration/backupの失敗で旧DBを破壊しない。
完了：安全なmigrationと操作台帳、適切なidentity guardの実装/検証、旧機能互換・テスト成功。必要なbinding/旧データ解決が未完成なら3Bの本番有効化は行わない。独立commit。

## 3. Phase 3B：I-002 新規登録の冪等性と障害復旧
3Aの前提が成立した範囲で実施。通常予定（新規シリーズmasterを含むかは検証して決定）のCreateを対象とし、recurrence exceptionは既存の解決経路を維持。移動・複製・再作成を単純な同一Createと混同しない。
- operationごとにGoogle event IDに使用可能な十分な乱数の安定ID（例：lowercase Guid N形式）を初回送信前に生成・永続化。再送時にIDを再生成しない。private extendedPropertiesにアプリ固有のopaque operation markerを付け、他アプリの既存extended propertiesや個人情報を破壊/追加しない。markerは認証証明ではないため、binding/実calendar/ID/marker/操作状態を合わせて照合する。成功応答のIDやmarkerが不正・不足する場合も安全に保留。Googleの衝突検出保証はないので絶対的なexactly-onceと主張しない。
- timeout/通信切断/cancel/5xx/DB失敗/プロセス再起動では送信済みか不明な状態を永続保持し、同じIDをGETで照合。409でも同じ照合を行う。remoteが一致すれば既存操作の成功を確定し、remoteの独立編集と最新local編集を失わない。marker不一致・欠落、cancelled、権限エラー、判別不能な404は保留。安全に未作成と判断できる場合のみ同一IDで再試行（回復時404を必ず未作成と断定しない）。明示的な未送信と送信結果不明を区別。再試行の上限/分類、ユーザーの再確認を定義。新しいIDで自動再Insertしない。
- Pull/差分/全件/410回復で、未確定Createに対応するremoteを別ローカル行として取り込まない。台帳のoperationから照合し、既存local rowへ関連付け、誤対応時はhold。remote ID・ETag・操作確定・基準snapshot・dirty/CASの更新を整合するtransactionで確定する。MarkSyncedAsyncの単なる後付けだけで解決済みとしない。古いrevisionの成功で新しい編集をcleanにしない。移動/削除/Undo/hard delete後に遅延成功したremoteは孤児として安全な診断・回復可能にし、自動誤削除や新規登録をしない。previewはHTTP書込み・intent永続化・token変更なし。
- DB backupを復元した場合、既存Google eventとの対応や未確定operationを再照合し、旧版の保存内容で無条件上書き/再送しない。restore/restart、連続同期、複数calendar、別account/primary alias、手動Retry、同じ件名の他予定、重複ローカル行も検証する。
- 実SQLite＋fake API/SDK HTTPで、成功後応答喪失、DB commit失敗、再起動（repository/engine再作成）、409一致/不一致、GET 404/権限/取消、pull先行、同期中編集/移動/削除、backup復元、marker破損を再現。旧コード相当で重複するテストを先に作る。remote insert数と実DB行数、dirty/revision/token、operation state、ID/marker、HTTP bodyをassertする。実環境の挙動は未確認とする。
完了：新規登録の未確定結果を保持・安全に復旧/保留でき、上記合成回帰に成功。安全ゲート未達なら本番経路を有効化しない。独立commit。

## 4. Phase 3C：I-004 同期基準snapshot・3-way mergeの先行実装
3A/3Bの契約とテストが成立してから進む。全面的な競合解決UIや全イベント種別対応は今回は不要。実用可能な通常予定の安全な範囲に絞る。
- 最終同期成功時の実remote管理対象フィールド、ETag、identity、snapshot schema/versionを保存。clean pull、成功したcreate/update、手動解決で正しい同期基準を保存し、localの最新編集と混同しない。成功後のローカル保存はCAS＋transaction、次のlocal revisionを再baseする。DB失敗・古いplan・restoreで基準が食い違う場合に自動mergeしない。ETag一致と基準snapshotの意味を検証する。legacy dirtyでsnapshotがない場合は勝手にlocalまたは最新remoteをbaseとみなさない。安全なbootstrap（clean pullまたは既知ETag一致からの正当な基準取得、検証できなければhold）を実装する。
- 比較対象：Title/Description/Location/Color、開始終了/終日/zoneの不可分グループ、recurrence/exception/original identity、reminder local/Googleの所有権とToDo marker、削除/移動/unsupported event type。null/空文字、日付・instant・offset/zone、通知既定値・配列、Google側が正規化した結果を定義。Google管理のattendees/conference/extendedProperties等を保持。別々の変更は統合、同一の変更は競合不要、同一項目の異なる変更・削除対編集・identity/複合項目の矛盾は保留。ToDo markerを含むタイトル/説明等を独立扱いして破壊しない。まず独立性を保証できる通常予定の単純フィールドで実装、日時/繰返し/通知等は安全に保留して後続対応してもよい。
- 既存SkipLocalDirty/PreferLocal/PreferGoogleの意味が変わる場合は仕様と既存UI表示を整合させ、明示優先を黙って破棄しない。非競合の変更は保持し、競合する項目にのみ優先を適用する案を比較。少なくとも既定ポリシーで真の競合を無言で上書きしない。未知/非対応は自動統合しない。同期センターの最小限の診断・状態表示は許可。詳細な解決画面は後続。
- 同期計画、preview、実行、retry、410、remote取得経路すべてで適用可能範囲を統一。ETag付き操作とremote管理フィールド保持、local CAS、token据え置きを維持。未統合時に現行の全項目上書きへ黙ってfallbackしない。必要なら機能フラグを安全側の既定にし、限定対応の有効化条件を明確にする。
- 独立フィールド両変更、同一値、真の競合、複合項目、legacy基準欠落、remote削除、412、同時local編集、DB commit失敗、snapshot stale、account/calendar別、410/backup復元、ToDo通知cleanupと既存Google管理項目の保持を実SQLite+fake APIで検証。純merge関数は表形式テストで確認。remote payloadと最終local、snapshot、ETag、dirty、tokenをassert。
完了：有効化した範囲で安全にmerge・保留でき、回帰成功。前提不足ならsnapshot/純mergeの安全な基盤まで保存し、I-004未解決の範囲を明示する。独立commit。

## 5. 継続監査・検証・保存
- 変更対象と基準版を実際に監査し、基準282件のAUDIT_COVERAGE.csvを更新。未調査App/テストを優先し余力で小バッチ読解。新規/変更版は別管理。I-002/004/005/007の現在のApplication/Infrastructureパス・行番号、実装/実測/残課題を更新。I-001/003の安全性も維持。全監査完了とはしない。管理文書の重複と古い現行状態を整理。
- 各sliceの回帰、最終Linux全suite（前回258件を基準に既存テスト保持と追加数）、Release solution cross-build、git diff --check、依存方向、DB/backup互換を確認。既知のWindows runtime不足による試験を繰り返さない。実ユーザーDB/認証/Google API/外部送信禁止。SDK/依存の無関係更新、UI外観全面刷新、既存テスト削除、main変更、PRマージ、リリースは禁止。必要なmigrationと同期安全性・最小限のUI binding/hold導線は今回明示許可。
- [skip ci]付き独立commit、可能ならci.skip付きPushでrenewal/developへ。workflowを明示起動しない。リモートSHA確認。失敗時に無理な破壊的変更やテスト緩和をせず、成功済み成果を保持。
- 報告：3A/3B/3C各完了可否、schema version/migration/backup、identity bindingと旧DB保護、Create再送/照合結果、mergeの有効範囲・保留条件、追加テストと最終件数、cross-build、監査件数、未解決I-002/004/005/007、未確認、commit/Push。次の検索・UI・通知刷新には進まない。