# Phase 9J–9K — 残課題解消、性能改善、全体独立レビュー、Cloud最終検証（統合指示）

## 目的・基準・作業の進め方
対象 renewal/develop @ 24da3da9d011b57ef2671910fa616c5d90a03b20。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 renewal/chatgpt-review-repair @ b8a56a02505efeaa06d9dd1b16f841e073eff803 は参照専用。
ユーザーの要望により、大きな一括指示としてJ1〜J7、K1〜K4を連続実施する。各sliceの完了ごとに停止してユーザーへコピペを求めない。内部で計画、対象テスト、レビュー、個別commit、進捗記録を行い、重大な仕様/権限判断、データ破壊の危険、実行枠/環境の真の制約がある場合のみ該当sliceを保留。独立した残作業は続行。最終結果をChatGPTへ返して停止し、ローカル移行はしない。
GPT-6 Luna・低（軽）を原則、必要時のみ中。サブエージェントも同じ制限。ユーザーの明示許可なしに別/上位モデルを使用しない。実際のモデル・推論強度が確認できない場合は未確認。不要なサブエージェントや繰返し全体監査を避ける。
Superpowersを実際に適用（using-superpowers、systematic-debugging、TDD、executing-plans、requesting/receiving-code-review、verification-before-completion等、利用可能な実体に従う）。レビューは実装担当の自己確認と区別した独立担当を必要範囲に割り当てる。利用不可は記録し、代替手順を示す。
COMMON.md、AGENTS.mdその他適用指示、PHASE-9H-CORRECTNESS-AND-TEST-RELIABILITY.md、PHASE-9I-DATA-SAFETY-AND-SYNC-RELIABILITY.md、docs/renewal/PHASE_9H_RESULTS.md、PHASE_9I_RESULTS.md、FINAL_INDEPENDENT_REVIEW.md、FINAL_REVIEW_REMEDIATION.md、PROJECT_STATUS.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、TEST_CLASSIFICATION.csv、WINDOWS_ACCEPTANCE.md、README、setup/publish手順を確認。R番号重複は根拠節と対象関数で識別。
Phase 9I基準: 10コミット、44変更ファイル、Core500/500、Windows Releaseクロスビルド0 warning/error、restore Release9/Debug7、現行監査台帳399/399との報告。独立レビュー全体は未完。過去配布証拠は9Gのもので、最終コードの配布物証拠ではない。ChatGPTは主要差分/経路の静的確認のみで再実行なし。
開始時 remote、branch、HEAD、git status/diff、作業環境、SDK、既存成果物を確認。異なるSHA/未コミット変更は保全。指示書はgit fetch/show等で読むだけ、merge禁止。既存機能・仕様・データ・設定・DB互換を保全。認証はclient_secret.json＋OAuthブラウザ方式、scope、固定token保存場所、DPAPI CurrentUserを維持。実Google、OAuth秘密、ユーザーDB、実tokenを用いず合成fixture/fakeのみ。無断の新機能・全面再設計・依存/TFM/schema更新、main/候補/指示書変更、PR、release、公開、署名、Actions起動、force push、破壊的reset/削除禁止。検証可能な最小修正、失敗時安全性、再現/反証、対象回帰、差分確認、個別commit。全commit [skip ci]。Push前にworkflow条件を確認、可能ならci.skip併用。既存変更を無断消去しない。

## J1 Phase 9I再レビュー — UIスレッドと保存確定境界（優先高）
静的根拠:
- Application/Services/ConfirmedImportWorkflow.cs: validateConfirmedAnalysisAsync(...).ConfigureAwait(false) 後に importAfterConfirmationAsync を呼ぶ。App/ViewModels/MainViewModel.ImportExport.cs はそのdelegateでStatus、AvailableCalendars（UI binding collection）、選択状態、refresh等を操作。WPF SynchronizationContextから離れた継続でUI操作を実行する候補。validateが同期完了した場合のみのテストでは見えない。RunExclusiveSyncDataOperationAsyncと実callsite、dispatcher/collection synchronization有無を確認。
- 同ImportExport.csのImportAsync成功後にApplyFavGCalSchedulerSettings(options.SourceFolder)をCapturePostCommitFailureAsyncの外で呼ぶ。File.ReadLines失敗（削除/アクセス拒否/IO等）やcollection変更例外がMainWindowの一般取込失敗catchへ届く可能性。H-03の保存済み誤表示が再発する経路。
- 設定sidecarは承認済みevent snapshotと別に後読込。9I報告も未判定とする。明示選択のGoogle照合Pull中のファイル変更では取込中止でもPull済みDB変更があり得る。安全なrollback不能という判断は妥当な前提とし、別操作であることを実行前にも明示する。無理に同期とimportを一transactionに統合しない。
実施: 非同期完了を強制する同期コンテキスト/dispatcher testで正しいthread復帰とpost-commit処理を確認。UI thread保持または明示dispatchを最小範囲で保証し、純Application層にWPF依存を導入しない。SQLite save成功後のini読込/設定適用/collection更新/設定保存/reload/refresh/取消/ログ失敗を故障注入し、保存済み件数/intentを保持し一般取込失敗を返さない。UI操作不可のCloudはCore共通経路実行＋Windows test compileを分離。設定sidecarの確認対象・差替え・読込境界を整理し、必要なら同じ承認時snapshotに固定、設定のみ失敗は警告、既存設定無断変更を防ぐ。明示Pullの実行有無、途中失敗/取消/入力変更後のDB副作用を誤認させない。旧I9-01/02の承認one-use・hash・安全停止を維持。Parser ReadAllBytes/保持eventの大容量負荷も実測し、合理的な防御と警告を検討、根拠のない上限を設けない。

