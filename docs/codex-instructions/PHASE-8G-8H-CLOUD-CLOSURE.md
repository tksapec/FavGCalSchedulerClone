# Phase 8G～8H：現行コード監査完遂・通知/復元故障行列・Cloud残件閉鎖
COMMON.md、PHASE-8E-8F-AUDIT-RELEASE-GATE.mdを参照。本書優先。Cloudで可能な実装、静的監査、合成試験、性能測定、配布確認を全て完了後にローカルCodexへ引継ぐ。Windows固有の実行は別受入。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 開始基準と今回の重点
renewal/develop開始SHA a4d49768eb91ec9ecebb53208604a498c38f9f5c、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md、remote、作業ツリー確認。instructionsは参照専用。前回3コミット8a7b15a/650668b/a4d4976、Core 385 pass、Release cross-build警告/エラー0。PowerShell 7.7によるFDD/SCD実publish、manifest/hash検証、FDD swap failure、prepared DB swap failure、個別preview approvalは実施済み。同じ作業を繰り返さない。
基準282件191完了/91部分/0未調査。現行台帳356件214完了/128部分/14未調査。GitHub tracked 357件との差1件はAUDIT_COVERAGE_CURRENT.csv自身。今回から現行pathの静的完了を主要指標とする。基準台帳は履歴比較用。
A=現行全監査、B=通知・復元の故障行列、C=長期残存機能と安全性、D=総合Cloudゲート。A/Bを最優先の独立工程にする。C/Dは具体的に完結するsliceを選び、他工程の未完を理由に中断しない。各sliceを独立commit。新規大規模基盤や反復文書作成を避け、実装・根拠・実試験に時間を使う。

## 2. A：現行全ファイルの静的監査完遂
- AUDIT_COVERAGE_CURRENT.csvを現HEADのgit ls-filesと照合。台帳自身を自己参照の除外として明記するか自己監査の扱いを定義し、以後同じルールを適用。追加/移動/削除/変更版を反映。基準282、現行、DELTAは重複加算しない。
- 未調査14件はdocs/renewalの管理文書（BASELINE、DECISION_LOG、DEPENDENCY_INVENTORY、EVENT_TODO_AUDIT、FEATURE_INVENTORY、IMPLEMENTATION_PLAN、LIFECYCLE_REMINDER_AUDIT、PHASE_1_FILES、PLATFORM_INDEPENDENCE、RENEWAL_ARCHITECTURE、REVISION_DIFF、SYNC_AUDIT、UI_DESIGN_PROPOSAL、UI_UX_AUDIT）。既存調査を再利用して現行仕様と歴史資料を区別し、全読解・整合確認で未調査0へ。過去の未検証を現在の成功に書き換えない。
- 部分調査128件のうちTests45、Core.Tests10（計55）を実読し、対応production assertion/fixture/境界/失敗検出/並行/隔離と未実行を確認して閉鎖。App/Services16、ViewModels14、Views8、Core/Services6、Application/Services1等の残観点もグループごとに閉じる。特にGoogleCalendarSyncEngine、CalendarRepository/AtomicWriter、BackupService、ReminderNotificationService、日時/recurrence/一括/Undo/設定/取込を優先。高リスク発見時は最小再現→修正→回帰テスト。
- 静的完了は実際の全source読解と利用箇所/契約/試験の確認を根拠にし、Windows実行が残るだけなら別受入表に分ける。単にファイルを開いた/grepした/試験数が多いことを完了としない。既存の詳細根拠を再利用し不要な再調査をしない。変更した版の再監査を反映。
- 目標は現行全対象の静的完了。未達時は残パスと具体的な未完観点/再開順を記録。Aは独立commit。機能実装の時間切れを理由に監査を後回しにしない。件数だけを埋める形式監査は禁止。

