# Phase 9L — 独立レビュー残件の完遂・修正・最終引継ぎ判定（Cloud一括作業）

## 目的・基準・制約
- 対象 renewal/develop @ 0d9c647086ada74c18434be49cedd765913ec328。製品コードの直近検証SHA 0ab15deabcfb641bf8aefff590fca508a1203bb2。両SHA間は管理資料のみ9ファイル。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 renewal/chatgpt-review-repair @ b8a56a02505efeaa06d9dd1b16f841e073eff803 は参照専用。
- COMMON.md、AGENTS.md等、PHASE-9J-9K-FINAL-CLOUD-CLOSURE.md、PHASE_9J_RESULTS.md、PHASE_9K_FINAL_CLOUD_REVIEW.md、INDEPENDENT_REVIEW_COVERAGE.csv、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、TEST_CLASSIFICATION.csv、PROJECT_STATUS.md、WINDOWS_ACCEPTANCE.md、READMEと関連手順を読む。前回の指示を維持し、今回の残件に集中する。
- 前回のCloud成果: Core518/518、Release Windows cross-build 0 warning/error、restore crash Debug/Release各4/4、FDD/SCDとPowerShell fixture、依存advisory確認。全体独立レビュー未完了。これらは前回の実績であり、今回再実行の証拠ではない。
- 原則GPT-6 Luna・低（軽）、必要時のみ中。サブエージェントも同制限。別/上位モデルはユーザー明示許可時のみ。実モデル/強度を照会できない場合は未確認とする。Superpowersの実体を確認し、using-superpowers、systematic-debugging、TDD、requesting/receiving-code-review、executing-plans、verification-before-completion等の利用可能な手順を適用。独立担当の成果と自己レビューを区別。
- 最優先は残る独立レビューを実際に進めること。すでに検証済みのJ1〜J7/K3を機械的に全再実施して利用枠を使い切らない。L1〜L5を連続して実施し、各batchでユーザー待ちにしない。独立レビューを内部の小さなbatchに分け、個々の完了を保存。制約で止まる場合は理由・正確な再開位置・残件を保存し、別の実施可能な作業を続ける。
- Git remote/branch/HEAD/status/diff、環境・SDKを最初に確認。既存変更を保全。指示書branchはfetch/show等で読むだけ、merge禁止。既存機能、UI、認証方式、scope、token保存場所、DPAPI CurrentUser、DB互換と安全保留を維持。実Google Calendar、実OAuth情報、実ユーザーDB、実token使用禁止。合成データとfakeのみ。無断の依存/TFM/schema更新、main/候補/指示書変更、PR、release、公開、署名、Actions起動、force push、破壊的reset禁止。全commit [skip ci]、push前にworkflow条件確認、可能ならci.skipも併用。

## L1 — I-043 UI・診断経路の例外文面露出の解消（優先）
ChatGPTが現SHAを静的確認した経路:
- App/Views/Dialogs/FavGCalImportDialog.cs:48、SettingsDialog.cs:305–306、SyncDialogs.cs:179–180,703。
- App/MainWindow.xaml.cs:507–508,917,959,966,1053,1083,1132,1354–1355,1378–1379,1551。
- DialogAsyncGuard.csだけでは未解決。直接catchだけでなく、ViewModel.Status、exception.Message/ToString、inner exception、interpolated string、binding、diagnostic text、error/result DTO、Debug/logger、共有exportなど全production表示/保存先を検索し、呼出経路とデータの流れを確認。grepのみをレビュー完了としない。
- 例外型・操作種別・既知の安全な分類/コードをallowlistで扱い、未知の例外は固定の一般文面。既存の安全な同期失敗分類、認証不一致、ETag conflict、restore recovery marker、保存確定後警告、cancel、取込元変更、入力検証等の重要な情報と回復導線を失わない。すべての例外を同じ「操作失敗」へ丸めたり、保存済み/OutcomeUnknownを失敗/再試行へ誘導しない。例外型だけを信用して任意のMessageを通さない。ユーザー自身が画面に入力した予定名や通常の通知表示と、意図しない生例外露出を区別。
- 合成秘密文字列（token、client_secret、予定title/body、email、絶対path、CRLF、inner exception）を注入し、実際に使用するformatter/production経路のmessage・status・診断・共有出力で漏れないこと、分類ごとの案内、cancel/保存後warningを確認。Coreで動作検証できる部分を実行し、Windows caller testはcompile/runtimeを区別。故障注入で修正前後を確認。実情報漏えいが起きたとは断定しない。根拠のある最小変更、独立差分review、回帰テスト、個別commit。