## J2 Phase 9I再レビュー — DB restore coordinationの所有権、性能、失敗動作（優先高）
Core/Services/DatabaseRestoreCoordination.cs、App/Services/CalendarRepository.cs OpenConnection、BackupServiceと全直接SQLite openを確認。
静的根拠: DatabaseRestoreExclusiveLease.Disposeは_streamがnullでも同じintent pathのDeleteを実行するため、Aの二重Disposeが後続Bのintentを削除し得る（OS依存、Linux unlinkの再現を合成fixtureで確認）。所有権のある最初のDisposeだけが削除する契約とし、A→B→A再dispose→新規open拒否の決定的試験。OpenConnection catchはReleaseConnectionをconnection.Disposeより前に実行するため、Open成功後のcollation等の失敗時にnative handleが残る短い窓を確認。StateChange Closed/Brokenとnative handleの寿命、繰返しopen、すべての例外経路でleaseが実handleを覆うか検証。
EnterGateのWaitOne無期限、FileShare/名前付きmutexのWindows session境界、パスalias（case、symlink/junction、hardlink等）を調査し、実際にサポートするAppData配置での安全性、対象外を明記。外部SQLite clientや電源断を保証しない。mutex所有権threadを維持、ロック順序、取消、二重restore、stale lease、journal、SQLite busy、IO/ACL failureを確認。mutex/lease fileの毎open同期書込みFlush(true)とPooling=falseによる通常検索/表示/同期/通知の速度回帰をJ5で計測。安全性を弱める最適化は禁止。変更が必要な場合はfixtureと実行証拠を添える。Windows固有のsharing/mutex session/ACLは受入に残す。restore Debug/Release実行、child probe、DB/WAL/SHM、stale process、atomicityを維持。

## J3 繰り返し予定の正確性と処理性能（R-007/013、I-010/I-020）
App/Services/RecurrenceExpansionService.csではmasterごとに全例外をWhere(BelongsToMaster)しておりseries×exceptionの走査。CoreのRecurrenceSetExpander、検索・カレンダー表示・通知の全callsiteを確認。calendar ID＋local/remote parent IDの索引化を検討。Ordinal比較、空ID、local/remote両一致の二重計上防止、同一original startのUpdatedAt優先・同値順、異calendar、重複ID、deleted/moved/orphan、終日・DST・time zone・COUNT/UNTIL/RRULE/RDATE/EXDATE・malformed fallback・並び順・includeEvent・上限/truncation・取消を維持。変更前のproduction出力を比較oracleとして、合成matrixと固定seedランダムfixtureでID、fields、order、warning、budgetのparity確認。既存バグを発見した場合は別の再現/修正として記録。異なる結果を高速化と称さない。1k/10k等の代表的series/exception分布、worst-caseを比較測定し、elapsed/managed allocation・条件・実測回数・分布を記録。実測なしの高速化率禁止。

## J4 通知処理の負荷・停止・候補照合（R-008/014、I-024）
App/Services/ReminderNotificationService.cs: Scan、StopAsync、StartAsync、ExpandForRange(int.MaxValue)、candidateDiagnostics.FindIndex、history/attempt/ledgerの参照、notifier fallback、shutdown/maintenance callsitesを確認。大量recurrence、複数系列、重複OccurrenceKey、期限切れ/予定移動、snooze/retry、restart、DB persistence failure、notifier block/fail、cancel during load/expansion/send/persist/stop、タイマーの重複を合成clock+SQLite+fakeで試験。
通知が未処理なのにdelivered/firedにする、通知欠落を黙殺する、無制限再送、二重配信を増やす変更禁止。bounded workを採用する場合は継続・次回再評価/明示診断・公平性を設計し、due notificationの取りこぼし防止。正確性を保った辞書/索引化で反復検索を削減、duplicate keyの選択順・更新の意味を保存。停止はowned task drain、cancel伝搬、外部notifier非協力時の安全な境界を明確化し、タイムアウトだけで処理を放置しない。exactly-once保証を主張しない。9I privacyのallowlist/sentinelと既存ledgerを維持。負荷実測と停止時間は環境条件を添える。Windows toast/audio/IPCは別受入。

