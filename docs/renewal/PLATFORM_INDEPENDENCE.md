## 現行構成（Phase 2B、2026-12-01）

全projectは.NET 10。Coreは`net10.0`でモデル・業務ロジック・repository portsを保持。Applicationは`net10.0`で同期engine、Google API ports/mapper/reminder policyを保持し、CoreおよびGoogle Calendar SDKへ依存するがWPF/Windows依存はない。Infrastructureは`net10.0`で本番SQLite repository/backup/path handlingとGoogle SDK HTTP client adapterを実装し、Core/Applicationへ依存するがWPF参照はない。AppはWPFを使う`net10.0-windows10.0.17763.0`でUI/OAuth/DPAPI compositionを担当し、Core/Application/Infrastructureを参照する。Core.Testsは`net10.0`でCore/Application/Infrastructureを利用しLinuxで動作可能。Windows.TestsはAppを参照しWindows専用。

|Project|役割|依存|Linux実行|
|---|---|---|---|
|Core|モデル、業務ロジック、repository/API ports|Ical.Net等の純.NET依存|可|
|Application|同期engine、API port、mapper、同期診断|Core、Google Calendar SDK|可|
|Infrastructure|本番SQLite/backupとGoogle SDK HTTP adapter|Core、Application、SQLite/Google SDK|可|
|App|WPF UI、OAuth/DPAPI composition、互換サービスfacade|上記各層|不可（cross-build可）|
|Core.Tests|SQLite+fake API同期/動作テスト|Core/Application/Infrastructure|可|
|Windows.Tests|WPF/Windows統合テスト|App|不可|

依存方向: App → Application/Core/Infrastructure、Infrastructure → Application/Core、Application → Core。InfrastructureはApplication portsを実装するため逆向きのApp参照はない。既存`CalendarRepository`や`GoogleCalendarSyncService`の公開名前空間と主要コンストラクターは維持し、source Compile Link/Removeで同一型の二重コンパイルを避ける。

2C Cloud suiteは実SQLiteとfake APIで258件を実行。Google SDKの実HTTP要求はfake handlerでPUT URI、ETag条件ヘッダー、request bodyを確認。テストはOAuth credentials、外部API、実カレンダーを使用しない。SQLite package versionsはMicrosoft.Data.Sqlite 10.0.8/SQLitePCLRaw.bundle_e_sqlite3 3.0.5、Google Calendar SDKは1.74.0.4073のまま。

AppPathsはInfrastructureにCompile Linkされる。既定database pathの場合のみ従来のAppData/token directories作成を維持し、明示pathの場合は既定ユーザーデータ領域に触れない。test scriptは専用TMPDIRとVSTest artifact rootを作成・終了後削除し、Core.Testsはserial実行。

## Phase 1A実装結果

`FavGCalSchedulerClone.Core`を追加し、既存`App/Models/CalendarWeekNumber.cs`をCompile Linkする。Coreはnet9.0でWindows API/WPF参照なし。Appのsource duplicateを除外してProjectReferenceへ変更し、Appとtestsが同じCore assembly APIを利用する。

`FavGCalSchedulerClone.Core.Tests`はnet10.0、Core net9.0をProjectReference、既存`CalendarWeekNumberTests.cs`をCompile Linkする。SDK 10.0.404をproject-local global.jsonで選び、`./scripts/cloud-env.sh core-test`でLinux実行する。3件実行・3件成功。Core.TestsをSolutionに入れないのは、SDK 9.0.318のみを設定する現行Windows workflowがnet10 projectをrestore/testしないようにするため。solutionにはCore net9.0のみを追加した。これは一型の実績で、純.NET分離完了を意味しない。

# Linuxでのテスト可能化：初期設計調査（Phase 0A）

現状は単一の `FavGCalSchedulerClone.App` が `net9.0-windows10.0.17763.0` とWPFを使うため、モデルや純粋サービスのコードもWindows Desktop参照に連結し、テストdll自体がLinuxでロードできない。Google API、SQLite、DPAPI、WPF通知・UIは別々の境界へ分ける余地がある。

