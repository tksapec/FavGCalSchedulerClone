# Phase 8Q～8R：監査最優先、配布ライセンスと検索回帰の修正
COMMON.md、PHASE-8O-8P-AUDIT-FUNCTIONAL-GATE.mdを参照。本書優先。Cloudで可能な作業を完了してからローカルCodexへ引継ぐ。Windows固有実行は別受入。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 基準と実行順序（今回変更）
renewal/develop開始SHA 31faf64da8aa3bf4676d72d92a1994263ce9d559、main ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md、remote、作業ツリーを確認。instructions参照専用。Core433 pass、Release build 0 warning/error（初回MSBuild worker異常後-m:1成功）、現行366件326完了/40部分/0未調査。
前回の新規5件のみ完了で既存40件は一件も閉鎖できていない。今回はまずAの静的監査を主要作業として開始し、A1/A2/A3ごとに完了を記録してcommit。Bのライセンス修正とCの検索回帰修正は独立した必須slice。監査を後回しにする新規機能拡張、成功済み配布/testの不必要な反復、文書の大規模再作成を避ける。安全性に関わる発見事項は最小修正＋回帰。Aが一部未達でもB/Cを中断しない。DはA/B/Cの具体結果と残時間に基づき進める。

## 2. A：開始時点の残40ファイルを閉鎖する
前回指示のA1～A4の対象は変わっていない。内訳はApp17（services6、VM5、dialogs6）、Application engine1、Windows.Tests19、docs3。Core.Tests部分0。現行AUDIT_COVERAGE_CURRENT.csvをgit ls-filesと照合、台帳自身の除外ルール維持。追加/変更sourceも確認。基準台帳は歴史比較。
### A1 先にWindows.Tests19＋文書3を完遂
対象テスト：AutomaticSyncRerunRegressionTests、BackupRestoreConcurrencyRegressionTests、BackupServiceTests、CalendarRepositoryTests、CalendarSegmentLayoutServiceTests、DialogDtoTests、GoogleCalendarSyncServiceTests、GoogleTimeZoneRoundTripTests、InitialSyncRecurrenceWindowRegressionTests、MainViewModelTodoTests、RecurrenceExceptionRecoveryRegressionTests、RecurrenceScopeTimeZoneRegressionTests、ReminderDeliveryDurabilityRegressionTests、ReminderNotificationServiceTests、RestoreMaintenanceBoundaryRegressionTests、SearchEventListTests、SyncPullEditRaceRegressionTests、SyncTodoCleanupEditRaceRegressionTests、UndoConsistencyRegressionTests。
各ファイルを全読解し全test assertion、fixture、実際のproduction経路、正常/異常/境界/競合、source-only vs behavioral、Coreへリンク実行済みのケースとWindows専用のケースを確認。Windowsで未実行でも静的レビューが完了すれば静的完了とする。既存詳細根拠を再利用し、同じテスト実行を繰り返さない。大きいGoogleCalendarSyncServiceTests/CalendarRepositoryTestsは関数群別に分割し、全体確認の証拠を短く残す。
文書：ISSUE_REGISTER.csv全行、PROJECT_STATUS.md全履歴と最新、TEST_CLASSIFICATION.csv全現行test path/分類を確認。過去の実績と現在の未達を区別、歴史を消さない。Windows testのcompile/runtime区分を正す。現行ledgerを更新。まずこの22件の閉鎖を実際に進め、独立commit。できなかった場合は未確認箇所の具体位置を示す。
### A2 残production18
BackupService、CalendarRepository、FavGCalSchedulerImportService、RecurrenceRuleHelper、RecurrenceSetExpander、ReminderNotificationService、MainViewModel.CalendarNavigation/Recurrence/Settings/Sync/MainViewModel本体、DialogUiFactory、EventListDialog、ReminderHistoryDialog、ScheduleEditorDialog、SyncDialogs、TodoEditorDialog、GoogleCalendarSyncEngine。責務/関数群ごとに全読解し、直接依存と利用箇所、保存・通信・失敗・取消・境界・並行・回復・互換・test assertionを確認。過去に全読解済みのSettings等は最新差分と残観点の確認で閉鎖。復元のOS試験やWindows UI受入が残るだけなら静的完了可。実読不足は部分のまま。巨大engine/repositoryは範囲を分割し、単なる差分読解で完了としない。新規の重大不具合は再現・最小修正・回帰。A2はグループ別にcommit。
### A3 最終整合
B/C/Dで変更したファイルも現行版として再監査。現行台帳の完了/部分/未調査、開始時40件のうち実際に閉鎖した数、新規追加数を別集計。静的完了100%を目標とし、未達なら残path/未読関数または未確認契約/再開順を記録。形式的に完了へ変えない。Windows動作未実施を静的読解不足に付け替えない。

