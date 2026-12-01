# 実装ロードマップ案（Phase 0J 暫定）

本計画は監査結果に基づく提案で、Phase 0Iの全ファイル静的監査が未完了のため未承認。各バッチの実装指示と受入確認を待つ。

|順|バッチ|主な成果|受入条件/rollback|
|---|---|---|---|
|1|基盤と既存契約|.NET 10 SDK pin、Core.Tests Linux、Windows full suite、publish artifacts isolation|Linuxでpure tests実行、Windows cross-build、Windows実行ゲート。旧アプリをリリース可能に保持|
|2|pure logic抽出|日時、recurrence、検索、タグ、CSV、reminder判断|旧/新差分比較とgolden fixtures、キャンセル/上限、旧UIへadapterで戻せる|
|3|repository境界/DB保護|ports、SQLite adapter、schema version、snapshot tests、restore rollback|合成旧DB migration roundtrip、failure injection、backup復元、旧版へrollback可能|
|4|sync信頼性|account/calendar/event identity、outbox、ETag delete/update、3-way merge、API error policy|fake HTTPでtimeout/response loss/404/410/412/429/paging、dirty concurrent edit保護。実Google書込み前に別承認|
|5|UI/通知|ViewModel use-case adapter、state/accessibility、shutdown drain、notification decision/delivery split|既存操作保持、Windows DPI/IME/keyboard/screen reader/tray/notify/manual acceptance|
|6|security/distribution|log redaction、input size limits、backup encryption decision、pinned CI dependencies、release swap safety|synthetic hostile inputs、secret scan、license/advisory report、Windows clean install/upgrade/rollback|

Phase 1Aの限定初回実装は上記Batch 1の先行sliceとして`CalendarWeekNumber`だけを対象にする。Domain/Application全体や.NET 10のApp移行は含めない。

依存関係: 1→2/3、3→4、2/3/4→5、横断securityは全バッチ開始前に要件化し、6で配布検証。データ消失・同期重複/意図しない復元、トークン/PII露出を優先リスクとして先送りしない。各バッチは小さく可逆なcommit境界を持つ。GitHub Actionsを許可なく起動しない。

## Phase 0残作業

0A〜0Fは監査成果文書あり。0G/0Hは静的調査成果あり。0Iは基準tree 282ファイルで0完了/92部分/190未調査のため未完了。全ファイル静的監査を完遂し、統合レビューで本計画と追跡台帳を更新するまでPhase 0J確定・実装開始不可。


### Phase 1C記録

Coreは現在`net10.0`。WPF非依存のイベントモデルとユーティリティを同一Core assemblyにCompile Linkし、CoreからAppへのproject dependencyを作っていない。assembly friendはApp/旧Windows Tests/Core.Testsに限定。Linux動作test 39/39。機能やschema、NuGet versionは変更していない。


## Phase 2A実施記録

本番SQLite実装を`FavGCalSchedulerClone.Infrastructure` (`net10.0`)へ分離し、4 repository interfacesと設定/tag/event modelをCoreへ移した。既存source位置は維持しCompile Link/Removeで二重compileを防止。既存Appの`FavGCalSchedulerClone.App.Services.CalendarRepository` APIはpublic concrete class/nameを保った。SQLite/backup tests 106件成功、solution Release cross-build warning/error 0。明示DB pathのInitializeはdefault AppData/token directoryを作らない。schema/SQL/migrationは変更なし。

2BではInfrastructureを再利用しApplicationの同期engineとGoogle SDK port/clientを分離、247件Linux動作testを確認した。2B gate成功後、Phase 2Cで限定データ同期修正を完了した。

現在の実施状況: Phase 2A〜2C完了（SQLite Infrastructure、sync Application境界、I-001/003/006/008限定対策、実SQLite/fake APIを使う258件Linux tests）。監査台帳は基準282ファイル中30完了/90部分/162未調査。Phase 0Jは暫定扱いを維持。


## Phase 2B実施記録

新規`FavGCalSchedulerClone.Application` (`net10.0`)に同期engineを分離。Core portsへsync repository contractを追加しInfrastructure SQLite repositoryを接続。Google SDK HTTP adapterはInfrastructure、OAuth/DPAPIと従来service API facadeはAppに保持。既存sync behavior test sourceと関連race/recurrence testをCore.TestsへCompile Linkし、7つのViewModel testsはWindows側に残した。fake SDK HTTP handlerでUpdateのPUT/If-Match/bodyを検証。Linux test 247 passed、Solution Release cross-build 0 warning/0 error。2CではI-001/003/006/008を限定修正し、258件Linux動作testsを実行。


## Phase 2C実施記録

Conditional DELETE/UPDATEはETagなし・conditional client非対応で実行しない。Delete 412/404、update 404はdirty/local tombstoneとsync tokenを保持して失敗診断へ。明示的なremote `cancelled`状態は既削除確認として扱う。通常予定の既存Google IDの404時Insert fallbackは削除し、真の新規予定Insertは保持。Instances adapterは全ページ取得、pageToken loopを防止。Debugの件名/本文/場所/日時/ID出力を除去。Google SDK fake HTTPと本番SQLiteをつなぐ2ページ目recurrence exception sync testを追加。Linux Core.Tests 258 passed、Solution Release cross-build 0 warning/0 error。I-002/I-004は次の設計/実装課題に残す。


## Phase 3A〜3C実施状況（2026-12-01）

### 3A: 部分実装・安全ゲート未達

開始HEAD `d7447ebd463d47e6d1d006aa47c399f8a3614482`。`CalendarRepository.InitializeAsync`はSQLite `user_version` 0→1を単一transactionで適用し、既存events/settings/tagsのデータ列・ID・dirty/ETag/recurrence/reminderを変更せず、create operation/snapshot tableを追加する。将来versionはテーブル/列/seed変更前に拒否。atomic event+create intent APIはlocal event挿入とoperation intent挿入を同transactionに置き、intent挿入失敗時は両方rollbackする。operation更新はidentity/operation marker/local revision/current timestampのCASと、既存bindingと異なるbindingを拒否する制約を持つ。snapshot keyはlocal/account binding/calendar/remote IDの組合せ。テストはmigration成功/失敗rollback/未知future version/再初期化/atomic rollback/CAS binding/persistenceを含む7件。

**未達:** 現行local create call sitesはatomic APIを呼ばず、sync engineはoutboxを読まない。明示的account binding UI/state、primary calendar実ID確認、既存dirty行のambiguous分類・利用者解決、duplicate Google ID診断も未実装。新しいmigration自体は既存行を保つが、identityの帰属を決めない。アプリは旧来のsync経路を維持するため運用停止は起きない一方、I-002/I-004が解消したとは扱わない。3A gate未達につき3B/3Cのproduction send/mergeは実装しない。

### 3B/3C: 未着手（gate待ち）

Stable Google ID/extended marker、応答不明時のsame-ID照合、pull/410/restore recovery、field-level merge関数とsync integrationは未実装。3Cに備える同期snapshot storageだけを追加した。今後3A binding・legacy ambiguity resolutionとduplicate holdを完成し合成DB testsで安全を確認するまでproduction syncに接続しない。
