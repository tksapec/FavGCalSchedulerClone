## Phase 8I persistent restore recovery

`DatabaseRestoreRecoveryJournal` writes a per-database `.restore-recovery.json` before live DB/sidecar movement, using a same-directory temporary file, `WriteThrough`, `Flush(true)`, and no-overwrite rename. It records the target database absolute path, operation timestamp, original DB/WAL/SHM existence, and all restore/recovery candidates. It rejects oversized, malformed, unsupported-version, mismatched-path, or invalid candidate-path markers. It is removed only after successful install or verified rollback.

`CalendarRepository.InitializeAsync` and connection open guard before SQLite create/migration; `ApplicationStartupService` waits for MainViewModel initialization before starting reminder service or auto-sync. If an interrupted restore remains, startup intentionally stops and exposes candidate paths in the error. No automatic file selection/deletion, in-app recovery screen, process-kill/power-loss/ACL/disk-full validation, or Windows acceptance is implemented. Preserve marker and all listed candidates; manual generation selection is outside this verified behavior.

# Phase 0C: DB・データ保護・バックアップ監査

監査日: 2026-12-01
対象: `renewal/develop`、開始HEAD `8005293ec0cde846551fb89da83c43996fed4f4e`。
範囲: SQLiteの現行永続化、保存・復元・CSV・Undo。静的コード調査と既存テストのアサーション確認。実DB、実ユーザーデータでの試験はしていない。

## 結論

現行実装は、イベント一括保存とタグ保存のトランザクション、UTC ticksの補助列、WAL、SQLite Online Backup APIによる整合スナップショット、復元前の`integrity_check`、復元時のロールバック経路を備える。バックアップと通常編集の保護策は複数ある。一方、テーブル間の外部キー/参照制約やGoogle IDの一意制約はなく、保存済みデータに孤児・重複があるかは未確認。バックアップZIPの入力サイズ上限もコード上確認できない。即時データ破損を示す証拠ではなく、移行・異常系試験で優先確認すべきリスクである。

## 現行DB・整合性

- `CalendarRepository.InitializeAsync()`は`events`を作成し、`id`を主キー、calendar/title/start/end等をNOT NULLとする。Google ID、再発親/例外の参照列はnullable。外部キー、一意制約は定義されない。settingsはkey、tagsはnameが主キー (`CalendarRepository.cs:111-147`)。
- `ix_events_google`は`(calendar_id, google_event_id)`の通常indexで、重複を禁止しない。`FindEventByGoogleEventIdAsync`と内部ID検索は該当キーを使い、後者は`LIMIT 1` (`CalendarRepository.cs:912-924,1189-1202`)。現行データで重複が存在する証拠はない。繰り返し例外と通常イベントを含む重複規則を明文化し、既存DB調査後に一意性の導入可否を決めるべき。
- start/end等にはISO日時文字列とUTC ticksを保存し、旧行の不足ticksは移行トランザクション内で埋め戻す (`CalendarRepository.cs:149-162,1117-1186`)。テスト`CalendarRepositoryTests`はoffsetを保ったUTC ticks移行を確認する。終日の日付区間・開始/終了の表現契約はPhase 0D参照。
- 再発親、例外、original startは列とindexで表すが、外部キーや孤児検査はない。`RecurrenceExpansionService`は親を解決できない例外を独立して表示し、壊れた系列を隠さない保護を持つ (`RecurrenceExpansionService.cs:92-98`)。これは修復や同期同一性を保証するものではない。
- WALを有効化し、接続はDefaultTimeout 10秒。アプリ内イベント書込みはSemaphoreSlim、maintenanceはconnectionを追跡して排他する。複数プロセス間の同期、busy時の上限/回復挙動、強制終了はこの監査で実測していない。SQLite WALは同一ホストを前提とする (公式WAL資料、下記参照)。

## 書込み、同期との境界、Undo

`CalendarRepositoryAtomicWriter.SaveEventsAsync`は入力を配列化・スナップショットし、イベントmutation gateの中で単一transactionに各upsert/削除を行う。失敗時rollbackし、変更した入力オブジェクトも復元する (`CalendarRepositoryAtomicWriter.cs:10-62`)。`CalendarTagAtomicWriter`も全タグを単一transactionで保存する (`CalendarTagAtomicWriter.cs:10-45`)。関連する回帰テストはcaller mutation、tag failure、bulk operationを対象とする。

単件の`SaveEventAsync`はread/dirty merge後にupsertするが、複合キー全体に対するDBのunique制約はない。同期確認保存にはupdated ticks/calendarを使うCASがある (`CalendarRepository.cs:553-665`)。Phase 0Bで記録したsync-tokenとイベント変更の境界は`SYNC_AUDIT.md`を参照する。Undoはプロセス内の直近1操作を保持し、終了後の復元履歴ではない (`UndoService.cs:5-55`)。系列分割・一括削除/変更のUndoは関連`MainViewModel`処理を対象に別途障害注入試験が必要。

## バックアップと復元

