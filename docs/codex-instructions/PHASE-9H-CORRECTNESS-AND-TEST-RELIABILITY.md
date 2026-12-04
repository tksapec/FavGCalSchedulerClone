# Phase 9H — データ移行・選択同期・検索・テスト信頼性の修正

> Superpowersのsystematic-debugging、receiving-code-review、test-driven-development、executing-plans、verification-before-completionを実際に使用。利用可能ならrequesting-code-reviewも適用。無制限な再委任・全体再レビューの反復は禁止。

**Goal:** Phase 9Gで残った、Cloudで検証可能な具体的な6項目を解消する。ChatGPTがレビューと指示、Codexが実装・実行検証を担当。
**Architecture:** 既存のCore/Application/Infrastructure/WPFの境界と安全保留・CAS・stable ID・atomic saveを維持。WPF依存の動作は可能な限り製品と共通の純.NET経路で検証し、Windows実行と区別。
**Tech Stack:** .NET SDK 10.0.404、SQLite、xUnit、Google Calendar SDKのfake、WPF。既存の依存バージョンを維持。
**Spec:** COMMON.md、PHASE-9G-REVIEW-REMEDIATION.md、PHASE-9G-CHATGPT-REVIEW-ADDENDUM.md、docs/renewal/FINAL_INDEPENDENT_REVIEW.md、FINAL_REVIEW_REMEDIATION.md、WINDOWS_ACCEPTANCE.md。
対象: renewal/develop a51d653d17bcec618472b6b1ad2e796f367fa6a1。main ec1ebc34f290ef42844c4c852f7da2057bd3255a。候補branch b8a56a02505efeaa06d9dd1b16f841e073eff803 は参考専用、変更・merge/cherry-pick禁止。
前回実績: Core471 pass、Windows Release cross-build 0 warning/error、PowerShell 7.5.4 fixture、FDD66/SCD523 checksum一致。今回これらを再実行したと偽らない。Phase9GでR-001〜004とR-008の取消伝達は実装済。R-008の大量展開/停止待ち問題は残る。過去報告書にR番号の重複があるため本工程はH-01〜06で管理する。根拠はファイル名・関数名と報告書節で照合。

## Global Constraints
- 使用モデルはユーザー指定のGPT-6 Lunaとする。推論強度はCOMMON.mdに従い原則「軽」、必要時のみ「中」。サブエージェントも同じモデル・推論強度の制限を適用する。ユーザーの明示許可なく他モデル・上位モデルへ変更しない。設定を変更できない場合や実行環境の表示が異なる場合は事実を記録し、モデル・推論強度を確認できなければ未確認とする。不要なサブエージェント起動を避ける。
- AGENTS.md、git remote/status/HEAD、既存差分、SDK、worktreeを確認。基準差異は保全して実差分を確認。指示書branchは参照専用。
- 各H項目は独立した完結可能な作業。再現→失敗確認→最小修正→対象テスト成功→差分確認→個別commit。既存のテスト/fixtureを再利用。未再現の推測のみで設計変更しない。構成制約で実行できない項目は具体的理由と残件を記録し、他の項目を継続する。
- 実Google/OAuth/実ユーザーDB・token/client_secret不使用。既存認証方式、scopes、DPAPI CurrentUser、AppData互換を維持。main、PR、release、公開、署名、Actions起動、force push、無断削除・上書き禁止。
- 今回はH-01〜06の具体的対応に集中。全体独立監査を再度一括で実施する必要はない。既存の全ファイル独立レビュー未完了を完了に変更しない。新規重大欠陥は証拠を保存し、必要な最小修正だけ行う。

## Task 1 H-01 旧FavScheduleの破損レコード無警告欠落（優先高）
根拠: FINAL_INDEPENDENT_REVIEW.md「追加レビュー結果」項目3（同節R-004。Phase9GのCSV R-004とは別）。正常header/record markerのlocation長異常でproduction parserがrecordを黙ってskipする合成再現報告あり。現行 FavGCalSchedulerClone.App/Services/FavGCalSchedulerImportService.cs:22-52,55-110,321-342,372-432,464-503。AnalyzeAsyncはファイル例外のみ集計し、TryParseEvent=falseを集計しない。ImportAsyncはAnalyze後再parseするため二重計上/変更された入力に注意。
- [ ] 既存 FavGCalSchedulerClone.Tests/FavGCalSchedulerImportServiceTests.cs のCreateFavCalBytes等を参照し、正常recordと長さ不正recordの混在、正常0件、MissingTodoMetadataの別カウントを合成再現。parse error count>0、警告、正常record保持、異常record不保存をassert。Coreに製品parserを実際にリンク/参照できるか確認し、WPFなしでproduction経路を実行する。Windows依存のfixtureは切り出し、パーサ複製禁止。
- [ ] ParseFavCalAsyncの戻りを内部の解析結果(events, rejected record count, bounded warnings等)に変更し、Analyze/Importで観測された失敗を反映。ファイル例外とrecord失敗、復元不能ToDoを混同しない。同一解析の再実行で件数を二重加算しない。実際に読み取った入力を基に結果を返す。FindEventPositionsのheuristicで除外されるcandidateまで完全検出できると主張しない。
- [ ] ReadFavString/ReadGoogleEventIdがrecordEndではなくファイル末尾を境界にする点も確認。次recordへ越境する合成fixture、切断・不正長・正常空欄・旧形式のoptional fieldを比較し、既存形式互換を維持した境界検査を実施。破損Google IDが新規作成に誤分類される場合は安全に保留し、IDを推測で修復しない。全入力を無条件で拒否する変更は避ける。
- [ ] FavGCalImportDialog.cs:143-155 の解析表示、MainWindow.xaml.cs:1580-1605の完了表示で、欠落件数と理由が利用者に伝わること。解析時と実取込時に入力が変わった場合は再確認または安全停止。警告に予定本文や秘密情報を含めない。正常/異常混在のDB結果とintent数を検証。
- [ ] 対象テストを実行しcommit。