## L2 — K1残りの独立レビュー（最優先の作業量）
既存台帳403ファイル: 完了56、部分31、未確認316。内訳をChatGPTがCSVから集計: ソース171（完了55/部分16/未確認100）、テスト164（1/15/148）、設定・ビルド18（未確認18）、データ1、管理文書49（いずれも未確認）。静的監査405/405は別。
- git ls-files/ls-treeとblob SHAで現在の対象を照合。完了56の同一blob/完読証拠は再利用し、再読不要。部分31は未読範囲を特定して補完する。L1変更済みのファイルは現blobへの差分レビューを記録。旧K1の403件と今回追加文書を区別しつつ、現行全tracked pathを台帳で追跡する。台帳自身のself-referenceは明示除外で説明。
- まず製品ソース116件（部分16＋未確認100）の残りを集中レビュー。最優先: Application/Services/GoogleCalendarSyncEngine.cs（未確認）、App/Services/CalendarRepository.csとReminderNotificationService.cs（部分）、MainViewModel.Sync.cs/Settings.cs/EventEditing.cs/ScheduleEditorReliability.cs（未確認）、recurrence/import/bulk/restore/atomic writer、認証・Google SDK adapter・同期センター、DB/async/UIの境界。その後、残り全ソース/XAML/データと設定・ビルド18件、テスト163件の未完範囲、文書49件を確認。
- 独立担当を既存のreviewerまたは利用可能な少数の担当に機能別で割り当て、担当範囲を重複させない。各batchは実行可能な規模（例: 10–25ファイル、巨大ファイルは行範囲を分割）。実行hostの文脈を超える場合はチェックポイントを利用し、前batch完了証拠を読み直すのでなく次batchへ進む。子担当の再委任/無限spawnは禁止。独立担当が利用不可なら自己レビューを進め、独立確認未完と正しく区別する。
- 各batch終了ごとに対象path/blob SHA、reviewer、全文/部分/未確認/明示除外、行範囲/関数、具体的確認根拠、指摘ID、次回再開位置を台帳と短い進捗記録へ保存し、必要に応じてコミット。サブエージェントの「問題なし」のみで完了を宣言しない。担当の実読証拠を集約し、現行SHAとの整合を確認。
- ソース: 同期stable ID/ETag/CAS/one-use approval、account binding、DB transaction/restore/maintenance/undo、時刻/DST/recurrence/ToDo、検索とUI選択・キャンセル/dispatcher、通知snooze/ledger/重複/終了、ログ・ファイル・依存。XAML/command binding、input/empty/error/partial/cancel/shutdown/compatibilityと各呼出境界を検証。旧mainとの差分を機能別に確認、ファイル削除0だけで互換性完了としない。
- テスト: assertionが実本番経路に届くか、test doubleとの差、失敗条件、flaky/時間依存、mock漏れ、isolation、source assertionとruntimeの違い、Windows未実行を分類。各テストファイルの内容を読み、既存テストの無意味な再実行はしない。
- 管理文書/歴史記録・ライセンス原文/生成物は、製品コードと同じ深さの再設計レビューを要求しない。対象SHA/数値/参照/矛盾/配布証拠を確認し、原文は出典/hash/完全性を確認。対象外とする場合は個別理由と影響、区分を明記。全読了と偽らない。分母を勝手に減らさない。
- P0/P1/P2/P3と確定/候補、影響・根拠・再現/反証を台帳へ。実際の重要指摘を発見したらL3へ進み、他batchも続行。目標は残りの独立レビューを完遂すること。最終的に未確認/部分が残る場合はリストと理由を明示し、引継ぎ可を偽らない。