|領域|現状の観察|依存分離案|Linux動作テスト|
|---|---|---|---|
|予定/ToDoモデル|App/Modelsにplain型とINotifyPropertyChanged型が混在|不変性・業務規則を純.NETへ。通知プロパティ型をUI側へ|可能|
|SQLite repository|CalendarRepositoryがSQLitePCLRawとAppPathsを参照|Infrastructure実装 + Application port。temp DB統合試験|可能（SQLite native runtime確認が必要）|
|Google API|GoogleCalendarApiがGoogle SDK、ProtectedData store、ファイルパスを直結|HTTP/API adapter・OAuth credential storeを分ける。API境界をmock|adapterは可能、DPAPIはWindowsのみ|
|同期と競合|GoogleCalendarSyncServiceがrepository/API・mapper等を1サービスで調整|Applicationに同期use-caseと純粋な競合判定。Infra port/mock|可能|
|繰返し・日時|Ical.NetとDateTimeOffset/TimeZoneInfoを使用|純.NET Application/Domain serviceに置きTZDB/Windows timezoneデータ差をテスト|可能、OS差検証要|
|検索|MainViewModel.CalendarNavigation内でDB取得・展開・フィルター|Query service / repository query port|可能|
|タグ・CSV|TagService、CalendarCsvServiceは主に純ロジック|ApplicationまたはDomainの純.NET service|可能|
|backup/restore|BackupService、AppPaths、ファイル/SQLite操作|Infrastructure file adapter、use-case port|合成一時ファイルで可能|
|通知スケジュール|ReminderNotificationServiceは時間判定と永続化、NotifiersはWPF/Windows|純粋なスケジュール判定とclock/queue port。Windows notifierをApp側へ|判定は可能、配送・トレイはWindowsのみ|
|設定/logging|Json/Repository層とファイルlogger、AppPathsが混在|設定・log abstractionを純.NET、保存adapterをInfrastructure|多くは可能|
|ViewModel state|AppViewModelsにWPFを使わないObservableObjectもあるがApp内同居|UI-independent presenter/stateをApplicationか独立Presentation projectへ|状態ロジックは可能。WPF連携はWindowsのみ|

## 初期候補構成

Phase 0A文書の初期候補表は5プロジェクトと記述する一方、下表はCore.TestsとWindows.Testsを含む6プロジェクトを列挙している。Phase 0Bでは内容を変更せず、この表記不整合を記録する。責務/TFM/依存方向を統合設計で決めるPhase 0Jまでに整理する。

提案は当面5プロジェクトで、Domain単独の分割を増やしすぎない。純.NETを最初に実現し、責務が育った時点でDomain/Application分離を判断する。

|Project|責務|依存|TFM候補|Linux|
|---|---|---|---|---|
|FavGCalSchedulerClone.Core|モデル、業務規則、同期競合値判定、検索/繰返し/タグ/CSVの純ロジック|外部なし、必要ならIcal.Netのみ|net10.0|可|
|FavGCalSchedulerClone.Application|use-case、repository/API/clock/通知interface、ViewModelに閉じない状態遷移|Core|net10.0|可|
|FavGCalSchedulerClone.Infrastructure|SQLite、Google API adapter、JSON/file backup/settings/log、OAuth storage abstraction|Application + Core|net10.0。DPAPI adapterをWindows専用別adapterへ分離|多くは可、DPAPI不可|
|FavGCalSchedulerClone.App|WPF view、Windows通知/トレイ、DPAPI実装、composition root|各層を参照|net10.0-windows10.0.17763.0|Windows実行のみ、Linux cross-build可|
|FavGCalSchedulerClone.Core.Tests|Core/Application/SQLite・HTTP mockの動作・統合試験|Core/Application/Infrastructure|net10.0|可|
|FavGCalSchedulerClone.Windows.Tests|WPF・DPAPI・通知・tray・Windows統合試験|App|net10.0-windows10.0.17763.0|不可|

DomainとApplicationを分ける場合はDTOとmappingが増えるため、現段階ではCore + Application境界を提案。SQLiteとGoogle APIはInfrastructureに置き、通知実装はplatform adapterへ分割する。依存方向はApp→Application/Core/Infra実装、Infra→Application ports/Core。Domain/ApplicationがWPF/Windows assembliesを参照しないことをビルド検査で保証する。テストプロジェクトを用途別に分けても、同一Windows依存プロジェクト参照が残る構造はLinux runnableにならない。

## テスト分類（129ソースファイル、ファイル単位確認）

`TEST_CLASSIFICATION.csv` に129ファイルを個別記録。主分類はA=6、B=84、C=1、D=37、E=1。AはWindowsアプリから純.NET型を切り出した後に移行候補、Bは依存分離後、CはWPF/Windows型を要する。Dはソース文字列/構造を検査し、設定や配線の検出には使えるが動作の証拠にはならない。37ファイルのうち挙動assertionとの混在はCSV注記を参照。集計は800個のFact/Theory属性と3042個のAssert呼出し文字列（実行ケース数ではない）。現行test projectはWPF Appを参照するnet9.0-windowsであり、Linux上での実行は不可。分類は完了したが、0I全ソース監査の代替ではない。
