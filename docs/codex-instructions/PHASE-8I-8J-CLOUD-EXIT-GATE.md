# Phase 8I～8J：残存93ファイルの監査完遂とCloud終了ゲート
COMMON.md、PHASE-8G-8H-CLOUD-CLOSURE.mdを参照、本書優先。Cloudで可能な実装、静的監査、合成検証、性能測定、配布確認を全て完了してからローカルCodexへ引継ぐ。Windows固有実行は別受入。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。実モデル確認不能なら断定しない。途中確認不要。

## 1. 基準・作業方針
renewal/develop開始SHA 257c221741cb5954ca0d909fe9856e0e306b92cd、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時AGENTS.md、remote、作業ツリー確認、instructionsは参照専用。前回395 Core.Tests成功、Release cross-build警告/エラー0。PowerShell FDD/SCDの生成・hash、通知本番serviceのLinux実行、破損ledger fail-closed、送信前保存失敗、restore DB/WAL/SHM rollback失敗保護は実施済み。同じ実装を繰り返さない。
現行台帳358件265完了/93部分/0未調査。A=残存静的監査の閉鎖、B=復元再起動保護・通知故障テスト、C=未実施の依存照合と残存機能、D=総合品質。Aを独立主要工程とし、B/C/D未達を理由に停止しない。各完結sliceを独立commit。資料を増やすことより実読、実装、試験を優先。今回は全監査完了を明確な目標とする。

## 2. A：残存93件の集中監査
開始時AUDIT_COVERAGE_CURRENT.csvの部分調査を抽出、git ls-filesと突合し自己参照除外ルールを維持。現行台帳の全対象を主要指標にする。基準282、DELTAとの重複加算なし。追加・変更版も監査。
- 93件は概ねApp/本番source・data 33、Application engine 1、Core.Tests 7、Core/benchmark 3、Windows tests 34、README/管理文書/script 15（実台帳で正確に集計）。残観点の記述を読み、実ファイル全体と関連契約を確認してグループごとに閉じる。まず小規模文書/設定/試験をまとめて閉鎖し、次に主要production sourceを集中監査する。巨大engine/repository/VMは関数・責務別に分割して実読し、一度の断片取得だけで完了扱いしない。
- GoogleCalendarSyncEngine、CalendarRepository、AtomicWriter、BackupService、ReminderNotificationService、App startup/shutdown、MainViewModelの編集/recurrence/同期/検索/設定/Undo/取込、ScheduleEditor/TodoEditor/Sync/EventListDialogを優先。既存の過去監査根拠と今回の差分を再利用し、正常/異常/境界/資源/非同期/データ整合性/安全性/呼出側/テストassertionを閉じる。残るtest sourceはbehavior/source-only/Windows依存、fixture、失敗の検出を確認。静的完了とWindows動作未検証を区別。
- 問題を見つけた場合、再現→最小修正→回帰試験。残るWindows実行のみを理由に静的完了を妨げない一方、読解・契約の不足をWindows専用に付け替えない。完了根拠を簡潔に記録。基準台帳に対応する部分も整合。最新PROJECT_STATUSは最新節を先頭にするか明示リンクし、旧検証値と現値を混同させない。
- 目標は現行全ファイル静的完了（93残の解消＋新規差分）。未達時は残パスごとの具体的な未完観点と再開順を記録。形式的な件数達成は禁止。A独立commit。

## 3. B：復元・通知の実際の未達を閉じる
### B1 復元後の再起動安全性（最優先）
現BackupService.cs:142～194はrollback失敗時に回収pathを例外へ載せ、MainViewModel.BackupRestore.csはプロセス内のmaintenance/restart-requiredを保持する。しかし次回プロセス起動時に不完全なswapを検知する永続的な仕組みを今回の差分から確認できない。CalendarRepository.InitializeAsyncはOpenConnection後CREATE TABLE等を行う。旧DB欠落/sidecarのみ残存状態で再起動し新規DBを作成・同期するリスクを合成fixtureで確認して防止する。
- swap前に必要な永続回復状態（DB/rollback/preparedの同一世代identity、段階、保全path）を安全に記録。旧DBを移動する前にmarkerを永続化できなければ中断。成功または全rollback完了を検証した場合だけmarkerを解除。破損/不明marker、想定外ファイル存在、rollback欠落を安全保留。起動時DBを開く前のguardを本番経路へ接続し、誤ったDB新規作成/移行/同期/通知を止める。通常の初回インストールや成功済みrollback backupの存在だけで誤停止させない。旧版互換とtemp repositoryの分離を維持。安全な自動回復を証明できない場合は回収ファイル保全と明確な手動回復手順で停止。勝手に古いDBやsidecarを選択・混在・削除しない。
- TryRestoreFileAsyncはwasMoved=trueでもlive存在またはrollback欠落ならreturnする。この状態を回復成功扱いしない。実際のgeneration/存在条件を検証して保全、必要時RecoveryException。finallyのprepared/temp cleanupも回復に必要なファイルを削除しない契約へ。DB/WAL/SHMの各移動前後、cancel、rollbackの個別失敗、予期せぬlive出現、rollback欠落、marker破損、次回repository initializeをテスト。小さな隔離子プロセスで可能な中断/restart試験を行う。既存故障注入testを再利用。実電源断/実disk-full/Windows ACLは別受入。OSレベル完全原子性は保証しない。
### B2 通知の残る故障条件
IReminderRepository seamとProductionReminderServiceTests（本番service+実SQLite+fake notifier）を再利用。前回送信前InFlight保存失敗/JSON null/基本重複抑止は実施済み。
- 送信成功直後Delivered保存だけ失敗するfixture→新しいservice instance再起動→InFlightからOutcomeUnknown、自動通知0回、明示再通知のみ許可。Delivered保存成功後fired/snooze/historyの各保存失敗→再起動で重複抑止、状態・診断を検証。失敗の注入対象と回数を限定し、前回の全attempt書込み失敗fixtureで代用しない。
- 明示retry/snoozeの保存・配送失敗、後発snoozeと旧Delivered/異revision、復元、既知未送達と結果不明、台帳不正状態の保全、Stop/Dispose/maintenanceとの並行を決定的に検証。失敗時に自動再送/無条件台帳消去をしない。通知サービスが実DBへ書く本番経路でテスト。FallbackReminderNotifierのbehaviorもLinuxで実行できる最小分離を行う。Windows popup/音/DPAPIは別。既存通常通知/ToDo/終日/保持期間の仕様維持。exactly-once保証不要。
B1/B2独立commit。実装が必要な場合は最小のguard/seamに留める。

