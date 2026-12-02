# 刷新アーキテクチャ案（Phase 0J 暫定）

対象はmain `ec1ebc34f290ef42844c4c852f7da2057bd3255a`。0G〜0Iの監査成果を統合した設計案であり、基準treeの全面監査は未完了のため確定設計・実装許可ではない。

## 方針

Windows向けWPFを維持し、既存の月/週/日表示、Google Calendar互換、SQLiteデータ、タグ、ToDo、祝日、CSV、旧形式import、backup/restore、通知、ショートカットを移行契約として扱う。繰り返し予定についてはREADME上の作成/詳細編集の正式サポート範囲を勝手に拡大せず、既存データを保護する。

MainViewModel/GoogleCalendarSyncService/CalendarRepositoryを単純にpartialへ分割するのでなく、ユースケース、永続化、UI adapterの依存境界を作る。移行中は旧DBを読み取り可能に保ち、staged schema migration、backup/restore検証、featureごとの段階切替とrollbackを用いる。既存データをGoogleへ破壊的に再同期しない。

## 推奨境界と参照方向

|Project|責務|参照|TFM|Linux実行|
|---|---|---|---|---|
|FavGCalSchedulerClone.Domain|不変モデル、日時/recurrence/競合の純粋規則|外部なしを基本|net10.0|可|
|FavGCalSchedulerClone.Application|use case、ports、検索/通知判断、同期計画|Domain|net10.0|可|
|FavGCalSchedulerClone.Infrastructure|SQLite、Google API、file/CSV/backup/settings/log adapters|Application/Domain|net10.0|大半可。DPAPIは別Windows adapter|
|FavGCalSchedulerClone.App|WPF、Windows tray/notification/DPAPI、composition root|Application/Domain/Infrastructure|net10.0-windows10.0.17763.0|実行不可、cross-build可|
|FavGCalSchedulerClone.Core.Tests|Domain/Application/HTTP/SQLite合成動作・統合テスト|Domain/Application/Infra実装|net10.0|可|
|FavGCalSchedulerClone.Windows.Tests|WPF、DPAPI、tray、通知、Windows timezoneの統合|App|net10.0-windows10.0.17763.0|不可|

DomainとApplicationの境界がDTO/mapper過多になる場合はCoreへまとめる。逆に循環や頻繁な業務規則変更が確認された場合に分離する。依存はApp→Application→Domain、Infrastructure→Application ports/Domain。Domain/ApplicationからWPF、WindowsBase、ProtectedDataへの参照を禁止する。SQLite native provider/Google SDKはInfrastructureに閉じる。

## 主な領域の移行先

- Google sync: pull/push orchestrationとconflict policyをApplicationへ、HTTP/ETag/OAuth adapterをInfrastructureへ。account-calendar-event identity、persistent outbox、snapshot/3-way mergeを段階導入し、既存CAS/dirty保護/token回復を保持する。
- DB/backup: repository portとSQLite adapterを分ける。versioned non-destructive migration、remote identity制約、backup検証とatomic restoreを先にfixtureで固定。暗号化は鍵回復・旧形式互換を決めてから任意機能として評価する。
- 日時/recurrence/検索: Domain/Applicationの純ロジックへ。明示clock/time zone、DST gap/overlap規則、有限展開/cancellation/paging、日本語substringとの互換をLinux testsで固定。FTSは日本語仕様と実測後に決定する。
- UI/通知: WPFを配布UIとして維持。月表示性能と既存操作を保ちつつViewModelはuse case/state adapterへ薄くする。Reminder decisionを純.NET化し、Windows popup/sound/trayをadapterにする。screen reader/UI AutomationはWindows.Tests/manual gate。
- Import/export/security: CSV parsing/sanitizationとvalidationを純.NET service化、stream/size limitsを定義。ZIP/file/DPAPIは別adapter。secret/PIIを既定ログから除きredaction policyをテストする。

## 実装開始ゲート

実装着手前の一般ゲートとして基準main 282ファイルの静的監査を完了する。指示書で許可されたPhase 1Aの先行sliceは`CalendarWeekNumber`に限定し、実production sourceをnet9.0 Core assemblyへCompile Link、Appも同じCoreを参照する。既存test sourceをCore.Tests net10.0へCompile LinkしてLinux testhostからproduction Core net9 assemblyを実際に呼び出す。SDK9専用の既存workflowを維持するためCore.TestsはSolution外の専用commandにした。正式な純.NET責務抽出拡張は後続バッチ。Windows UI、DPAPI、通知、tray、DPI、UI AutomationはWindows実行環境の承認済みゲートとする。

## 未決事項

全面静的監査、NuGet CLI vulnerability reportの例外原因、依存advisoryの継続取得、実WindowsでのDPAPI/toast/accessibility、DB移行の実データ互換、同期障害時のGoogle実API挙動、FTS日本語性能は未確認。現段階で依存更新、schema変更、機能削除、Framework変更は決定しない。


## Phase 1C実装済みのCore境界

既存source pathを維持したまま、CalendarEventとGoogleReminderMetadata/GoogleCalendarDefaults/TodoMetadata、CalendarWeekNumber、NewScheduleTimeDefaults、GoogleCalendarTimeZone、CsvCellSanitizer、DateRangeHelper、EventDirtyFieldTracker、TodoMarkerServiceをCore projectがCompile Linkする。App projectは同じファイルをCompile RemoveしてCoreをProjectReferenceするため、型の重複や名前空間/API変更はない。Todo markerの正規表現/parse/updateは`TodoMarkerService`に配置し、WPF ColorConverterと色表示を持つ`TagService`はApp側に残し、既存static APIから委譲する。CoreがApp assemblyを参照しない一方、現段階では型namespaceを`FavGCalSchedulerClone.App.*`のまま維持している。Ical recurrenceは1DでCore化予定。


## Phase 1D recurrence slice

`RecurrenceExpansionService`、`RecurrenceRuleHelper`、`RecurrenceSetExpander`を既存source pathからCore assemblyへCompile Linkした。CoreのNuGet依存として現行と同じIcal.Net 5.2.3を宣言し、同期/DB/UI層を参照しない。Core.Testsは既存のexpansion、rule set、rule regression、malformed recurrence testsをCompile Linkで実行し、1Cの39件から計68件へ増加、68件全てLinuxで成功した。これは既存テスト集合の動作確認であり、RFC全域や性能/負荷、Google APIとの統合保証ではない。

## Phase 8G notification execution boundary

通知の本番schedule/service implementationはApplicationへCompile Linkし、`IReminderRepository`と既存本番SQLite `CalendarRepository`、`IReminderNotifier`を使う。これによりCore.Testsが本番ReminderNotificationServiceをLinuxで実行可能になった。WPF popup/audio/Windows通知配送はApp adapterのままであり、Cloud動作試験はfake notifierまでを検証する。既存のApp.Services/App.Models namespaceとソースパスを維持している。復元中のDB保守操作と通知serviceのpause/drain契約は引き続きWindows/ViewModel統合対象。
