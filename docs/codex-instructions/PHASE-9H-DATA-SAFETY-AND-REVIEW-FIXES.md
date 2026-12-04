# Phase 9H：データ保護優先・独立レビュー指摘修正計画

> Superpowers: receiving-code-review → systematic-debugging → test-driven-development → executing-plans（または利用可能な独立reviewerを用いた実行）→ requesting-code-review → verification-before-completion。実際の利用手順を確認する。

**Goal:** ChatGPTの具体指摘をCloud Codexで再現・修正・検証し、ローカル移行前のデータ保護を優先する。
**Architecture:** 既存Core/Application/Infrastructure/WPF/SQLite責務を維持し、DB書込み境界、入出力境界、通知・同期の結果確定境界で最小限の修正を行う。前回の未検証候補は参照素材であり、そのまま統合しない。
**Tech Stack:** .NET 10、WPF、SQLite、Google Calendar SDK、PowerShell 7。
**Spec:** COMMON.md、PHASE-9G-REVIEW-REMEDIATION.md、PHASE-9F-INDEPENDENT-FINAL-REVIEW.md。本書優先。

## 基準と実行制約
- renewal/develop: 352ff3a790953b3694b2b465987031084a40a609（383ファイル）。製品コード基準 a1e2661f91ba3551c4b0131f587154ab8908320f。
- main: ec1ebc34f290ef42844c4c852f7da2057bd3255a。
- 参照専用の未検証修正候補 renewal/chatgpt-review-repair: b8a56a02505efeaa06d9dd1b16f841e073eff803。docs/renewal/CHATGPT_REVIEW_REPAIR_CANDIDATE.md参照。5指摘の差分/テストを確認し、各修正を適切に再現・採用/修正/却下する。候補全体のmerge/cherry-pickを無条件に行わない。候補branchを削除しない。
- 前回9F独立レビューは1/382完了、Core469成功、Windows cross-build成功（前回報告）。今回ChatGPTは対象ファイルの部分精査・既存指摘の反証を実施。全体レビュー完了、P0/P1不存在、今回の実動作成功は主張しない。
- GPT-6.2 Terra・軽を使用する指定を維持。モデル・推論強度変更禁止。確認不能なら明記。Superpowers実利用スキルを記録。独立agentは利用可能かつモデル制約を満たす場合のみ。手順/テスト/結果を永続記録し、過去のように全体レビューを理由として具体修正を未着手のまま終えない。
- 最初にremote/HEAD/status/AGENTS/既存差分/環境を確認。指定SHAから変化があれば差分を点検して実対象SHAを記録。既存変更を保護。実Google/OAuth/client_secret実物/実ユーザーDBは禁止。合成データのみ。現行client_secret/scopes/DPAPI/既存token互換を維持。main/PR merge/Actions/公開/署名/force push禁止。
- 先にTask A～Dの具体指摘、次にE、最後にFの横断確認。各独立単位でRED→GREEN、関連suite、差分review、commit [skip ci]、安全な非force Push（ci.skip可能時）。失敗箇所は原因と再開点を記録して他の独立作業を継続。検証未達の製品変更を完成扱いでPushしない。指示書branchはマージしない。

## Review Focus
1. ユーザーが保存先として実DB/WAL/SHM/復元保護マーカー・token等を指定した際に元ファイルを破壊しない。
2. 取込・出力の途中失敗、取消、保存後refresh失敗の結果を正しく識別し、重複取込を誘発しない。
3. 旧データの曖昧な同一性、既存のローカル変更・削除、取込確認後の変更で上書きしない。
4. 破損した旧バイナリが次のrecordを読み込んだり、資源を枯渇させない。
5. 同一通知キーの複数候補、通知直前の取消、結果不明時に外部通知を重複実行しない。

## Task A（優先）：R-013/P1・R-014/P2 出力先保護とCSV原子置換
根拠（基準SHA）:
- App/Services/BackupService.cs:24-74 CreateBackupAsync はdatabasePathをコピー後、File.Move(tempZipPath, backupZipPath, true)。同一パス/保護対象検査なし。
- Core/Services/CalendarCsvService.cs:28-51 ExportAsync はFileMode.Createで保存先を先に切り詰め、行単位でcancel。既存ファイルを保護しない。
- App/ViewModels/MainViewModel.BackupRestore.cs:15-24 と MainViewModel.ImportExport.cs:15-24 は保存先をそのまま渡す。MainWindow.xaml.cs:886-914,1059-1073 のSaveFileDialogはAll filesを許容。AppPaths.cs:4-16 実DB/token/holiday/window placement。
- Windowsで使用中のファイルは共有違反で防がれる場合があるが、DB接続が閉じた条件では上書きし得る。実データで再現禁止。P1はデータ損失リスク、実ユーザー事故は未確認。