## Task 2 H-02 選択再同期の復旧後snapshot（優先高）
根拠: 9F追記項目5（同節R-006）。FavGCalSchedulerClone.Application/Services/GoogleCalendarSyncEngine.cs:307-388 SyncDirtyEventsAsync。RecoverUncertainCreatesBeforePullAsync後にcalendarDirtyを再取得するが、selectedDirtyを古いdirtyEventsから作っている。
- [ ] 既存 GoogleCalendarSyncServiceTests.cs、SyncPersistenceCoreTests.cs、SyncEditRaceRegressionTests.cs、RecurrenceExceptionRecoveryRegressionTests.cs のfakeを参照。OutcomeUnknown stable-ID create（remote存在、marker/binding一致）後、local editを保持したdirty rowを復旧し、選択したlocal IDだけを再同期するfixtureを作成。復旧後remote ID/ETag/revisionを観測。現行のskip/不必要なlookup/古いplanを実際に再現できるか確認。
- [ ] 成立時は復旧後のcalendarDirtyからselectedDirtyを抽出し、localIdsの選択制限、calendar境界、unresolved-create保留を維持する。復旧でcleanになったrowは再送不要。復旧後の変更は最新CAS/ETagで再確認。未選択dirty rowに意図しない書込みをしない。新規POSTを重複させない。approvalのone-use/revision/ETag/binding確認を弱めない。
- [ ] 合成HTTP/SQLiteで、同一stable ID、POST回数、remote update数、dirty状態、競合保留、別calendarの継続を確認。Coreで実行しcommit。再現せず既存保護で安全に完結する場合は反証と残制約を記載。

## Task 3 H-03 CSV/legacy保存確定後の表示失敗（優先高、Phase9G R-009）
根拠: MainViewModel.ImportExport.cs:75-87、142-151。DB atomic save/import成功後のRefreshCalendarAsync、legacyでは設定保存・ReloadAvailableCalendarsも例外を起こし得る。MainWindow.xaml.cs:1028-1051 は例外を「インポート失敗」、1580-1606は「取り込みに失敗」と表示。実行再現は未実施。
- [ ] 実production saveを成功させ、post-commit refreshだけに故障注入できる最小seamを用意。CSVのlocal-only/intent付き双方で、保存件数1、intent 0/1、画面更新失敗の明示、一般的な「インポート失敗」への誤分類なし、自動再保存なしをassert。save自体の失敗は従来どおりrollback/失敗。commit直後の取消も保存済みを否定しない。pure orchestrationを共有可能ならCoreで実行し、WPF callerの検証はWindowsコンパイル/受入へ分離。
- [ ] SaveEventsAsync成功とpost-commit UI更新を別の結果として返す。既存resultの保存済み件数/errorsを維持し、追加のwarning/statusで「保存済み、表示更新に失敗。再取り込みせず再表示を実行」等を表示。すべての例外を握り潰さず、真の保存失敗と区別。例外全文の露出を避ける。
- [ ] legacy側はイベントsave、settings persist、reload、refreshの各境界を区別。settings失敗をイベント未保存と表示しない。イベント保存後のcompare等の失敗経路も確認。重複抑止を理由に自動再取込をしない。H-01の結果/警告との整合を維持。
- [ ] 影響callerを確認し、保存前・保存後・設定部分失敗・refresh再試行・取消のテストを実行可能な範囲で実施、commit。

## Task 4 H-04 クイック検索の検索語とページstate（優先中）
根拠: MainViewModel.cs:303-311はSearchQuery変更でCancelPendingSearchのみ。MainViewModel.Search.cs:104-123,132-148,186-205は旧page stateを保持し、Refresh/Moveは現在のSearchQueryを使う。検索結果scopeは年のみ。既存 QuickSearchConcurrencyRegressionTests.csはpending中のquery変更を検証するが完了後変更→pageは不足。
- [ ] 201件以上のquery Aの結果を確定し、検索語Bを入力しただけでページ移動/自動refresh/選択操作を試験。AとBで件数・IDが異なるfixture、空文字、同語再実行、年/view変更も確認。画面の入力と結果を誤認しないことをassert。
- [ ] 方針: 明示的に検索を実行するUIを維持。入力語変更時に旧結果を無効化し、古いページ・選択・snapshotを利用できないようにする（または実行済みqueryを結果に明示し、ページ/refreshはそのqueryを一貫使用する設計が既存操作に適合するなら採用し理由を記録）。新query+旧snapshot/pageの組合せ禁止。ClearCurrentYearSearchのSearchQuery=""とview復帰の再入に注意。最新結果のみ公開、cancel、buttons/property notification維持。検索を入力毎に自動実行する仕様変更は不要。
- [ ] stateを純.NETで検証できる場合はCore追加。ViewModel/実UIはWindows test compileと受入。既存QuickSearchPageStateTests/LatestSearchRequestCoordinatorTests/Search concurrency regressionを回帰。commit。