## 4. C：脆弱性照合と長期残存機能の実装
### C1 依存確認（今回必ず代替を試行）
NuGet vulnerable-listが繰返しSequence contains no matching elementで失敗。再度同じCLIを繰返すのではなく、前回成功した公式NuGet V3 VulnerabilityInfo resourceのbase/update JSONをサービスindexから取得し、全7projectの現行project.assets.json（solution外Core.Testsを含む）の実解決ID/versionをNuGet.Versioning等の公式version range semanticsで照合する。feed URL/更新日時/取得日時/全件数/一致advisory ID・severity・range、失敗理由を記録。feed一部欠落やrange parse失敗は未確認扱い。公式restore auditのwarningも補助として利用。FDD/SCDに同梱されるruntime/ネイティブ依存の範囲も区別。取得不能なら実際に失敗した方法・未確認範囲を明記。依存の現行版変更は必要性と回帰試験がある場合のみ。過去の結果を現在の脆弱性なしとしない。Action tag固定は公式SHA確認可能な場合のみ、Actions起動禁止。
### C2 未完の同期・検索・UI
既存の個別one-use approval、通常同期baseline不明保留、安定ID再照合、bulk CASを再実装しない。監査で次の具体残件を閉じる。
- sync I-002/004/005: orphan/multiple/duplicate mappingを同期センターで見えるようにし、安全な明示解決を実装可能な範囲で接続。信頼baselineがある通常予定の日時group/色の独立変更merge、真の競合の明示解決、全create入口/recurrence split/restartの回復行列。安全でない状態は明確な理由で保留し、別ID自動POST、無断削除/全体上書き禁止。approval fingerprint/action/restore失効とIf-Match/CASを監査。Google認証は既存client_secret.json、OAuth broker、scopes、DPAPI CurrentUser、%APPDATA% token path、single-account前提を維持。追加scope、別client必須、既存token消去禁止。
- search I-009/011: COUNTとfingerprintの重複走査を安全に減らす具体slice、QuickSearchの有界化、recurrenceページ毎再展開の改善。実SQLiteと既存benchmarkで結果一致、日本語substring/文化依存/日時/例外/50,000 budget、cancel/reader解放を維持。同じ取得量で初回/次page/全件計測。snapshot guardを削除しない。
- I-019 CSV取込時に有効/不正行数・理由を表示して全件/有効のみ/取消の明示選択、I-018 DST overlap選択、I-025 月予定のkeyboard/AutomationPeer、I-030 AsyncRelayCommandの失敗表示、I-008 診断共有最小化を小さい独立sliceとして優先度順に完成。UIを消すことで閉鎖しない。任意backup暗号化は安全な標準/互換性/鍵管理が成立する場合のみ、平文注意維持。ユーザー判断が必要な仕様変更を勝手に採用・完了扱いしない。
C2は高リスクの具体的な完了項目を優先し、A/Bを圧迫しない。未実装を「Windowsのみ」としない。

## 5. D：Cloud終了ゲート
- ISSUE_REGISTERの全項目を最新source/testに照合し、Cloud実装/検証完了、Cloud実装未完、Cloud試験未実施、Windows固有受入、仕様制約/ユーザー判断必要に分類。不要な重複作業はしない。安全保留を仕様として許容する条件を具体化。残るCloud作業をpath/function/test単位で明示。
- 各slice関連test、最終Core全suite（395基準）、Release Windows cross-build、Windows tests compile、git diff --check、SQLite/fake API/通知/restore、必要な最終FDD/SCD hash検証。前回のpublish実績を再利用し、変更された本番成果物のみ最終確認。PowerShell既存手順を再設計しない。Windows実機/実Google/OAuth/実ユーザーDBなし。GitHub Actions起動なし。main変更/PR merge/release/署名なし。一時成果物をGitへ追加しない。
- 独立レビュー利用可能なら活用、利用できないなら自己レビュー範囲を明記。各commit [skip ci]、可能ならci.skip Push、remote SHA一致確認。現行/基準/DELTA台帳を整合し、PROJECT_STATUS最新節を更新。
- 報告：Aの現行完了/部分/未調査と具体残件、Bの再起動安全性と故障ケースごとの実試験結果、Cの依存照合と機能改善、全test/build/publish、Windows受入、commit/Push、未達と理由。全Cloud可能作業が完了するまではローカルへ引継がない。次の工程は未達の具体的項目だけに集中し、同じ広範囲監査を際限なく繰返さない。