## L3 — 発見事項の収束・再レビュー
- 確定不具合と重大潜在リスクを優先し、再現/反証→最小修正→対象テスト→独立差分レビュー→個別commit。無根拠なリファクタ、性能再最適化、仕様変更はしない。未決の設計事項（multi-account、不変account ID、field-level merge、設定sidecarの承認仕様、アプリLICENSE等）は既存安全性を保全し、判断に必要な情報を残す。
- J1 post-commit cancellation/logging fault injection、J2 Windows固有lock/ACL、J4 notifier非協力時drain、既存OAuth制約など、PHASE_9J_RESULTSの残件を照合。Cloudで意味ある未検証だけを補完。実機項目は無理に再設計しない。I-038〜043と過去R/I番号は根拠で照合。修正したものの再レビューのみ必要範囲に限定し、独立レビュー台帳を更新。
- 安全性・正確性に影響しない低優先の改善は理由を記録して保留可能。重大なCloud対応可能項目を放置してhandoff可とはしない。

## L4 — 最終品質ゲート（前回実績を活用し、変更に見合う検証）
- 製品/テスト変更があれば、最終コードSHAでCore全suite（518基準）、Windows Release cross-build/test compile、diff --check。restore関連変更時はDebug/Release targetedおよびchild-process検証。性能関連変更時のみ該当benchmark再測定。結果はcommand、SHA、成功/失敗/skip、exit codeと環境を記録。
- 配布に含まれる製品コード/依存/配布script/設定が変わった場合、最終SHAの隔離FDD/SCD発行、PowerShell fixture、manifest/全hash/license/runtime pack/実データ混入なしの確認を実施。前回成果物の再利用を最終変更後の検証と称さない。管理資料のみなら前回0ab15deの証拠を同一製品blobに結び付け再利用可。依存変更なしの場合は直近の公式feed照合の日時・対象を保持し、必要な差分/新規advisoryを確認。ネット制約を明示。依存更新は無断で実施しない。公開/署名禁止。
- 9K報告のNuGet CLI記載は FavGCalScheduler.sln だが実trackedファイルは FavGCalSchedulerClone.sln。実行記録を照合し、文書誤記か未確認か区別して訂正。Linux用scripts/cloud-env.shをWindowsの必須ローカル手順と誤記しない。Windows PowerShell/.NET SDKの実在するコマンドと合成profileの準備、隔離DB、FDD/SCD実行手順を整合。可能な静的確認のみ、Windows実行成功とはしない。

## L5 — 記録・引継ぎ可否判定
- docs/renewal/PHASE_9L_RESULTS.md、INDEPENDENT_REVIEW_COVERAGE.csv、ISSUE_REGISTER、AUDIT_COVERAGE_CURRENT、TEST_CLASSIFICATION、PROJECT_STATUS、WINDOWS_ACCEPTANCEを更新。旧9F/9K歴史記録は消さない。各分類の完了/部分/未確認/理由付き除外、前回からの増分、現在の全tracked path/blobの整合、未完pathを報告。独立台帳と既存静的監査台帳を混同しない。重大指摘の状態、テスト/配布/依存の証拠SHA、Windows残件とCloud残件を分離。
- Cloudで実施可能な重要残件が解消し、独立レビューが必要範囲完了し、最終検証が通れば「ChatGPT最終レビュー・ユーザー承認待ち（ローカル引継ぎ候補）」とする。未達ならhandoff保留と具体的理由。Windows実機未実施自体はローカル移行で実施すべき事項であり、Cloud完了後の移行を永久に阻む条件ではない。実ユーザーデータ・実Google接続・公開配布は別途明示許可が必要。
- renewal/developのみ非force push、全commit [skip ci]、remote HEAD一致、main/候補/指示書不変、push workflow履歴確認、clean確認。日本語で最終SHA、L1〜L5結果、独立レビュー進捗（分母/完了/部分/未確認/除外/前回差）、新規・残存指摘、実施検証、制約、モデル確認可否、Superpowers実使用、引継ぎ判定を報告。途中でユーザーに次指示を求めず、最後にChatGPTレビュー待ちで停止。ローカルへ自動移行しない。
