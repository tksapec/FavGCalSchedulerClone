# Phase 3B完了・3C基盤：Createの残存不具合修正、全入口、復元安全性、同期基準の正確化

COMMON.mdとPHASE-3A2-3B-IMPLEMENT.mdを適用。本書を優先する。原則GPT-6 Luna・軽、必要時のみ中。上位モデルは明示許可なしに使用しない。モデル/推論強度が確認不能なら断定しない。以下のA～Cを連続実施、途中確認不要。既存実装・テストを再利用し、文書の再作成や全調査のやり直しを避ける。

## 1. 基準と今回の目的
開発 renewal/develop、開始SHA 05e3a3162b06e0730b4bc45772171c720b001bb7、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。リモート/作業ツリー/AGENTS.mdを確認。指示書は参照のみ。
現在はschema v2、通常予定・ToDoのatomic intent、旧行の明示確認、安定ID Create、GET照合、SQLite atomic finalize、重複guardが実装済み。Linux 282件成功。3A-2/3B部分完了。既存の正常Create/Update/Deleteを再び停止させない。
今回の目標は残存する具体的な故障経路を修正して3Bの完成条件を満たすこと。3Cは正確なsnapshot契約と純merge関数の先行実装まで許可。未検証の本番mergeを有効化しない。

## 2. Slice A：重大な故障経路を先に修正
次の所見はChatGPTが開始SHAの実コードで確認したもの。再現テストで現象と修正を検証する。

### A1. 復元時の未送信扱いを廃止
MainViewModel.BackupRestore.cs:212付近ではRequiresConfirmationのみ設定。BackupService.RestoreBackupAsyncの事前準備DBに対して、旧操作の送信履歴が復元時点より後で進んだ可能性を考慮した状態を永続化する。DB差替え前にtransactionで実施し、UI再読込の失敗や復元直後の強制終了で回避されないようにする。復元処理失敗時は元のDBを保持。通常バックアップ作成・通常Initialize時に操作を変えない。
- PendingBindingもReadyも復元後は単に未送信とみなさない。operation_idが既知なら確認済みbinding/対象calendar/安定ID/markerでGET照合。未bindingを現認証へ勝手に帰属させない。結果不明・404・取消・marker不一致では自動POSTせず保留し、確認/解決の導線を用意。既にConfirmedの古いsnapshot/ETag/tokenが復元された場合も、現在のremote状態との安全な再照合が必要。古いtokenによる誤更新や未確定操作の再送を防ぐ。必要な最小schema migrationは可。
- 復元した旧operationを含むbackup→後にremote登録→restore→再起動→binding確認→syncを実SQLite/fakeで検証。復元済みReady/PendingBinding/OutcomeUnknown、旧schema、binding不一致、DB置換失敗を確認。

### A2. 未送信予定の削除からPOSTを除去
GoogleCalendarSyncEngine.DeleteUnlinkedCreateAsync:1184付近はReadyの削除に対してPOSTしてからDELETEを実施している。未送信が確実ならDB transaction/CASでintentを取り消してtombstoneを整合させ、remote書込み0とする。送信開始済み・復元により不明な場合はGETで照合し、存在/所有権/ETag/競合方針を確認した場合のみ条件付き削除。remote更新を最新ETagで無条件に消すのは不可。404のみで成功と断定しない。取消・削除・Undo・移動・再作成で操作が重複しないよう履歴と状態遷移を保持。新規予定を削除するためだけのPOST禁止。
- ValidateCreateResponse:1388付近がcancelledを拒否していない点も確認。取消済みremoteを正常Createとしてclean確定しない。remote削除の観測とローカル作成意図を区別。
- Ready→delete、claim直後delete、応答喪失後delete、remote同時編集、Undo、移動、hard delete後遅延応答を合成テスト。孤児operationを見失わない。

### A3. identity・claim・回復経路の一貫性
EnsureCalendarIdentityUniqueAsync:2395付近はrequestedがprimaryの時だけalias+実IDを比較する。実primary IDで同期するときも同じ集合を検査。canonical target重複、同一remoteの別local行、clean/dirty/tombstone/operationの照合、ToDictionary/LIMIT 1、別calendar同一IDを検証。aliasの既存データを無断一括書換えしない。
RecoverUncertainCreatesBeforePullAsync:2316付近は対象localEventsのIDだけで操作を抽出しており、移動済み・削除済み・孤児・他経路からのPull/metadata同期を見落とす可能性がある。操作台帳から元canonical calendarも追跡。すべてのイベント取込入口で未確定Createとremoteを照合し、重複local rowを作らない。Previewは読み取りのみ。Confirmed済みの正常行を不必要に保留しない。
TryPrepareSyncCreateOperationAsync:801付近のCASはoperationのrevision中心。実events行の現在revision/identity/deletedを条件に含め、claimとpayload確定の競合を検証。PushNewEventWithStableIdAsync:1303付近はDBに確定したpayloadではなくローカル変数をPOSTするため、claimした操作の不変payloadを送信する契約に統一。HTTPをtransaction内で待たない。複数engineの並行claim、途中編集・削除・移動、同時回復をテスト。
Aの完了条件：新たな重大退行なく、上記の合成回帰が成功。独立commit。