- 作成はSQLiteの`BackupDatabase`経路で一貫したDBコピーを作り、そのコピーを一時ZIPへ書き、同じ出力ディレクトリ内で最終ファイルへ置換する (`BackupService.cs:20-72`)。SQLite公式Online Backup APIはオンラインDBのスナップショットを説明する (下記参照)。
- 復元はmanifest/DB entry、アプリ名・format version、空でないDBを確認し、ZIP内のentry pathを展開先として使わず、アプリ管理のランダム一時ファイルへDB entryをstreamする。そのため通常のZIP path traversal経路は見当たらない (`BackupService.cs:76-101,161-193`)。
- ZIP entryの展開サイズ・圧縮比・manifestサイズに上限がない。大きな悪意ある/破損ZIPを選ぶと、ディスク逼迫や長時間処理を招く可能性がある。未再現で、既知のデータ損失ではない。バックアップファイルとDBの個人情報を暗号化する仕組みもこのクラスでは確認できず、保存先ACL・運用は未監査 (Phase 0H)。
- DBはread-only接続で`PRAGMA integrity_check`とrequired tablesを検証し、現行Repositoryの初期化でmigration、SQLite backup copy、再検証後にライブDBへ差し替える (`BackupService.cs:196-240`)。差し替え失敗時は旧DB/WAL/SHMを戻す。既知のメンテナンス競合テストと事前移行テストはあるが、各file move・権限拒否・ディスク満杯・プロセス強制終了を全段階で注入した網羅性は未確認。
- SQL Server等と異なり、SQLite snapshotにsyncToken/同期diagnostics以外の別ファイル設定・OAuth保護データが含まれるか、復元後にGoogle側削除/移動とどう照合されるかは`MainViewModel.BackupRestore.cs`、AppPaths、token storeを横断して0H/0Iで確認する。

## CSV・旧形式import・タグ

CSV exportはUTF-8 BOM、quoted cells、spreadsheet formula prefix neutralizationを使う。削除済み予定は出力しない (`CalendarCsvService.cs:23-46`, `CsvCellSanitizer.cs:6-31`)。importはファイル全体をメモリに読み、行ごとに不正行をerrorへ分け、正しい行を戻す。`MainViewModel.ImportExport.cs:26-38`はエラーがあっても返された有効行を単一`SaveEventsAsync`で保存するため、**ファイル全体のatomic importではなく、有効行だけをまとめてコミットする部分取込**である。画面上の件数とエラーを見て利用者が受け入れる形。大きなCSVのメモリ上限、同一CSVの再取込重複、日時のculture差、タグ重複を実データなしで測定していない。

FavGCalScheduler形式importは分析/previewとstaged writeを持ち、一括保存にatomic writerを使う。詳細は`FavGCalSchedulerImportService`とテストを参照する。式注入の防止・復元は現行コードで確認したが、攻撃payloadの全表計算アプリ試験はPhase 0Hの範囲で行う。

## 設計候補と非破壊移行方針

現行モデルの良い点（ローカルID、calendar/event対応、recurrence exception、dirty/tombstone、UTC ticks、reminder metadata）を保持しつつ、刷新候補では次を検討する。

1. `account`、`calendar`、`event`、`sync_state`、`operation/outbox`の境界を明確にし、複合account/calendar identityとremote event keyを定義する。
2. remote key一意性は通常イベント/recurrence exceptionを含む規則を先に決め、既存重複を自動削除せず隔離・診断・ユーザー確認できるmigrationとする。
3. schema versionを明示し、1回のtransactionでmigrationとversionを確定。migration前後のbackup、検証、rollbackを自動テストする。
4. Outbox採用時は、ローカル変更とoperation記録を同一transactionへ含め、remote成功後の確定/再送に対する冪等キーを持つ。これは0B所見との統合案であり、設計決定ではない。
5. Restoreを既存データを保全したstaging/validation/swapの状態機械に整理し、容量不足や強制終了の復旧をfault injectionで確認する。

|検証項目|既存証拠|刷新後の受入れ案|
|---|---|---|
|schema migration|`BackupRestorePreflightMigrationTests`, `CalendarRepositoryTests`|旧版fixture全世代、繰返し実行、kill/restart、件数/意味/同期key維持|
|一括保存|AtomicWriter/Bulk/Tag regression|途中statement失敗/cancel後にDB・入力snapshotが全件元通り|
|backup/restore|BackupService/RestoreMaintenance tests|WAL書込み中snapshot、bad ZIP、サイズ超過、権限/容量障害、各swap地点kill後に旧または新DBが完全に開く|
|検索index migration|現行にFTSなし|insert/update/delete/rebuild/backup/restore/旧schema移行でFTSとevent表が一致|
|データ制約|現在は外部キー/remote uniqueなし|移行前duplicate/orphan report、規則承認後に制約適用|

## 確認したテストと未確認