- [ ] 既存 BackupServiceCoreTests.cs、CalendarCsvImportSafetyTests.cs に合成DBの同一path、正規化等価path、-wal/-shm/-journal、restore-recovery.json を保存先にした拒否試験を追加。UI/ViewModel側のCSV保存先検査もテストする。既存DB/sidecar/marker/hash/件数は不変。token/client JSON/設定/稼働中のリカバリファイルなどの保護対象を実AppPathsと使用中pathから確認する。シンボリックリンク/junction/Windows大文字小文字/ハードリンクを含むaliasは、OS対応範囲と安全な拒否条件を明記。通常のユーザー指定フォルダへの正常exportは維持。
- [ ] CSV既存出力にsentinelを置き、事前cancel/書込み途中例外/取消/置換失敗で元ファイルbyte一致、正常時BOM/CSV内容一致、temp残留なしの試験を作成。実装前にRED確認。
- [ ] 保存先の共通保護判定を製品のI/O境界に配置し、BackupService直接呼出でもDB/sidecar/markerと衝突しない。CSV汎用サービスにAppPaths依存を持ち込まず、呼出側で稼働中DB・token・認証JSON等を守る。安全なpath照合、正規化と別名リスクを区別。必要なら既知の保護対象ディレクトリへの書込みを拒否。復元入力についても自分自身や保護ファイルを誤指定する経路を確認する。
- [ ] CSVは同一ディレクトリのCreateNew一意tempへ全データを出力し、writer/stream完了・取消確認後に既存出力を原子的に置換。失敗時は自分のtempのみ削除。既存CSV formula対策/BOM/並び順/件数を維持。backupも最終置換前の取消と保護検査を確認。Windowsのalias、共有違反、junctionの実挙動は受入へ別記。
- [ ] 実動作fixtureを実行、DBの整合性確認、回帰・差分review、独立commit。

## Task B（優先）：R-015/P1候補・R-016/P2候補・R-009/P2 取込確定境界
根拠:
- App/Services/FavGCalSchedulerImportService.cs:68-90,123-217,232-239：Google ID/重複検索で取得した既存eventオブジェクトを直接変更してstageするが、AtomicWriterへexpectedEventsを渡さない。比較ZIPの読込を挟むためsnapshot古化の余地。CalendarRepositoryAtomicWriter.cs:63-71,205-251には既存CASがある。ViewModelのgateだけで全書込が排他かを追跡。FindEventByGoogleEventIdAsync (CalendarRepository.cs:688-710) はLIMIT 1かつdeletedを除外しない。FindDuplicateEventAsync:811-840はLIMIT 1。曖昧mapping/削除済み/異なるGoogle IDの内容一致時に選択・補正してよいか要検証。
- MainViewModel.ImportExport.cs:97-151,154-284：取込前にAvailableCalendarsを変更し、_settingsを直接変更してSaveOAuthPathAsync、任意PullAsync。その後にimport、設定保存、画面更新。失敗がどの段階まで反映されたか区別しない。PullAsync (Application/Services/GoogleCalendarSyncEngine.cs:542-592) はCreateBoundClientAsyncでbindingを確認するが、各calendarの失敗を記録して取得件数だけ返し、実際のlocal DB更新とcreate復旧も行う。単なる読取り確認ではない。
- MainViewModel.ImportExport.cs:75-86 CSV commit後RefreshCalendarAsync、MainViewModel.CalendarNavigation.cs:229-307 はDB読込/BeforeRefreshTodos等の例外が上がり得る。MainWindow.xaml.cs:1028-1049 がすべて「インポート失敗」と表示。legacyも1578-1609で同種。
- [ ] FavGCalSchedulerImportAtomicityTests.cs、RepositoryAtomicityCoreTests.cs、必要なViewModel Windowsテストに、旧取込の既存row取得→別操作でtitle/description/revision変更→commitの順序をbarrierで再現。現在の変更を保持し、古いsnapshotからの全row上書きを拒否。deleted/重複Google ID/異なるremote IDの内容一致に対し不正な復活・紐付け・intent作成なし。正当な既存色/ToDo補正は維持。
- [ ] 正常にstageした既存rowの変更前snapshotを一度だけ保存し、AtomicWriterのexpectedEventsで同一transaction内確認。既存IDと新規ID混在時、現行expectedNewIdsは全件新規を要求するため、そのまま混在batchに渡さない。必要なら既存APIを互換維持した明示的なmixed batch検証を追加し、新規IDの既存row/intent衝突もtransactionで拒否。重複mappingは安全保留し無条件にmerge/deleteしない。
- [ ] 設定反映の実経路（SaveOAuthPathAsync、settings revision、calendar selection、遅延保存）を確認。破損INI/比較ZIP、取消、pull失敗、insert fault、設定保存faultで何が変化するか故障注入。旧設定・calendar selectionはstagingし、失敗時に他の新しい設定を巻き戻さない。ユーザーに明示承認されたOAuth設定・pull等の独立済み処理は事実を表示し、無断でGoogle側をrollbackしない。pullはbinding確認・結果/部分失敗の評価を行い、確認失敗を成功とみなさない。ローカルのみ取込の選択は新規Google登録intentなしを維持し、既存Google変更の扱いと任意pullの副作用を明示。認証再設計はしない。
- [ ] CSV/legacy取込のDBcommit成功後にrefresh失敗する試験を追加（BeforeRefreshTodos等の既存hookを確認）。保存確定件数とrefresh警告を別状態として返す/表示する。再取込を勧めず再読込/必要時再起動を案内。DB失敗では従来の失敗扱い、commit成功後は二重保存しない。既存BackupRestoreの「復元済み・再起動必要」の区別を参考にする。
- [ ] 合成fixtureでRED/GREEN、既存取込/同期/CAS/rollback試験、独立commit。Windows専用のUIテストはcompileと未実行を区別。