## J5 検索・SQLite・atomic writer実測と最適化（R-004、I-009）
既存SearchBenchmarks、CalendarRepository.SearchEventsPageAsync、CalendarEventSearchService、CalendarRepositoryAtomicWriterを使用。Phase 8Kの1k/10k/100k検索結果と9G HashSet化の未実測を再評価。比較対象を明確化（9I HEADと同一環境での改良前後、必要なら9H/9Iでlease導入前後を別隔離worktreeで測定）。atomic writerの1k/10k/25k expected-new/intent付きsave、通常/recurrence含む検索1k/10k/100k、first/next page、DB open/lease、取消、実際のSQLite transaction含む負荷を計測。データ生成時間と対象処理を区別、warm-up、複数回、中央値/ばらつき、allocation、CPU/SDK、dataset/culture、cold/warmを記録。fixture生成・test専用DBに限定。正確な結果、snapshot token/fingerprint、ページ間編集、CAS/dirty/intent、検索語・最新generation、sort/filter、日本語・文化依存・特殊記号、recurrence上限を保持。無根拠な速度目標やキャッシュ導入を強制しない。効果不明/回帰時は保全し理由記録。実測で必要性を確認した変更のみ行う。

## J6 9I残件/回帰と統合安全性
I9-03 OAuth public client IDはclient JSONのIDであり実tokenの発行先証明ではない。固定token key再利用、client変更後認証・同一primary ID・unknown client ID・binding変更・旧binding migrationをfakeとSDKコードで確認。誤アカウント/誤calendar書込の防止優先。既存認証方式・scope・DPAPI/token場所を維持。実OAuthはWindows受入、無断token削除や認証方式変更をしない。
I9-05 CTS lifetime、I9-06 cancel vs timeout、I9-07 diagnostics privacy、H-02 selected sync、H-04 quick search、H-05 restore probe、H-06 startup shutdown、旧R全件を現在のコード・テスト・台帳に照合し、必要な回帰/反証を実施。9Iで新たに追加したコードの直接影響範囲を独立レビュー。根拠がない新規修正禁止。
旧main機能との互換性（予定/ToDo編集、同期センター、競合、検索、表示、設定、backup/restore、通知・常駐、移行）を確認。仕様変更や未承認機能削除をしない。

## J7 中間ゲート（ここでユーザー待ちにしない）
J1〜J6の実装・テスト・根拠・残リスクを個別commitとdocs/renewal/PHASE_9J_RESULTS.mdに記録。Core full suite（500基準）、Windows Release cross-build/Windows test compile、diff --check。restore変更時Debug/Release targeted。重要問題があるなら未完のまま記録し可能なK1以降へ進む。次の指示を求めず続行。

## K1 全体独立レビュー（Phase 9F未完了の解消）
最新J成果SHAを固定し、git ls-files -zで現行全追跡ファイルを棚卸し、監査台帳とは別の独立レビューcoverage台帳（path, hash/SHA, 分類, reviewer, 完了/部分/未確認/明示除外, 確認範囲, 根拠, 指摘ID）を作る。399は9I既存台帳件数で独立レビュー完了件数ではない。過去監査を独立レビューの代用にしない。9Fで実読済みと証明できる同一blob/範囲は再利用可、古い/部分的報告は未完範囲のみ確認。計画的に全ファイルを分担し、同期/認証/データ保護、日時/recurrence/ToDo、検索/UI、通知/起動終了、セキュリティ/依存、テスト/配布/管理資料の境界を含む。各担当は具体的ファイル/関数/呼出/失敗条件/テスト根拠を記録。バイナリ/生成物/歴史文書は分類と確認方法/理由を明示し、読んでいないものを完了としない。自己レビューと独立レビューを区別。独立担当が利用不可なら理由と未完範囲を記載し、完了を偽らない。
旧mainとの実差分を新SHAで再集計し機能単位にreview。XAMLとViewModel command binding、collection/thread affinity、dialog approve/cancel、起動/終了/restore、検索scopeと選択、エラー時の表示、設定互換、依存方向、OS固有処理、テスト実行/compile-only/source assertionを照合。過去問題台帳と新規指摘を重複排除。P0/P1/P2/P3、確定/候補、根拠、影響、再現、対応/残件を分類。P0/P1なしという判断は実読範囲と証拠に基づく。全ファイルの確認なしに完了を主張しない。