## 3. B：配布manifestのlicense UNKNOWNを修正（必須）
scripts/publish-release.ps1:100付近はNUGET_PACKAGESまたはUserProfile/.nuget/packagesからnuspecを推定している。前回小文字化で18/18 UNKNOWNは改善しなかった。実際の原因を確認する。
- 隔離workspaceのdotnet restore後、削除される前のApp project.assets.jsonを実際に確認。packageFolders、libraries各packageのpath、project.restore.packagesPath、dotnet nuget locals global-packages --list、実nuspecの存在/名称/メタデータと現在の推定pathを比較。環境変数の不一致、restore configのglobalPackagesFolder/複数fallback、path casing、XML namespace/PowerShellの読み方のどこで失敗するか1件ずつ切分け。根拠なくpath変更を重ねない。秘密/認証情報を出力しない。
- assetsのpackageFoldersとlibrary.pathを優先して実際に復元された同一ID/versionのnuspecを取得する。安全なpath結合/相対path検証、大小文字/WindowsとLinux、複数候補の扱い、XML parse errorを確認。license expression/file/urlを公式package metadataに従って抽出。license file指定はファイル名だけをSPDX識別子として扱わずtype/実ファイル存在と配布上必要なnoticeを区別。ライセンス値を推測で埋めない。UNKNOWNは真に取得不能/情報なしの個別packageのみとし、理由を記録、明確な警告。実際の依存を捨てて件数だけ合わせない。既存manifest/hash互換を保ち、必要な追加情報は安全に追加。全ライセンスの法務適合を保証しない。
- 既存PowerShell 7.7一時環境または公式checksum検証済み導入を再利用。まずlicense抽出だけの小さなsynthetic assets/nuspec fixture（異なるpackage root、複数root、expression/file/url、欠落、XML不正、path traversal等）で試験。その後最終sourceでpublish-release.ps1 FDD/SCD実行し実package metadataと全18件（実数は現assetsから）を個別照合。以前のDEPENDENCY_INVENTORY.csvの版/ライセンスもクロスチェック（古い値を無検証コピーしない）。FDD/SCD payloadとmanifest、全SHA256SUMSの一致、出力の余分/欠損、runtime/native license範囲を確認。実ファイル参照に基づきUNKNOWNの解消を目標。真の欠落時は個別に理由を明記。配布scriptを無関係に再設計しない。tmpのみ、公開/署名なし。B独立commit。

