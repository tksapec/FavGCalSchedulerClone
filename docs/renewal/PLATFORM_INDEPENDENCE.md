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

## テスト分類（128ファイル、暫定）

`TEST_CLASSIFICATION.csv` に一覧。ファイル名/文字列ヒューリスティックによる初期分類はA/B候補73、Dを含む構造検証41、B/C境界9、C/E候補5。カテゴリは混在し件数は相互排他的な監査済み判定ではない。Core移行可能テストの確定件数は0。D相当の多くが実ファイルの文字列を検査し、設定・UI wiringの特定を助ける一方、文字列存在は実動作を保証しない。例: `SettingsAtomicSaveSourceTests`、`ProtectedFileDataStoreSourceTests`。挙動テストと同等の回帰証明にはならない。Phase 0Iでメソッド単位に精査し、ソーステストを契約挙動テストに置換可能か判定する。