## Task 5 H-05 DB復元crash probeの実行構成（優先中）
根拠: Core.Tests/BackupRestoreProcessCrashTests.cs:110-131の子dotnet testがRelease固定。親Debug/独自出力で古いReleaseを検証するか起動失敗。9F追記項目2（同節R-003）。
- [ ] 現在の親assemblyと子probeの構成/実体を確認。隔離した作業領域のDebug-onlyとReleaseで再現。旧成果物を無断削除しない。
- [ ] 子は実行中の同一テストassemblyを対象にする方法（dotnet vstest assembly + filter等、SDK実挙動確認）または親の正確なbuild構成/出力を渡す方式を採用。親と子が同一assembly identity/hashを使う証拠を残す。実際のchild process kill、4 swap boundary、journal/rollback/WAL/SHM、timeout/cleanup/環境変数隔離を維持。probeが通常suiteで意図的に何もしないことと実子probeの成功を区別。
- [ ] Debug/Release両方で4境界試験を実行。実行ログ、子assembly path/identity、exit/timeoutを記録。commit。

## Task 6 H-06 古いWindows source test（優先中）
根拠: FavGCalSchedulerClone.Tests/StartupShutdownRegressionTests.cs:17-23,101-119。旧StartAsync() literal、await startup.StopAsync literalを期待するが、ApplicationStartupService.csはStartAsync(cancellationToken)、App.xaml.cs:353-354はTask.WhenAll内のstartup.StopAsync(token)。現行sourceに旧literalなし。クロスビルドはassert実行でない。
- [ ] テストが要求する安全性（初期化途中dispose、終了時settings flush順序、DB maintenance中終了拒否、全owned task drain）を明文化。既存AppStartupTests、AsyncOperationTrackerTests、RestoreMaintenanceBoundaryRegressionTestsの重複/不足を確認。
- [ ] 可能な範囲でstate/orderingの実動作試験に置き換える。source testを残す場合も現行のawait/WhenAll/CTS/guardの契約を意味のあるassertで検証し、単にassert削除・always-pass・製品を旧literalへ戻す変更は禁止。Windows実行不能は明記し、Windows test compileのみを成功と報告。Coreで実行できる共通動作は実行。関連source-only assertionsの陳腐化を対象範囲内で確認。commit。

## 終了ゲート
- [ ] 前回のR-003報告に「大小文字衝突fixtureを追加」とあるが、352ff3a→a51d653の実diffで確認した新fixtureは同一basenameのroot/nested組。case-only collision独立fixtureの有無を確認し、なければ追加（case-sensitive LinuxでLICENSE.txtとlicense.txtを別pathに作りWindows出力名・hashの一意性を確認）。報告を実際の証拠に整合。配布処理そのものは不要に変更しない。
- [ ] Core全suite（471基準、追加件数/skipを明記）、Windows Release cross-build/Windows test compile、git diff --check。H-05のDebug試験も別記。配布script変更があればPowerShell fixtureとFDD/SCD本番発行・全hash確認。変更がなければPhase9G配布結果を再利用して今回未実行と明示してよい。
- [ ] docs/renewal/PHASE_9H_RESULTS.md を作成。H-01〜06の再現/反証/修正/テスト/未確認、優先度、各SHA、実行コマンド・件数・exit codeを記録。PROJECT_STATUS、ISSUE_REGISTER、現行監査台帳、Windows acceptanceへの追加・変更を照合。既存記録を消さない。新規ファイルは台帳の対象/自己除外を明示。全体独立監査は未完了のまま扱う。
- [ ] 後続Cloud候補としてR-005 OAuth、R-006 CTS、R-007/013 recurrence parity/性能、R-008/014通知負荷・停止待ち、R-010分類、R-012 cross-instance restore、R-015診断privacy、R-004性能実測を個別に残す。R-011 Windows UIAとDPAPI/ACL等はWindows限定実行として区別。これらを今回のH-01〜06完了に混ぜず、未解決のまま引継ぎ可としない。既存Cloud必須の未完了がなくなるまで後続工程をChatGPTが判断。
- [ ] 検証済み変更と管理資料だけをrenewal/developへ非force commit/push。全commit [skip ci]、可能ならci.skip、workflow履歴とremote SHA照合。main/候補/指示書変更なし。利用枠制約が出た場合も完了sliceと未着手/再開箇所を保存し、成功を偽らない。
- [ ] 日本語で結果を返し、ChatGPT再レビューで停止。ローカル移行なし。