## 4. C：前回追加機能の具体的な回帰を修正
### C1 QuickSearchページボタン（必須）
MainViewModel.Search.csのCanPrevious/CanNextQuickSearchPageは!IsQuickSearchRunningに依存する。RunSearchForYearAsyncでApplyとPropertyChangedを行う時点はまだrunning=true、FinishQuickSearchはIsQuickSearchRunning=falseだけ変更する。MoveQuickSearchPageCoreAsyncのfinallyには両プロパティ通知があるが、初回検索/refreshのfinallyにはない。MainWindow.xamlはIsEnabledを両プロパティに直接bind。検索終了後「次へ」が無効のままになる可能性を実装とtestで検証し、IsQuickSearchRunning変化時の依存通知を一元化する最小修正。latest-wins、旧generation終了時に新検索runningを解除しないこと、cancel/close/restore/refresh/例外/0件/201件以上/最後のpageを確認。page stateだけのtestでは通知欠落を検出できない。実ViewModel property changeを検証するWindows test sourceと可能な純Core本番状態試験を用意。Windows実binding操作は別受入。query/year/filter変更時の旧snapshot誤使用を確認。I-009/011に反映。
### C2 月表示UIA
MonthEventLayerAutomationPeer.GetChildrenCore/GetSelectionは呼出毎に新しいsegment peerを生成する。同一予定peer identity/selection containerの整合、古いpeerの操作、無効/非表示/画面外、thread/dispatcher、selection・focus・structure change通知、同一予定の複数segmentを静的確認。必要な最小修正とWPF向け回帰test sourceを追加。UIA/NVDA実行はWindowsで受入。前回のDrawingContext/keyboard/peerを全面再設計しない。アクセシビリティを既に完全合格とみなさない。
### C3 繰り返し検索は安全優先
前回、全mutation/restoreを安全に無効化できるcache契約がないため再利用を見送った判断は妥当。無条件cache導入禁止。まず合成SQLiteで日本語/文化/密なRRULE・RDATE/EXDATE/EXRULE・移動/削除例外・取消・DB reader解放、100k通常QuickSearch初/次pageの実本番経路と結果一致、allocation/時間を測る。測定結果から実用上の問題がある場合のみ、同一DB read snapshot内で候補state fingerprintを比較し変更がなければ有界expanded result再利用など最小方式を検討。全必要field/identity/culture/TZ/設定/restore/最新世代を検証できる契約がある場合のみ本番接続。大規模schema変更/全writer refactorを無理に行わない。安全性を証明できなければ現50,000 work budgetの正確な再展開を維持し、具体的な計測と技術制約として記録。未達を隠さない。

## 5. D：残りのCloud作業と終了判定
- 前回同期センターのoperation単位診断とshare-safe exportは実装済み。再実装不要。診断の孤児/multiple/duplicate/clean行と復元・同期競合時に誤解決しないこと、詳細CSVに認証情報や生エラーを含めないことを監査で確認。安全な既存Held/OutcomeUnknown照合、one-use approval、If-Match/CAS、全create入口/recurrence split再起動、text mergeを維持。未達の具体テストを閉じる。日時group/色mergeは安全な信頼baselineがある場合のみ。無断のデータ破棄、別ID POST、重複自動統合禁止。Google認証は既存client_secret.json/OAuth broker/Calendar scopes/DPAPI CurrentUser/既存token path/single-accountを維持。追加scope・別client必須化・既存token削除禁止。
- I-030 AsyncRelayCommand呼出箇所全確認と利用者向け例外通知、I-018 DST overlap候補選択はA/B/Cに支障のない独立完結sliceとして対応。通知/restore/CSVの完了済み機能は繰り返さず、具体的な未検証条件だけ実施。手動復元手順、同期/通知/restore競合、shutdown owner/timeoutを監査。平文警告維持。任意暗号化・複数アカウント等の追加仕様はユーザー判断に分け、強制変更しない。
- 前回公式NuGet 121行/32 unique ID-version match0（2026-12-02T11:52:45Z取得）は依存版が同じなら取得日時付きで再利用、FDD外部runtime/SCD同梱runtime/nativeの実versionと公式advisory評価範囲を記録。必要時のみ再取得。失敗CLI反復なし。Actions tag pinは公式SHA確認時のみ。Actions起動なし。
- ISSUE_REGISTER全件を現版でCloud実装完了/Cloud試験済み/実装未完/試験未実施/Windowsのみ/仕様判断必要に分ける。Windows受入（WPF/IME/DPI/複数monitor/keyboard/UIA、IPC/tray/音、DPAPI/ACL、旧client_secret/token、更新/復元、実Google別承認）を整理。安全保留の制約と未実装を混同しない。
- 各slice関連試験、最終Linux Core全suite（433基準）、Release Windows cross-build（worker異常時は原因記録し-m:1等で再試行）、Windows tests compile、git diff --check、Bで最終FDD/SCD実publish/hash/license、独立差分レビュー（不可なら自己レビュー範囲を記録）。実Google/OAuth/ユーザーDBなし。main変更/PR merge/release/署名なし。各commit [skip ci]、可能ならci.skip Push、remote SHA一致確認。
- 報告は開始時40件の閉鎖数を新規追加数と分ける。A1～A3実績/具体残件、B原因・実package metadata照合、C1のproperty通知とtest、C2/C3試験/性能・残る制約、D残Cloud作業とWindows固有受入、全test/build/publish、commit/Push。Cloud未完がある限りローカルへ引継がない。次回は具体残件のみ。