## Task C：R-017/P2 旧FavGCalSchedulerファイル解析の資源・境界保護
根拠:
FavGCalSchedulerImportService.cs:22-50,255-336,338-431,464-503。DiscoverCalendars→ReadHeader File.ReadAllBytes、ParseFavCalAsync File.ReadAllBytesAsync、Analyze後に再parse。ファイル全体サイズ/総サイズ/件数制限が見当たらない。FindEventPositionsは全体scan、ReadFavString/ReadGoogleEventIdはbytes.Lengthだけを上限とし、recordEndを越えて次recordを読む可能性。TryParseEvent falseはeventsに追加されず、全体parse errorに計上されない場合がある。schedule.iniは絶対path/外部pathを許容し、旧版仕様上必要な場合があるため一律禁止しない。
- [ ] 旧版fixtureを確認し、正当なlegacyデータ互換を保つ境界仕様を決める。複数file、切れたrecord、次recordに跨る文字長/ID長、未知kind、巨大file/多数records、取消、source変更、外部参照のテストを作成。解析と確定時の対象path/件数差異を明示。誤解析を正常件数として見せない。
- [ ] bounded read（実際の読込bytes上限も検査）、合計/record/work上限を根拠付きで設定。巨大fixtureは実際に大量メモリを確保せず注入可能な上限で検証。header抽出に不要な全file多重読込を削減。recordEndを文字列/ID読込に渡し、checkedまたは差分による境界比較。破損recordを次recordへ跨がせない。解析不能と復元不能ToDoを区別して報告。正規legacyのpadding/末尾形式/Encoding/色/ToDoを維持。外部pathは意図された参照を確認できる明示表示/承認にし、任意の秘密ファイルを解析しない。異常時の既存データ不変。
- [ ] FavGCalSchedulerImportServiceTests.cs・FavGCalSchedulerImportAtomicityTests.csと合成byte fixture。Cloudで実行可能な純.NET parser試験への接続を検討し、不要な構造変更はしない。Windows-onlyは別記。独立commit。

## Task D：R-018/P2候補・R-008 通知重複と取消
根拠:
ReminderNotificationService.cs:310-322,513-586,1225-1232、TodoReminderPolicy.cs:23-27。dueNotificationsを全件作った後にattemptsに基づく一括除外を行い、dispatch loop内では同じOccurrenceKeyの最新状態を再確認しない。同一キーが複数候補に含まれる場合、先のDelivered/OutcomeUnknownを書き換えて再dispatchし得る。RecurrenceExpansionService.cs:51-54,100-159,170-177,225-231 では複数masterとの一致や同originalの複数例外により重複/曖昧な候補の可能性。実際に生成される条件は未再現。キーにcalendar IDがないのは移動後の通知互換に関係し得るため単純変更禁止。
- [ ] ProductionReminderServiceTests.cs に同一キー重複候補を返す合成repository/series fixture、同一チェック内のDeliveredおよびOutcomeUnknownの再発火抑止、別チェック/再起動、snooze/複数reminder/ToDo、別calendarで真に異なる通知が抑止されないことを追加。識別衝突なら誤通知と通知漏れ両方を避ける方針を決める。基準コードで再現できる条件を記録。
- [ ] dispatch前に最新attempts/fired/snoozedと当該チェック内の処理済みキーを確認、明確な同一通知を1回に限定。identityが曖昧なら無条件選択ではなく保留と可視化。既存ledgerの互換を維持し、キー変更は移行仕様なしに実施しない。診断の件数/理由を整合。任意の再送を行わない。
- [ ] 候補b8a56a0のR-008差分を確認し、CancellationTokenのDB load/recurrence expansion/候補loop/dispatch開始への伝達をRED→GREENで検証。既存テストのCheckDueRemindersAsyncは取消を正常扱いする点、InFlight後のcancelはOutcomeUnknownに復旧する点を維持。取消で実際に送信済み通知を未送信扱いしない。timer StopAsync/maintenanceは別のlifetime境界であるため停止時間改善を保証しない。
- [ ] 31日間のint.MaxValue展開、series×exception検索、due list Remove/FindIndex/Firstの負荷を合成測定。必要なら同一結果を保つindex化と取消チェックを追加。上限で黙って通知を欠落させない。通知候補の大量展開対策は別の安全な変更に分離可能。関連テスト、独立commit。