既存テストのコードを確認し、実行はしなかった（Linux上でWindows Desktopターゲットの既知制約）。対象例: `CalendarRepositoryTests`, `CalendarRepositoryMaintenanceTests`, `BackupServiceTests`, `BackupRestorePreflightMigrationTests`, `RestoreMaintenanceBoundaryRegressionTests`, `BackupRestoreConcurrencyRegressionTests`, `AtomicWriterCallerMutationRegressionTests`, `TagSaveAtomicityRegressionTests`, `CalendarCsvServiceTests`, `FavGCalSchedulerImportAtomicityTests`, `UndoConsistencyRegressionTests`, `BulkEventOperationRegressionTests`。テストは合成DB/一時directoryを使うが、全ケースの故障注入網羅性は確認していない。

## 参考資料

確認日: 2026-12-01。SQLite公式のOnline Backup APIはsnapshot/online copyの説明、WAL資料はreader/writer並行性・同一host制約を確認。
- [SQLite Online Backup API](https://www.sqlite.org/backup.html)（§1、§3）
- [SQLite WAL](https://www.sqlite.org/wal.html)（§1、§2、§9）
- [SQLite FTS5](https://www.sqlite.org/fts5.html)（tokenizer、external-content、query syntax。0Fも参照）

## Phase 0C判定

監査文書を作成し、現行コードと関連テストを部分調査した。対象行の`AUDIT_COVERAGE.csv`は「部分調査」。稼働DB検証、全migration履歴の実行、異常終了/容量障害の実験は未実施。Phase 0Cの調査成果は完了、全面コード監査とデータ保護保証は未完了。


## Phase 2A合成SQLite動作検証

2026-12-01、既存の`CalendarRepositoryTests`、`CalendarRepositoryMaintenanceTests`、`CalendarRepositoryMetadataResilienceTests`、`BackupRestorePreflightMigrationTests`、`AtomicWriterCallerMutationRegressionTests`とsynthetic backup/isolation testsをLinux .NET 10から本番Infrastructure assemblyに対して実行。旧timestamp schema移行とoffset保持、rollback、mixed-offset query、WAL、CAS/dirty、maintenance connection drain、metadata corruption isolation、atomic caller object rollback、backup restore前migration/旧DB保持を含む。全Core.Tests 106/106 passed。各DBはテスト専用TMPDIR配下。Google実データ/user databaseを使っていない。

この検証でschema/SQL/migration本文の変更はなく、2AはRepository分離と再現可能な動作試験基盤。既存テストの全failure modeを網羅した証明ではなく、容量・kill/ACL/Windows SQLite runtime等は未検証。


## Phase 7A Cloud補足（2026-12-02）

`BackupService`は既存FormatVersion 1の2-entry ZIPを引き続き扱い、archive全体4 GiB+64 MiB、16 entries、manifest展開64 KiB、DB展開4 GiBで境界化した。manifest/DBはZIP `Length`だけに依存せず64 KiB bufferで実byte数を数えて上限、declared長一致を検査。重複manifest/database entryを拒否。復元は一時DB/SQLite integrity/schema migration後に同一volumeのprepared DBへcopyし、稼働DBを移す前に現在DBの通知状態を照合する。空き容量は復元先volumeで宣言DBサイズ×2+64 MiBを要求する。旧DB rollback/WAL/SHM moveは従来方式を維持するが、プロセス強制停止時の完全原子性は保証しない。

復元時はcurrent `reminder:fired`をOccurrenceKey union、snoozeは同じkeyのより遅い時刻を維持。配送attemptはcurrent attemptのsource event ID/calendar/revisionをrestored eventsと一致確認してから引継ぎ、同じOccurrenceKeyの復元attemptとはidentity一致かつ安全状態優位の場合に限りmergeする。破損JSON/未定義stateはswap前に拒否する。異なるrevision・復元先にeventがないattemptは混ぜない。テストはsynthetic SQLite/ZIPのみで、すべての通知履歴・古いrevision・kill/WAL faultを網羅せず、復元後の重複を完全保証するものではない。

Backup create UIは予定/ToDo/settingsを含む暗号化されないZIPであり、信頼できる保存先を使う旨を明示し、Yes選択時のみ作成へ進む。OS profile ACL、外部同期ドライブ、物理媒体、ユーザー共有設定は未調査。

## Phase 8E restore fault-injection update (2026-12-02)

Core synthetic SQLite tests inject prepared-database swap failure, independent WAL/SHM displacement failure, and rollback DB move failure after the original database has been displaced. On ordinary swap failure the original DB and sidecar marker generation are restored and SQLite reads back the prior setting. If rollback DB movement itself fails, the exception includes retained recovery file paths, later WAL/SHM restore attempts continue, and the ViewModel latches database restart-required state instead of resuming reminder monitoring. This does not simulate OS process kill, disk-full, ACL denial, process power loss, or prove crash-atomic replacement. Recovery files must be preserved for manual recovery.

## Phase 8K CSV import transaction boundary (2026-12-02)

CSV import now parses once into a private one-use preview snapshot; replacing the source file after preview cannot alter what confirmation applies. Import confirmation rejects existing IDs or pre-existing create intents and writes local events plus stable Google create intents atomically. Synthetic SQLite tests verify collisions and event+intent rollback. The 10 MiB input, 25,000 data-row, 64 KiB field, and 32-column caps are enforced on bounded input processing. No real user database or CSV was used. Backup recovery fresh-process interruption tests remain open.