## K2 独立指摘の修正・再レビュー
K1/Jで発見したCloudで再現/確認可能な不具合を優先順に修正。P0/P1とデータ保全/同期/認証/復元に関する重大指摘は必須、その他は影響と費用を比較し具体的な残件/受容理由を記録。修正の独立review・回帰・影響範囲の再確認を行う。重大な不具合があるのに完了としない。無限反復は不要、収束した変更のみ対象差分を再review。未決の設計判断（multi-account対応、field-level merge、ライセンス宣言等）は無断実施せず、既存安全保留と判断理由を明記。利用枠の制約時は完了sliceのcommit、台帳、未読path/再開点を保存。残りの独立作業が可能なら続行。

## K3 最終Cloud品質・配布ゲート（最終製品コードSHAで実施）
- 新しい隔離worktree等でCloud setup手順を再現、SDK/依存を記録。既存作業treeを消さない。Core全suite、Windows Release cross-build、Windowsテストassembly compile、restore Debug/Release targeted（実行中assembly一致とchild process kill含む）、git diff --check。テスト件数、失敗/skip、exit code、command、対象SHA。可能ならWindows-only test一覧と分類、compileだけのものを別記。必要な試験に失敗したら原因調査→修正→再実行。過去の成功を今回実績として流用禁止。
- 最終製品コードから既存production scriptでwin-x64 FDD/SCDを隔離出力へ新規発行。PowerShell 7の適切な版、公式取得物hash、既存license fixture（大小文字衝突、欠損・安全拒否等）、全SHA256SUMS/manifest実ファイル照合、依存license/notice、runtime pack inventory、FDD runtime要求/SCD同梱版、出力名/相対path・重複・欠落、exe/dll/runtimeconfig/設定テンプレの存在を確認。実認証情報/ユーザーDB混入なし。既存publish成果物は上書きしない。生成物を公開、署名、release、無断commitしない。アプリLICENSE未宣言は権利者判断待ちとして明示。Windowsでの起動は未実施。
- 実際のrestore済みNuGet direct/transitive全バージョンとFDD/SCD runtime packを棚卸し、利用可能な公式NuGet advisory/.NET security release等で該当脆弱性を確認（調査日時・URL・対象版・根拠、取得失敗と未確認範囲）。ネットワーク制約等で確認不能なら不明とし、既存CLIの内部エラーを成功扱いしない。依存更新が必要でも無断実行しない。修正不能な重大問題はhandoff blockerとして明示。
- 変更管理文書・test分類・Windows受入れを最終SHAに整合。最終コード変更後に以前のbuild/publishを使い回さない。最終文書だけのcommitが続く場合は検証対象コードSHAと文書SHAを分ける。

## K4 引継ぎ資料と最終判定（ユーザー承認前にローカル移行しない）
docs/renewal/PHASE_9K_FINAL_CLOUD_REVIEW.md、独立レビューcoverage（別CSV）、最終指摘台帳/既存ISSUE_REGISTER、AUDIT_COVERAGE_CURRENT、PROJECT_STATUS、TEST_CLASSIFICATION、WINDOWS_ACCEPTANCE、最終Cloud検証/発行/依存証拠を作成・整合更新。歴史資料を消さない。ローカル引継ぎ案に、必要なcheckout SHA、再現手順、テスト順、期待値、失敗時保全、実ユーザーデータ移行前backup、合成DBからの段階受入、WPF/UIA/DPI/keyboard/通知/tray/IPC/ACL/DPAPI/実Windows file lock/PowerShell/実OAuthの条件・禁止事項を明記。実Google接続/ユーザーデータ試験には別途明示許可が必要。
Cloudで可能な必須残件とWindows固有/承認待ちを明確に分離。全体独立レビューの完了率は台帳の根拠による。未完/重大指摘/未検証必須ゲートがあればhandoff不可または判断保留。すべて満たしても「ChatGPTレビュー・ユーザー承認待ち」とし、自動でローカル移行しない。
全変更を個別commit [skip ci]、renewal/developのみに非force Push、remote HEAD一致、main/候補/指示書不変、各push workflow履歴確認、clean確認。日本語でJ/K項目別結果、独立coverage分母/完了/部分/未確認/除外、P0/P1等残件、テスト・性能の実数、FDD/SCD検証、依存/Windows未確認、モデル・Superpowers実使用の確認可否、最終SHAを報告し停止する。