## Task E：前回候補の採否・既存指摘の整理
- [ ] R-001～004は候補b8a56a0の9ファイル差分とfixtureを参照。PHASE-9GのA/Bに従い、PowerShell7 guard、宣言license basename、同一package内のcase-insensitive衝突、ID HashSet線形化を実際のRED/GREENまたは性能比較で確認。CSV ID条件テストは旧コードでも正常に通る回帰テストであり、性能改善のREDではない。1k/10k/25kでpreflight比較を測定、実SQLite書込と区別。旧版保存/rollback/manifestを維持。候補の未実行テストを無条件に合格にしない。
- [ ] R-005～007、R-010～012はPHASE-9Gの調査を継続し、成立するもののみ修正。R-012のOpenConnection:2216にもjournal guardがあり、Initializeだけの不足という指摘は撤回。別instance/processのTOCTOUは再現が必要。R-010の現行主要push/cleanup/merge文字列は分類に合致する経路があるため実際の誤分類がなければenum化を強制しない。R-007/R-018は共通fixtureを活用し重複修正しない。R-009/R-008はTask B/Dへ統合。UIA/DPI/DPAPI実動作はWindows受入へ。
- [ ] 既知の36件問題台帳と照合し新規IDの重複/既存解決済み/仕様制約を分離。R-001～018の全件に採用/反証/修正/未検証/別承認の状態と根拠を残す。

## Task F：検証・残存独立レビュー・引継ぎゲート
- [ ] scripts/cloud-env.sh check/restore/test/buildを実行。SDK10.0.404基準、Core469は前回値。実際の新規件数・skip・失敗・exit code、Windows compileと実行の区別を報告。PowerShell7で scripts/tests/Test-ReleaseLicenseMetadata.ps1、FDD/SCD実際のpublish-release.ps1とmanifest/hash/notice、旧出力保護を確認。git diff --check。
- [ ] 既存全監査台帳381件を参照し、今回触れた関連経路と前回独立未確認範囲を実ファイルでレビュー。未確認を完了扱いしない。重要な追加問題は原因と再現テスト付きで最小修正。指摘のないファイルを形だけレビュー済みにしない。リソース制約で止まる場合、実施済みtask/対象path/次の開始点を記録し完了済み独立修正を失わない。全体を読み直すだけで具体修正を後回しにしない。
- [ ] docs/renewal/FINAL_REVIEW_REMEDIATION.mdに実測結果を追記または新規作成。既存9F報告と候補branch報告を保全。PROJECT_STATUS/ISSUE_REGISTER/AUDIT_COVERAGE_CURRENT等の必要差分を更新（自己参照除外明記）。最終reviewは開始SHA→最終HEADの全差分と回帰、残るP0/P1、未実施環境を評価。報告には適用したSuperpowers、モデル確認可否、指摘別のRED/GREEN、コミット/remote SHA、残件、引継ぎ可否。main、候補branch、instructionsを変更しない。GitHub Actions起動なしを確認可能な範囲で記録。
- [ ] ローカルCodexへはまだ移行しない。今回の修正が終わったらChatGPTレビューを待つ。未検証のコードの採用、実ユーザーDB/実Google/配布公開は別判断。

注: ここに記載した行番号は基準SHA上の位置であり、修正後は関数名で追跡する。今回の追加指摘は静的コードレビューに基づき、ChatGPT自身は動作再現・ビルド・全ファイル通読をしていない。重要度は発生条件/実影響の確認結果により修正する。