## 3. B：通知・復元の故障注入を本番経路で閉じる
### B1 通知（I-024/I-033）
開始HEAD ReminderNotificationService.cs:1224～1241はDeserialize<Dictionary<string,ReminderDeliveryAttempt>>(json)がnullの場合に空辞書を返す。破損台帳fail-closedというコメント/意図に反する。JSON null・値null・keyとOccurrenceKey不一致・未定義state・不正identity/timeを検証し、未知状態を空台帳へ変換しない。未保存/正当な空辞書と不正JSONを区別。backup側の検証と同じ契約に揃える。自動通知を安全保留して理由をUI/診断へ出し、利用者が状態を確認し明示復旧できる範囲を提供。台帳の無条件削除禁止。
- 現本番serviceは具体CalendarRepository、TimeProvider、IReminderNotifier、Timer/gateを使用。既存Core ledger policy試験だけで終わらず、WPFに依存しないservice/依存をCore/Application/Infrastructureへ最小限移すかCompile Linkを使い、実際の本番処理をLinuxで実行可能にする。既存Windows ReminderNotificationServiceTests/ReminderDeliveryDurabilityRegressionTestsのbehavior部分と合成SQLite fixtureを再利用。偽の別実装をテストしない。
- DB fault seamを最小限設け、送信前InFlight保存失敗→notifier0回、送信成功後Delivered保存失敗→再起動InFlight→OutcomeUnknownかつ自動再送0回、Delivered保存済みだがfired/snooze/history書込み失敗→再起動で安全回復、送信結果不明、通知履歴失敗、明示retry、後発snooze、旧backup/異revision/台帳null/破損、fallback例外、Stop/Dispose/maintenanceと通知の競合を決定的に試験。永続DB状態・配送回数・UI向け状態を検証。必要なら各settingのatomic updateを採用。既知未送達と結果不明を区別。自動再送を無断許可しない。
- FallbackReminderNotifier前回修正の実behavior試験をLinuxで可能にする。Start/Stop競合とnotifier置換時dispose、shutdown timeoutのtask所有・再受付を確認。既存正常仕様（通常開始、終日9時、期限08:15、完了ToDo除外、0分grace、snooze、60日/50件）維持。popup/DB間exactly-onceは保証しない。Windows実音/画面/session endingは別受入。
### B2 復元（I-017）
前回prepared DB move失敗で旧DB/WAL/SHM回復を確認済み。BackupService.RestoreBackupAsync:142～179の残る各move（旧DB、WAL、SHM、prepared）と取消、rollback自身失敗を既存file move fault seamで試験。現catchはrollbackを順にawaitするため、最初の復旧move失敗で後続復旧が実行されない可能性がある。実際に再現して安全な回復契約へ修正。旧DB/sidecars/新preparedを不明な状態で削除しない。旧DBと異なる世代のWAL/SHMを混ぜない。単純にcatchを増やして部分復旧を成功と扱わない。
- 復旧不能なら保守状態を維持し通常アプリ再開/同期/通知を止める。旧/新/rollback pathsと状態を明確に保全し、回復手順と利用者向け診断を提供。再起動時に安全に判定できる範囲でswap journal/回復marker等の最小永続状態を比較。実装が必要なら旧版互換・異常途中の保全を先に証明。未確定のファイルを自動削除/上書きしない。
- 合成DBの各段階I/O failure/cancel/rollback failure、再試行、backup source破損、WAL内容と旧setting/予定/intent/通知の保全を検証。可能なら隔離した小規模子プロセスで中断/restartの回復を試験。実ディスク破壊や実ユーザーDBは禁止。OS電源断/実disk-full/Windows ACLと合成故障は区別。前回のbounded ZIP/notification revision mergeを弱めない。
B1/B2独立commit。Core実動作試験を優先。

