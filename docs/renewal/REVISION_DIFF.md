# 前回対象と最新mainの差分確認

前回 `a1267308fb18595e1132743aa77ef12d37645e47`、main `ec1ebc34f290ef42844c4c852f7da2057bd3255a`。`git diff --stat` は14ファイル、149 insertions、52 deletions。ブランチ差はmainが1 commit先行。指示SHA `e5e6f7d780b19ebf0bd032c29ab7cb67906fe2dc` をfetch/showで確認し、作業ブランチへマージしていない。

|ファイル|変更内容|前回監査への影響|
|---|---|---|
|App/MainWindow.xaml.cs|Todo priority未指定の保持、通知診断前の更新処理削除、strict calendar reload|UI/通知操作フローの旧所見を一部更新|
|Services/GoogleCalendarSyncService.cs|syncTokenなし410の再帰リトライを抑止、競合skip時にsyncTokenを進めない|同期のトークン喪失リスクを緩和。削除If-Match、新規insert応答喪失、404再作成等の旧所見は残る|
|Services/ReminderNotificationService.cs|zero-minute reminderにpoll interval graceを導入|通知の境界条件を更新。旧評価は再確認対象|
|Services/TagService.cs|Todo fields/markerをtitleとdescriptionで維持更新|Todo marker所見に反映|
|ViewModels/MainViewModel.CalendarNavigation.cs|特定calendar検索時の可視性制約変更、day directiveを除外|検索・フィルタ動作の旧所見を差分再確認|
|ViewModels/MainViewModel.ImportExport.cs|取込前pullのconflict policyをSkipLocalDirtyに指定|同期競合保護の既存対策として記録|
|ViewModels/MainViewModel.Settings.cs|設定保存時の状態スナップショット簡素化|状態管理所見は改めて精査|
|ViewModels/MainViewModel.Tags.cs|TagServiceの新Todo field updateを利用|Todo marker対応|
|ViewModels/MainViewModel.Todo.cs|Todo更新のpriority/marker処理変更|Todo処理・回帰テストを再監査|
|Views/Dialogs/SettingsDialog.cs|Google operationの進捗/エラー表示、OAuth path validation|設定フィードバック所見を緩和。UIは未実機確認|
|Views/Dialogs/TodoEditorDialog.cs|既存Todoのpriority未指定選択肢|機能挙動を更新|
|Tests/ReminderStartGraceRegressionTests.cs|新規、通知graceの動作テスト|既存テスト分類に追加|
|Tests/SettingsAtomicSaveSourceTests.cs|source assertion期待値変更|D分類。動作保証の代替にはならない|
|Tests/TagServiceTests.cs|marker保持・更新テスト追加|A/B候補。App targetのため現状Linux実行不能|

上記14ファイルは差分を確認。変更されていないファイルの前回カバレッジは前回文書の根拠のまま引継ぎ、最新mainで全監査済みとはしない。
# Phase 0G〜0J revision recheck

基準main `ec1ebc34f290ef42844c4c852f7da2057bd3255a`、Phase 0A〜0Fで参照した同一SHAとの差分は0ファイル。作業開始HEADは`1dc6a5039d2413c5ba7c30a03f08cf99cb248cc2`。指示書branch SHA `566202b98999cdb7fdea8bac3212dcdeca96dda6`はread-only参照。成果の文書差分は基準アプリコードの監査内容を変えない。

## Phase 0G〜0J対象差分

mainと前回調査対象は同一treeのため、対象アプリファイルの追加/変更/削除はない。Phase 0GでApp.xaml.cs、ApplicationStartupService、ReminderNotificationService、Notifier群、MainWindow終了経路、MonthEventLayer、設定/配置/interaction/async gateの関連コードと既存テストの対象を調査した。0Hはcredential保護、DB/backup/log/CSV/ZIP、配布script/workflow/dependenciesを確認した。0Iで全129テストソースを個別分類した。全282ファイルのその他の残存監査は未達である。