## 3. Slice B：Create入口とユーザー解決、HTTP回帰の完結
- 全create call siteをrg等で棚卸しし、表に出所/操作の意味/intent作成/対象テスト/未対応理由を記録。MainViewModel.EventEditing.PasteEventLabelAsync（copy/cut）、ImportExport、FavGCalScheduler import、Recurrenceの新規master/分割、BulkUndo、move/duplicate等を実際に追跡。明示的に新規の複製や貼付は新規ID+intentを同一transactionで作成。切取・移動・Undo・既存Google IDあり・元データがGoogleに存在し得るimportは単純Createと区別。importでは内容/重複の確認を尊重し、必要なら「新規として登録」の明示選択をまとめて行える導線。既存CSV部分取込やatomic bulk、caller mutation rollbackを壊さない。
- 旧曖昧行、重複ID、送信結果不明、移動/削除された操作の診断から、ユーザーが対象を確認して安全に解決できる最低限の既存同期センター操作を整える。登録済みの場合の既存remote IDへの関連付けは、account/calendar/ID/重複/所有関係を検証でき、明示承認とCASで保護できる場合だけ許可。markerなし既存予定の所有をタイトルだけで断定しない。自動削除・無断再作成禁止。未登録と利用者が明示確認した場合も送信結果不明操作の安定ID/marker/履歴を捨てて別IDで自動再送しない。未送信/未確定/衝突/認証不明の状態を分け、正当な解決がない場合は保留理由を示す。通常予定の確認なし同期は維持。
- 本番GoogleCalendarClientAdapterとGoogle SDKを使用したfake HttpClientFactory/handlerでPOSTのcalendar path、安定ID、private marker、gzip JSON、返却ETag、GET照合、409応答を検証。Google実API/OAuth禁止。SDKの自動retryの範囲は必要箇所のみ確認。
- 既存の282件に加えて409一致/不一致、404、取消、marker欠損、pull先行/410、連続sync、同じ件名別予定、create→update→delete、ToDo、貼付/取込、バックアップ復元、並行編集・削除・移動を実SQLite+fakeで検証。未対応入口や異常ケースを明示し、既存正常機能を保留へ変えるだけで合格にしない。
B完了条件：主要な全作成入口に対応し、例外は明示された理由と解決導線がある。3Bの前回受入行列を照合し、未達があれば項目単位で報告。exactly-once保証は主張しない。独立commit。

## 4. Slice C：3Cの先行基盤（本番mergeは未有効化）
CompleteCreateAsync:1361付近はremote.ETagのみrepositoryへ渡す。CompleteSyncCreateOperationAsync:1019付近はoperation.PayloadJsonを同期基準として保存している。実際のGoogle応答やGET回復時のremoteフィールドを保存していない。これを修正する。
- 作成成功と回復時は正規化した実remote値/ETag/identityと、送信時payload/revisionを区別する。Googleが値を変えた場合、または成功後にremoteが編集された場合は、単に新しいETagで古いlocal内容をcleanにしない。remoteとlocalの変更の由来が不明な場合は保留/差分を保存する。作成完了/remote ID/ETag/snapshot/dirtyを原子的に確定。古いlocal revisionの成功で新編集を消さない。
- clean pullと条件付きupdateの成功時、手動解決についても、実remoteを基準として同一transaction内のsnapshot更新を行う契約を整備できる範囲で実装。既存snapshot schema v1は送信payload由来の可能性があるので信頼できるremote基準とみなさない。明示的なschema version変更または有効性フラグ等で区別し、安全に再取得できる場合のみ更新。旧dirty行のbaseを推測しない。削除・移動・restore・410の境界を確認。Google管理のフィールド・ToDo通知を壊さない。
- WPF非依存で純粋な3-way merge関数を実装する場合は、単純独立フィールド（件名/場所/説明等）についてbase/local/remote、同一変更、異なる項目、真の競合を表形式で試験。ToDo markerや日時/終日/TZ/recurrence/reminderの複合グループ、削除/移動、unsupported event typeは保守的に扱う。I-004の本番適用は次工程。A/Bに未達があっても安全な純関数・snapshot契約だけの実装は可。ただし既存同期動作に新しいmergeを接続しない。
C完了条件：実remote値と送信payloadを区別し、snapshotが信頼できる条件をテストで確認。純mergeの適用可能範囲を記録。I-004未解決を維持。独立commit。

## 5. 検証・監査・保存
- 基準mainは282ファイルだが現AUDIT_COVERAGE.csvは284行（追加SyncPersistenceCoreTests.cs、GoogleCalendarBindingGuardTests.csを混入）。基準282と新規変更レビューの集計を分離し、既存確認結果を消さず、正確な件数に修正。変更対象と関連する未調査ファイルを実際に読み、監査台帳に反映。全監査完了とはしない。
- 実装/テストを優先し、課題台帳・PROJECT_STATUS・TEST_AUDIT等を短く更新。I-002/004/005/007の未達条件を明確にし、古いSYNC_AUDIT記載は履歴として区別。前回の調査を再生成しない。
- 各slice関連テスト、最終Linux全suite（既存282件の回帰と新規件数）、Release cross-build、git diff --check、schema/backup/rollback、依存関係、既存Windowsテストのコンパイル。Windows Desktop、実Google API/OAuth、実ユーザーDB、GitHub Actionsは使用しない。SDK/依存の無関係変更、main変更、PR merge、release禁止。
- A/B/Cを独立した安全なcommitで[skip ci]、可能ならci.skip付きPush、リモートSHA確認。作業制限で未達なら成功sliceを保存し、具体的な未完了関数/テストと再開点を記録する。3Bの完成を偽らない。今回3Cの本番mergeは対象外。
- 最終報告：各slice完了可否、復元/削除/alias/claim修正結果、全create入口の対応状況、結果不明の解決導線、SDK POST/障害試験、snapshot契約と純merge、テスト数/失敗/skip、build、監査件数、残課題、commit/Push。途中確認不要。