## 4. C：残るCloud実装・安全性
- I-004: 個別one-use approvalとlegacy bool true拒否は実装済み。承認fingerprint（GoogleCalendarSyncEngine.cs:2604付近）と全管理対象field/stateを比較し、IsDirty、reminder enable/metadata、recurrence/ToDo等の同期計画に効く情報が抜けないか確認。実行action（delete/push/pull）とpolicy/identity、baseline trustの変化、restore後再利用、承認生成/消費を試験。一般preview承認で未表示の破壊的処理を許さない。必要なら明示的な競合解決件数・対象の確認をUIへ追加。前回のIf-Match/CAS/再GETを維持。信頼基準のある通常予定について日時group/色などの安全なfield mergeを完成可能な範囲で実装。安全性不明なら明示保留。
- I-002/005/007: Held/OutcomeUnknownの既存復旧を維持し、孤児/複数intent/duplicate mappingの表示・安全な個別解決、split途中失敗/restart、全create入口を既存synthetic testsで閉鎖。未確定404を未送信扱いせず、別ID POST/無断削除なし。実Google認証方式は現行client_secret.json、GoogleWebAuthorizationBroker、既存Calendar scopes、DPAPI CurrentUser、%APPDATA%保存先、single-account前提を維持。追加scope/別OAuth client必須化/既存token無断削除/複数account全面対応は禁止。primary IDは不変subjectと断定しない。
- I-009/011: 前回SQL pageを維持し、毎page COUNT/fingerprint走査とrecurrence fallback再展開を実測し改善。QuickSearchの有界化、同一検索世代での再利用を実用的な小sliceで本番接続。snapshot安全性と文化依存substring/日時/recurrence/50,000 work budget/取消を保つ。100k同量の初回/次page/全件、日本語、密な繰り返しで合成比較。性能理由で回帰を導入しない。
- I-018 DST overlap明示選択、I-019 CSV混在行の事前preview/有効行のみ明示取込、I-025 月予定のkeyboard/AutomationPeer、I-030 command失敗の利用者表示、I-008 診断export既定最小化等は監査と合わせ、独立して実装・検証できるものを閉じる。既存仕様/画面を無断で削除しない。安全性が立証できない任意暗号化は導入しない。平文バックアップ注意は維持。仕様選択が必要なものは理由と代替を記録し、ユーザー未承認の仕様変更を完了扱いしない。
Cは優先度の高い具体sliceを完成させ、全項目に浅く着手してA/Bを圧迫しない。

## 5. D：Cloud総合ゲート
- I-027のPowerShell FDD/SCD、manifest/hash、FDD改変/欠損/余分、swap failureは前回実施済み。配布scriptを再設計しない。今回変更後の最終HEADで必要な最終publish/hash検証を1回実施し、前回証拠と今回結果を区別。生成物は一時dirのみ、公開/署名/大容量commitなし。
- 7project対6solutionの差はCore.Testsがsolution外という説明を確認済み。前回最新脆弱性一覧未取得。全7projectの実復元済みID/versionを公式NuGet advisory/restore auditで照合することを一度試行。前回CLI失敗が再現したら公式feed range-match等の代替を使う。source/feed/取得日時/範囲/取得不能を明記。古い結果で現在脆弱性なしと断定しない。無関係依存更新なし。Actions tag固定は公式SHA確認時のみ、Actions起動禁止。
- ISSUE_REGISTER全件とcurrent coverageを突合。Cloud実装完了/試験完了、Cloud実装未完/試験未実施、Windows固有のみ、仕様制約/ユーザー判断必要を区別。未完の具体的な再開位置/受入条件を記録。既存テスト・文書を再利用。Windows受入表にWPF画面/DPI/IME/アクセシビリティ/IPC/tray/通知/DPAPI/ACL/現client_secretと既存token/更新/復元を記載するが、まだローカルへ引継がない。
- 各slice関連test、最終Linux Core全suite（385基準）、Release Windows solution cross-build、Windows test compile、git diff --check、合成SQLite/fake API/復元/通知/必要なpublish/hash、差分レビュー。実Google/OAuth/実ユーザーDB/Actions禁止。main変更、PR merge、release禁止。独立commit [skip ci]、可能ならci.skip Push、remote SHA一致確認。独立レビューが利用可能なら活用、未使用なら自己レビューと明記。
- 最終報告：現行監査の分母/完了/部分/未調査、基準比較、B故障注入のケース別結果、C実装範囲、依存取得結果、build/test/publish実績、未達のパス・受入条件、Cloud残件とWindows専用受入、commit/Push。Cloud作業が残る限りローカルへ移行しない。