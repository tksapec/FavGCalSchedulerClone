# main 連続編集時の同期とステータス表示の修正

製品・テスト `89a5b670c3daeffd9091b8652100f65d4dd74cc6`、基準 `61dd0c0`。Windows x64、SDK 10.0.404。公開・既存環境の置換なし。

- 合成APIで送信中の予定・ToDo再編集を再現。通常更新と3方向テキスト統合で、送信先・直前のETag・変更項目を照合し、同一トランザクションで応答と同期基準を記録。新しい編集は未同期で保持し次回同期で反映。競合する同一欄、別の同期で進んだETag、移動・削除は無条件に確定しない。実Googleでの事象との同一性は未確認。
- 下部は日付・同期・通知の幅を配分し、状態・警告・エラーを独立行で折り返す。修正時の合成受入画面で経過日数と通知時刻の末尾を確認。
- 独立レビュー (GPT-6 Luna Low) で指摘された3方向統合、幅配分、同一版での古いETagの扱いを修正し再確認。テストの終了待ちも再レビュー済み。製品変更後の既知の重大指摘なし。
- 容量不足で中断した実行は集計外。再開後のApp初回は1090件中1089件成功。FailedTodoEditの一時DB削除でIOException。Undoテストでバックグラウンド処理の停止をfinallyで待つよう統一。判定条件は維持。最終ReleaseはApp 1090/1090、Core 565/565、失敗・スキップ0。Releaseソリューションビルドはエラー0、既知のNU1510警告あり。
- 新規生成先は %USERPROFILE%/.codex/toolchains/favgcal-reedit-release-01 以下。fdd と scd の各 FavGCalSchedulerClone.App.exe。evidence/App.trx、evidence/Core.trx に最終結果を保存。生成後の追加修正はUndoテストのみで、製品と配布スクリプトは同一。再開時に全ファイルとSHA-256を再照合。両版ともNuGet 18件解決、文書34件。ランタイム文書はFDD 2件、SCD 5件。本体LICENSE未宣言。再生成版の実Google接続・起動試験は未実施。

|版|manifest / checksums件数|manifest SHA-256|
|---|---|---|
|FDD|65 / 66|df03b69561dea3a0d30064584f96b394d610f65a1e13456fdcc30103d34b7ec0|
|SCD|522 / 523|fa5d9962f1b244598b8dc88a1415764dae5b26f1595fea36948edb442d3cd855|

# 2026-12-13 上部配置・予定詳細・入力欄の追加修正

製品 c74707a。独立レビュー、Release全1643件成功、新SCDで予定詳細の遅延表示を確認。[新配布候補と検証記録](PHASE_10J_RESULTS.md#2026-12-13-追加修正と再検証) を参照。公開・運用移行なし。

# Phase 10J — GUI受入での4件の修正 (2026-12-12)

製品・テストは `de95018`。新しい配布候補、検証範囲、残る手動確認と受入専用起動手順は [Phase 10J 記録](PHASE_10J_RESULTS.md) を参照。GUI全体は未承認。ChatGPTレビュー待ち。

# Phase 10I — CR-02同期後Undo補足修正・手動GUI引継ぎ (2026-12-08) — ChatGPT最終レビュー待ち

- `renewal/develop` @ `49ef049ceff18fb0397c82efbacdda050d4d68d4`から継続。製品修正commit `4d2d653`。指示ブランチSHA `6c0855bc8a03e9b87ae38f7f13e259ac87feb132`は参照のみ。
- 個別発生の別calendar移動→sync→Undo→resyncで、削除済み保存例外のGoogle IDを再利用し更新失敗する不具合を合成回帰で再現・修正。限定回帰2/2、Windows App Release 1049/1049、Release solution build成功。独立reviewにMedium以上なし。
- 製品変更後に隔離FDD/SCDを再生成し、manifest/checksum全件一致。新しい実行ファイルと合成rootのPowerShell起動手順は `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md` に記載。
- GUI手動受入はユーザーへ引継ぎ、Computer Use再試行なし。実OAuth/API、通常アプリ/データ、GitHub Actions、実運用移行なし。

# Phase 10G–10H 統合完了 (2026-12-08) — 最終ChatGPTレビュー待ち

- 指示 `renewal/instructions` @ `873e9659e7d580940bdd6af0b3a7165a59ce45c0`、開始基準 `renewal/develop` @ `ff4b7f7aac2fb58b1d3ea904f496a5309f09afa1`。CR-01～06の根本原因を修正し、SP-01～10は全て不採用。機能拡張なし。
- App Debug/Release各1047/1047、Core Debug/Release各555/555 pass。FDD/SCDを隔離成果物領域へ再生成し、manifest/checksum全件照合。独立GPT-6 Luna Low reviewで指摘なし。
- 受入モードFDDの起動画面は確認。Computer Useによる以降のGUI入力はウィンドウのアクティブ化失敗で中止し、GUI機能確認/SCD起動確認は未完了。詳細は `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md`。
- 実OAuth/Google API、通常アプリ/実データ、GitHub Actions、実運用移行なし。成果のcommit/push後にChatGPT最終レビューを待つ。

# Phase 10F Compact calendar and editor layout (2026-12-06) — UI実装・実画面確認済み、最終レビュー待ち

- 指示書 `renewal/instructions` @ `73d461e30e08def8726fa622027aa86be97eeb7f` を参照。基準 `renewal/develop` @ `22a3701090d4f4500a795cba41eae472eb24547c`。同一Windowsユーザー/worktree、SDK 10.0.404を継続。
- カレンダーツールバーを固定1段のToolBarへ変更し、主操作を常時表示、年移動・検索取消/クリア・同期・同期センター・右pane切替をoverflowへ集約。予定編集画面は幅900物理単位以上で開始/終了時間を左、アラームを右に並べ、狭幅では縦積みに切替。
- Phase 10F用FDDを隔離acceptance rootで起動。メイン画面は複数幅、toolbar overflow、編集画面の横並び/縦積みをGUI確認。実OAuth/Google接続・通常版・ユーザーデータ/設定は不使用。入力した合成予定名は保存せず破棄。
- Release App suite最終試行は1037/1039 pass、2件fail、skip 0。変更起因ではない可能性の高い既存テストのprefetch 5秒timeoutと日本祝日fake HTTP update falseを確認し、両件のtargeted testは1/1ずつ成功。UI layout回帰testを含む他1037件は成功。同期backup testのTemp lease終了競合は原因を特定しdrain追加後にtargeted 1/1成功。完全なRelease suite greenは未達。
- FDD/SCD win-x64配布物を隔離領域で生成・checksum/manifest/license fixture確認済み。Release再生成が必要な製品コード変更はなし（後続変更はテスト終了処理のみ）。独立reviewのMedium (responsive breakpoint) は修正。Highのうち狭幅でも主操作が一段で表示されることは実画面で確認したが、reviewerが指定した960 DIPでの証拠はDPI/DIPを測れておらず未解消扱い。LowはUI寸法の自動assert不足。GUI受入の残作業・検証制約、artifact hashは `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md`。
- GitHub Actionsは起動しない。通常運用への移行なし。commit/push後、ChatGPT最終レビュー待ち。

# Phase 10E GUI受入 (2026-12-06) — 部分実施

- acceptance-mode FDD起動・専用root/DB・合成予定作成/編集/検索、合成ToDo作成/完了、月/週/日表示を実画面で確認。通常版PIDは未操作。実OAuth/API/通常DB未使用。
- `ResolveSeriesMasterAsync` calendar boundaryを回帰追加して修正。CSV fixture DB cleanupのdrain漏れも修正。独立GPT-6 Luna Low review High/Mediumなし。App Windows Debug/Release 1038/1038 each、Release build成功 (NU1510 1 warning)、変更後FDD/SCD manifest/checksum検証。
- 一時的なComputer Use accessibility障害後に合成予定/ToDoと検索を追加確認。残りGUI行程は未実施。最終GUI受入は未完了、ChatGPTレビュー待ち。証跡: `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md`。

---
# Phase 10D Windows受入の重点レビュー・検証 (2026-12-06)

- 指示書 `renewal/instructions` @ `18c98b7c7ecaf1de76eed517e4357b81f7d0f722` を参照。作業開始基準 `renewal/develop` @ `fb5115949897d6623a7b41f52a270b4363cba061`。同一Windowsアカウント/worktreeを継続。
- 繰り返しseries calendar移動で、削除済み発生の復活/active例外の重複、異calendar例外混入、未同期series create intent不足、部分同期後のUndo、TZID EXDATEの書式、例外cascade delete 404を修正・回帰確認。Undoは同期状態未確定時に副作用なしで拒否し、確定後はactive exceptionを元seriesへ再接続。
- Windows Debug/Release tests各1037/1037、Core Debug/Release各555/555、全て0失敗/0skip。Release solution build成功、NU1510 warning 1件。FDD/SCDは隔離出力へ再生成、manifest/SHA256SUMS全payload検証成功、unknown NuGet license 0、application license未宣言。PowerShell license fixture成功。GUI/Computer Use/実OAuth/API/配布exe起動は未実施。
- 結果資料と回帰・独立レビューの詳細: `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md`。TRX/artifactは `%USERPROFILE%\.codex\toolchains\phase10d-results` / `phase10d-artifacts` (repository外)。GitHub Actionsは起動しない。Phase 10D成果は指定branchへのcommit/push後、ChatGPT最終レビュー待ちで停止する。

## Phase 10C Windows受入・失敗解消 (2026-12-06)

- 作業対象: `renewal/develop` @ `144173e9626957d77731919adb8234a4451de19b` からの未コミット差分を保全して継続。成果commit `73183dc7a0509702eee56171f78be436c749898a` はpush済みで、remote SHA一致を確認。
- 受入モードの隔離境界・通常起動/OAuth非回帰、終了時task drain、同期/Undo、UI Automation peer生成等を修正・回帰確認。初回Windows suite 999/1030 pass・31 failから原因別修正し、Windows Debug/Release suiteは各1032/1032 pass、Core Debug/Release suiteは各555/555 pass。再帰シリーズ例外予定の移動欠陥は独立レビューで発見後、修正とsynthetic sync回帰を追加。
- Release solution buildとWindows FDD/SCD再発行・manifest/checksum照合、PowerShell license metadata fixtureを確認。NU1510 (ProtectedData framework reference) とアプリLICENSE未宣言の警告を記録。配布物は生成・検査のみで起動していない。
- 実クライアント秘密情報、OAuth、Google API、実ユーザーデータは未使用。Computer Use/GUI/配布物起動/実運用移行なし。実OAuthとGUI runtime受入は未実施。GitHub Actionsは起動しない。成果を `renewal/develop` へコミット・push後、ChatGPT最終レビュー待ちで停止する。

# Phase 10A Windows受入進捗 (2026-12-06)

- 作業branch `renewal/develop`: code fix `cad4aef4b42df511cf912a9d8bad0991f5df102d` をcommit/push済み。SDK 10.0.404を専用toolchainsへ公式SHA-512確認のうえ展開。
- Windows solution Release restore/build成功 (0 errors、NU1510 2 warnings)。安全profileなしのため全test、GUI/runtime、DPAPI/ACLは未実施。
- I-060 Windows release publish blockerを修正し独立review済み。FDD/SCD Windows生成・manifest/checksum/license全件確認済み。アプリ起動・公開なし。
- 現ログオンprofileで同名アプリprocessを検出したため一切触れず。隔離profile未確認につきPhase 10は未完了、ChatGPTレビュー待ち。実運用移行なし。
- 詳細/必要操作: `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md`。

---

# Phase 10 Windows受入ゲート (2026-12-06)

- 状態: **未完了 / blockerあり**。Windows実行可能な実機環境を確認したが、専用test profile/破棄可能VMを確保できず、W1全test・W2/W3 runtime受入・FDD/SCD起動は未実施。SDK導入、solution restore/build、Windows FDD/SCD publishはPhase 10Aで実施済み。
- 基準: `renewal/develop` @ `9eae42041e8a9b5d90973c7c583a72ca457f1ff2`; worktree isolated from existing main checkout.
- 合成license metadata PowerShell fixture: pass。Cloud 544 Core tests / cross-build / publish evidenceはWindows acceptanceとは区別。
- 実データ/OAuth/Google/既存profile/Actionsに接触なし。Phase 10結果と再開条件は `PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md`。
- ChatGPT最終レビュー待ちで停止。実運用への移行なし。

---

# Phase 9L independent review closure (2026-12-05)

- Base: `renewal/develop` @ `0d9c647086ada74c18434be49cedd765913ec328`. On resume, the worktree already contained ongoing Phase 9L code, test, and documentation edits; all were preserved. Instruction commit `renewal/instructions` @ `8195123a3c0c995a02411753589ebef83406bf4a` was read only.
- K1 started at 403 paths (56 full, 31 partial, 316 unconfirmed). Current independent-review inventory is 411 paths (405 tracked at the base HEAD plus 6 Phase 9L additions); review status is 409 complete, 0 partial, 0 unconfirmed, plus 2 explicit self-reference exclusions. All six Phase 9L additions are included. Static audit is separately 411/411 complete. Independent review is complete for all non-excluded paths.
- I-043 raw-exception UI/status/diagnostic flows were replaced with allowlisted fixed guidance. Binding issue, sync timeout/write-unknown, cancellation, restore recovery marker/rollback, source-changed-after-Google-verification, and operation-completed/refresh-failed states retain dedicated guidance. Synthetic formatter tests pass; actual WPF display is Windows-only and unverified.
- Final Cloud evidence for the reviewed change set: Core Release suite 544/544, 0 failed, 0 skipped; Windows-target Release solution cross-build 0 warnings/0 errors. FDD/SCD isolation publish is recorded in PHASE_9L_RESULTS.md. Corrected NuGet CLI invocation at SDK 10.0.404/NuGet.org reported no vulnerable packages in six solution projects (point-in-time only). FDD/SCD isolation publish was regenerated and hash/license manifests were validated; artifacts remain unpublished.
- I-044 remains a non-reproduced import-order candidate; I-045 gate-selection coverage is fixed. I-043–I-059 current dispositions are in ISSUE_REGISTER.csv; I-052 remains a low-priority bootstrap integrity improvement, while I-056–I-059 are fixed and reviewed. Windows runtime acceptance is still unperformed. Cloud required work is complete; I-044 is a non-reproduced candidate and I-052 is a low-priority bootstrap pinning improvement. Local handoff is a candidate after ChatGPT final review and user approval; this Cloud task stops before local migration.

## Historical: Phase 9J–9K — Cloud最終ゲート（K1独立レビュー未完了）

製品コード検証対象: `renewal/develop` @ `0ab15deabcfb641bf8aefff590fca508a1203bb2`。指示書: `renewal/instructions` @ `99de55ebeecb968cefad7627f4b9f74ac9ed4180`（参照のみ）。J1–J7、K2のCloud修正、K3隔離品質/配布検証を実施。Core 518/518、Windows Release cross-build 0 warning/0 error、FDD/SCD manifest・全hash照合成功、確認時のNuGet/.NET advisory対象に該当なし。

**K1独立レビュー未完了**: 403対象パス中、全文確認56、部分調査31、未確認316。根拠は `INDEPENDENT_REVIEW_COVERAGE.csv`。静的監査台帳は新規2文書込み405/405件。DialogAsyncGuard外のraw exception-message表示リスクI-043は未修正。Windows runtime/WPF/UIA/DPAPI/ACL/通知/トレイ/IPCは未実施。全体の引継ぎ判定は保留。詳細は `PHASE_9K_FINAL_CLOUD_REVIEW.md` と `PHASE_9J_RESULTS.md`。ローカルCodexへ移行せずChatGPTレビューとユーザー承認を待つ。

## Phase 9I — Cloud data safety/sync reliability gate (2026-12-04)

Phase 9I対象は `renewal/develop` @ `ea1c4834260e0bbf94bf98ce3f372c1f5e413c33`、指示書SHA `0e1fe577f17110950e5a16cf7720d05ee0433a31`。指示書branchは参照のみ。I9-01〜07をそれぞれ独立commitで修正/検証/Push済み: `2638c0d`, `975e6e2`, `bb26ae6`, `6ae6e3b`, `514b91a`, `6d29c09` (+ `39aaf7c`検証記録), `36862fe`。全commit `[skip ci]`、main・指示書branch変更なし。

- **データ取込/認証**: FavGCal import承認とsnapshot整合を修正。OAuthは現在のclient_secret.jsonブラウザ方式・scope・token path/DPAPIを維持し、public client_id + primary calendarをsync bindingへ追加。
- **restore/search/sync**: repository接続leaseとexclusive cross-process restore gate、CTS lifetime raceの修正、sync requested-cancelとtimeoutの正しい分類を追加。stable create/conditional write/safe conflict holdは維持。
- **通知プライバシー**: 新しい例外/音声path/toast状態はallowlistに変換。legacy free-form diagnosticsはread/UI時にmaskする。title/calendar ID等、ローカル履歴の表示に必要なイベント文脈は維持し、レコードやDBの一括削除はしない。
- **検証**: 最終Linux Core.Tests 500 passed/0 failed/0 skipped（Phase 9H基準479より+21）。Windows向けRelease cross-build 0 warnings/0 errors。今回変更した範囲の監査台帳完了。Cloud上でWindows/WPF runtime、実OAuth/Calendar/user DB、ACL/DPAPI、power lossは未検証。
- **完了境界**: Cloud Phase 9Iの7 sliceは完了。`PHASE_9I_RESULTS.md`が詳細根拠。監査台帳386行から現在のtracked inventoryへ重複/漏れなしで更新済み。全体独立レビュー・Windows受入は未完了。ローカルCodexへ移行せずChatGPT再レビュー待ち。

# Phase 9E handoff check (2026-12-03)

基準は指定SHA `b2890cde43c08e46f7e4b0e3dc65b7f5d91d4f72`、開発branch `renewal/develop`。指示書SHA `af8b83326484f136b3766cbe98fdff2e0b151e5f` と親指示を `renewal/instructions` から取得し、参照のみでmergeしていない。対象はFDD attribution/apphost、split失敗後のfresh Repository recovery、管理台帳の整合に限定。client_secret方式、SDK/TFM/NuGet versions、DB schemaは変更していない。

- **A 配布帰属表示/apphost**: FDD/SCDの本番PowerShell scriptをPowerShell 7.7.0・隔離workspaceで実行。official NuGet flat-containerから取得した11個のSPDX fallback nupkg SHA-512は復元cache metadataと全一致。manifestは18/18 dependencies・UNKNOWN 0、34 package attribution/license documentsを記録し、fallback 11件は原文nuspecを同梱。17件はnuspec copyrightを示す。NodaTime 3.2.2はcopyright field未宣言のため所有者を推測せず、nuspecと同版upstream commit `e56daa2599a4d1917065c015bda923e7a352a236` のLICENSE/NOTICEをSHA-256照合して同梱。FDDは実際のhost pack `Microsoft.NETCore.App.Host.win-x64` 10.0.15の2文書を含み、.NET/Windows Desktop frameworksは外部要件、runtime pack文書を含まない。SCDはCore/Windows Desktop/host packを各10.0.15で同梱。FDD 65 manifest payload/66 checksum record、SCD 522/523、manifest・全SHA256照合の不一致0。FDDのNodaTime NOTICE欠損注入はpublish失敗し、以前のmanifest hashとsentinel outputを維持。アプリ自身のLICENSEは未宣言のまま。
- **B 分割失敗からの復旧**: split途中、future masterのstable-ID POSTとmoved exceptionのETag付きupdate後にsource master更新を失敗させる既存testを拡張。fresh CalendarRepositoryと新engineを同じ合成SQLite pathで開き直し、COUNT=4の旧master/dirty状態とsync tokenを保持。再試行はPOST・例外updateを繰り返さず、同operation IDを保持し、sourceに対するconditional updateだけを成功させCOUNT=2へ進むことを確認。OS/application process crashそのものとは区別。対象Core test 1/1成功。
- **管理台帳**: 対象381 files、監査完了381、partial/未調査0、duplicates/missing/stale 0（coverage CSV自己参照を除外）。変更したrelease metadata/script/test、split recovery test、license sources、issue/status/acceptance docsのみ差分監査。ISSUE_REGISTER 36件を再確認しCloud未完了区分2は0件。残件は明記済みのWindows受入、実ユーザーデータを使わないため不明な実DB状態、optional設計判断、アプリlicense権利者判断に区別。
- **品質/引継ぎ**: Linux Core.Tests **469 passed / 0 failed / 0 skipped**。Release Windows-target solution cross-build **0 warnings / 0 errors**。PowerShell license fixture pass、FDD/SCD script/hash check pass、`git diff --check` pass。Windows Desktop runtimeがCloudになくWindows/WPF/UIA実行は未実施。実Google/OAuth/user DB、GitHub Actions、署名、公開を実施せず。Cloud必須作業は完了し、local CodexへWindows実機受入を引き継げる。一般配布前のアプリ利用条件は権利者の判断が必要で、Cloud作業の完了とは分離している。

# Phase 9A–9B Cloud finalization (2026-12-02)

作業開始 `b75bfa2e15c9bfd504abbf06187c15df298dc1ec`、ブランチ `renewal/develop`。指示書SHA `efd1f6eda35237bc01d94b9901a1f2708e1b47ad` のCOMMON/8Q–8R/9A–9Bは参照専用。開始時の監査台帳369対象（台帳自身を除く）はすべて監査完了済み。変更した領域・直接影響範囲のみ再監査し、今回新規3ファイルも静的確認したため現行372対象/372監査完了。全ファイル監査を繰り返していない。Windows実機試験とは別状態。main、Google認証方式、TFM、NuGet版、DB schemaは変更なし。

- **繰返し検索の実測**: 検索語・calendar・kind・directive条件を展開前に適用し、一致しないmasterのoccurrence clone/SearchText生成を避けた。保存済み例外は個別fieldで判定。same synthetic SQLite、same output ID/order/SHA、同一snapshot/page token、truncation=false、warmup1/5測定で比較。選択queryは平均allocation228.52→179.32 MB (-21.5%)、full-search median145.70→62.14ms (-57%)。全件一致queryはallocation230.41→228.36MB (-0.9%)、first-page median152.65→134.41ms。測定のばらつきと選択条件を併記、詳細は`SEARCH_PERFORMANCE_AUDIT.md`。
- **通常カレンダー高負荷**: 42日表示・毎分50,000件の合成系列で10,000 work budgetを適用。50,000件/56.90ms/119.95MBからシリーズ1件へfallbackし、5.84ms/16.89MB、`WasTruncated=true`。月・年表示に一部発生予定を表示しない旨のstatusを示す。高密度表示の完全性/閾値は仕様上のトレードオフで、Windows受入が残る。
- **テストfixture**: 7 suiteを専用一時ディレクトリに隔離し、そのdirectory内のSQLite pool/sidecarだけを清掃。全Core 438件に加え、対象7 fixture suiteをisolated TMPDIRで183件実行。isolated runではfixture用`renewal-*` directoryとSQLite artifact残留なし（別Phaseの`renewal-search-probe`は無関係なため保持）。pull/edit raceの固定Delayは実repositoryのsemaphore waiter通知barrierへ変更。ToDo順序testは合成保存時刻を使う。Windows専用fixtureはRelease compileのみ。
- **操作エラー/DST**: すべての製品AsyncRelayCommandはMainViewModel共通factoryを使い、安全な一般エラーをStatusへ出す。想定キャンセルは通知対象外、例外本文はDebug出力しない。DST overlap候補APIとLA重複/欠落/通常時刻のCore testを追加し、予定編集dialogで開始/終了別にUTC offsetを選び、重複時刻の未選択保存を拒否する。Cloudではcandidate conversionを実行検証、WPF対話はWindows受入待ち。
- **検索フォールバック正確性**: 不正recurrenceを持つmasterの例外が、展開失敗fallbackで検索predicateを迂回してfalse positiveになる問題をsynthetic SQLiteで再現。追加testが修正前に失敗し、fallbackの例外にもpredicate適用後に成功。
- **同期・通知・復元故障試験**: Core 437件に既存のsynthetic sync/recovery/reminder/database testsを含め全成功。Cloudでは過去の安定Create/preview/CAS/diagnostic、restore crash journal、snooze atomicity/trigger faultsの成果を再利用。今回のコードではtimeout/statusのGoogle real API、Windows通知、電源断、ACL/disk-full、全restore/sync競合matrixは追加の再現・完了を主張しない。残件はISSUE_REGISTERの新分類で識別。
- **Windows受入手順**: `WINDOWS_ACCEPTANCE.md`にDPI/IME/high contrast/UIA/NVDA/QuickSearch/DST/IPC/tray/通知/同期/backup/CSV/ICS/FDD-SCDを記載。実施結果ではなく手順書。
- **36 issue gate**: ISSUE_REGISTER全36項目にPhase9区分（1 Cloud完了、2 Cloud作業残、3 Windows専用、4 仕様判断/技術制約）を付与。静的監査完了は未完了実装やWindows実動作の完了を意味しない。

最終検証: `./scripts/cloud-env.sh test` 438 passed / 0 failed / 0 skipped。`./scripts/cloud-env.sh build` Release Windows solution cross-build 0 warning / 0 error (Windows test assembly compile only)。`./scripts/search-benchmark.sh --recurrence` は結果・page snapshot正確性を確認。git diff review/check、ledger↔tracked reconciliationを最終gateで再確認する。実Google/OAuth/user DB、GitHub Actions、Windows実機は未使用。現在のコードから一時領域へwin-x64 FDD/SCDを再publishし、Pythonでassets-relativeの18 package license metadata (UNKNOWN 0)とmanifest/SHA256を照合。FDD 29 payload/30 checksum、SCD 483/484 checksum全一致。publish script自体はpwsh不在で実行せず、metadata resolverの過去synthetic fixture結果を再利用。SCDにSDK/runtimeのLICENSE/ThirdPartyNoticesが同梱されないことを確認。必要noticeの追加は未実装かつ法的再配布適合未評価のため、distribution/cloud exit gateは未完了。SCD/FDD起動・署名・公開なし。

# Phase 8Q–8R A2 static audit, distribution and UI closure (2026-12-02)

作業は指定開始SHA `31faf64da8aa3bf4676d72d92a1994263ce9d559`、`renewal/develop`を基準に継続。指示書SHA `cfa6dc6986564120ffe9454fcd413b3c52745d23` を読み取り専用で参照しmergeしていない。A1 independent commit `9300651cde439a03cc232dcb9688af451a37f4eb`で初めに22/40 (Windows test 19 + documents 3)を完了。今回さらに残production 18/18を全読解し、開始時40 filesの静的監査は40/40完了。Windows実機検証とは別状態。current ledgerは新規3 filesを含む369 pathsすべて静的完了/0 partial/0 uninspected。新規追加3件（release metadata helper/PowerShell fixture/MonthEventLayer UIA test）は元40件と別集計。

- **B manifest** commit `1477439`。`project.assets.json`のpackageFoldersとlibrary.pathから実復元nuspecを照合するresolverを追加。path traversalとDTD拒否、id/version一致、license expression/file/url/legacy URL、file存在、個別UNKNOWN理由をsynthetic fixturesで確認。現行FDD/SCDで各18依存・UNKNOWN 0、file licenseをfile型/実ファイル存在として記録。FDDは29 payload/30 checksum entries、SCDは483/484。全manifest payload/hashを検証。法務適合/notice十分性の保証ではない。
- **C UI回帰** commit `0936804`。`IsQuickSearchRunning` setterが終了・開始時に`CanPrevious/CanNextQuickSearchPage`を通知する。201件のsynthetic SQLite ViewModel regression source追加。MonthEventLayerはsegment objectごとにAutomationPeerをcacheしtreeとselectionで同一peerを使い、削除済みpeerの操作を抑止、正しいChildrenInvalidated/selection UIA eventを送る。UIA peer identity regression source追加。Windows-targeted tests compileしたがCloud LinuxはWindowsDesktop runtimeがないため実行不可。
- **C3 recurrence measurement** 実Repository + SearchEventsPageAsync + expansion pathを合成SQLite上で計測。100 Japanese daily RRULE series/10 moved exceptions/RDATE/EXDATE/EXRULE、35,788 occurrences。5回後、first page median 190.79ms / p95 522.15ms / allocation平均246,937,633 bytes、next page 183.19ms / 289.14ms / 246,931,795 bytes。性能懸念あり。CRUD/sync/import/bulk/restoreを覆うcache invalidation epochなしと判断しcacheを追加せず、既存50,000 work limitと正確な再展開を維持。詳細`SEARCH_PERFORMANCE_AUDIT.md`。
- **プライバシー** Fav import debug出力の予定名/日時と、同期済みIDが欠落する同期エラーの例示予定名/日時を除去。合成sentinel testを追加。share-safe診断formatterはallowlist outputを維持。
- **Cloud検証** Core.Tests 433/433 passed。Windows Release cross-build succeeded 0 warning / 0 error。PowerShell license fixtures pass。FDD/SCD manifest/hash pass。Windows-only test runtime attempted but aborted because `Microsoft.WindowsDesktop.App 10.0.0` is not installed on Linux; no UIA/button binding runtime claim. No Google/OAuth/user DB/GitHub Actions.
- **未完了境界** recurrences caching/optimization not implemented; Windows UIA/NVDA/dispatcher/button behavior and app launch not tested. Remote `renewal/develop` has unrelated/divergent history at last inspection; non-FF push will be attempted without force and may be rejected.

Phase 8Q–8R: A1, A2 static audit, B and C code/test-source slices complete; release gate is partial until Windows runtime acceptance and recurrence optimization decision.

# Phase 8Q–8R A1 静的監査クローズ（2026-12-02）

作業基準は指定開始SHA `31faf64da8aa3bf4676d72d92a1994263ce9d559`、branch `renewal/develop`。Phase 8Q–8R指示書SHA `cfa6dc6986564120ffe9454fcd413b3c52745d23` と親指示を `renewal/instructions` から読み取り参照し、mergeしていない。ローカル開始HEADは指定SHAと一致、作業treeはcleanだった。取得したGitHub `origin/renewal/develop` は別履歴の `42b934bd7d5661d2d22f7020377d1902cc2000bc` で、指定SHAを祖先とせず、同期センターの5-file変更を含む。内容を調査し、既存先行変更は保護する。non-fast-forward/履歴上書き禁止のため、push可否は最終段階でも別途評価する。

- **A1監査**: 開始時の残40 filesのうち、Windows-targeted test source 19件と管理文書3件を全読解し、assertion/fixture/本番呼出し範囲/境界/競合およびsource-text-only checksを記録した。A1で**開始時40件中22件を監査完了**へ移行（テスト19・文書3）、18件（本番コード18）が残る。今回の**新規追加ファイル0件**。現行ledgerは366件中348完了/18部分調査/0未調査。静的監査の完了はWindows実機試験完了を意味しない。
- `GoogleCalendarSyncServiceTests.cs`全4,557行を関数群ごとに読み、synthetic SQLite/fake API試験110 Fact/Theory attributes・663 Assert callsを確認。Core.Testsへlinkされた条件付き範囲とWindows ViewModel範囲を区別した。実Google API/OAuthは使っていない。
- `CalendarRepositoryTests.cs`等Core source-link対象は既存のLinux実行記録を参照し、今回のA1監査で同じtest suiteを再実行していない。その他のWindows-targeted test sourceは静的読解・既存Release cross-build evidenceまでで、Windows runtime未実施。
- テスト台帳の対象19行は現在のFact/Theory属性とAssert呼出しを再集計。source structure assertionsを含むBackupRestoreConcurrency/CalendarRepository/DialogDto/ReminderNotification/RestoreMaintenance/Search testsはD混在としてsource-only範囲を明記。`I-035`にGUID SQLite fixture cleanup不足と時間待ちrace testを確認済み事項として追加（修正・再現未実施）。
- **ゲート**: A1は完了し、独立commit対象。A2の本番コード18 files監査、配布license UNKNOWN、QuickSearch pager notification、MonthEventLayer AutomationPeer identity、recurrence performance measureは未着手。全Phase 8Q–8Rは未完了。GitHub Actions/実データは使用していない。

# Phase 8O～8P Audit and Functional Gate (2026-12-02)

開発ブランチ `renewal/develop`、開始SHA `ce9b7cd7e514d864cc730990c061c228c60358cb`。指示書SHA `45f696a79d6de62a76cdad9604ea5ea90543f35b` のCOMMON/8M–8N/8O–8Pを参照専用で確認し、指示ブランチはmergeしていない。認証方式、TFM、NuGet版、DB schemaは変更なし。実Google/OAuth/ユーザDB/GitHub Actions不使用。

- **同期センター診断**: `SyncDiagnosticsSnapshot`にcreate operation単位の行を追加し、孤児、clean rowに残るoperation、複数intent、重複mappingを一覧表示する。安全な`Held/OutcomeUnknown`単一operationだけ既存one-use preview→利用者確認→再GET/CAS導線へ接続。それ以外の自動解決・再POST・削除は追加しない。合成SQLiteの診断testで複数intent/孤児/clean row/duplicate mapping、Google API 0回、DB不変を確認。
- **診断export**: 既定CSV/logをWPF非依存allowlist formatterに切替。共有用は集計/分類/操作/状態/日付/HTTP status/countのみで予定名、local/Google/calendar ID、token、payload、自由記述エラーを出さない。個人用詳細CSVは保存前警告を表示するが、認証情報と生エラーは含めない。synthetic sentinel test通過。実際のWindows保存dialog操作は未実施。
- **QuickSearch**: MainViewModelから既存`SearchEventsPageAsync`へ接続し、通常予定はDB 200行/pageだけをUIに保持する。前/次、件数・範囲、snapshot invalidation、recurrenceによる部分結果の案内を表示。Core page-state tests通過。全件結果は追加保持しない。
- **繰返し予定**: 再展開cacheは実装しなかった。現在のrepository fingerprintは各検索時にDB状態を調べるが、expanded resultを再利用する間にevent write、sync、bulk edit、import、restore全てを覆うrevision/epoch契約がない。安全に無効化できる証拠なしのcacheはstale結果を返す恐れがあるため、既存の正確なbounded expansion/cancellationを維持。performance benchmarkと拡張結果再利用は未達。
- **月表示アクセシビリティ**: DrawingContext描画を維持しつつ、各予定のAutomationPeerで日付/件名、selection/invoke patternを提供。矢印キーで予定を選択、Enter/Spaceで編集を起動。Windows UI Automation tree、NVDA、focus visual、複数週segmentの実機確認は未実施。
- **配布検証**: 公式PowerShell 7.7.0を既存SHA256照合済み一時環境で使用し、隔離workspaceで`publish-release.ps1`のFDD/SCDを実行。FDD manifest 29 payload/30 checksum、SCD 483/484、全SHA256一致。両manifestの依存18件は全てlicenseが`UNKNOWN`となった。linux cache path/filenameを修正して再検証したが同じ結果で、license抽出不具合は未解決のまま。成果物/tmpのみ、Windows起動/署名/公開なし。
- **監査**: 現行manifestは366件、326監査完了/40部分調査/0未調査。今回追加5件（QuickSearchPageState、診断formatter、対応するCore tests3件）は全読解・直接test確認で完了へ追加。Windows-targeted test 19件と管理文書3件およびproduction残17件は全件閉鎖できておらず、40件の静的監査完了目標は未達。詳細は`AUDIT_COVERAGE_CURRENT.csv`。
- **検証**: `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test` **433 passed / 0 failed / 0 skipped**。Release Windows-targeted solution buildはMSBuild worker異常終了を一度確認、同一コードを`dotnet build ... -m:1`で再実行し**0 warning / 0 error**で成功。Windows-targeted testsはコンパイルのみで実行していない。

Phase 8O–8P gateは**未達**。同期診断、既定export privacy、DB paging、month keyboard/UIAのCloud実装は接続済みだが、全40件静的監査、recurrence expansion reuse/performance、Windows accessibility runtime、残る同期/restore conflict matrixが未完了。

# Phase 8M～8N Final Cloud closure (2026-12-02)

開始SHA `c5609ac7d125e4ae96c9027d8af0d9de4bfd3d4e`、開発ブランチ `renewal/develop`。指示書SHA `aada07536f1126178b57e2edff1e91d6c1abe989` のCOMMON/8K–8L/8M–8Nを参照専用で読了。認証方式、TFM、依存版、DB schemaは変更なし。Google実データ/OAuth/ユーザDB/GitHub Actionsは不使用。

- **監査**: 台帳は今回360件から361件（新規プロセスクラッシュtestを追加）へ更新。全読解と関連テストまで確認できた12件を監査完了へ移行し、現状 **321完了 / 40部分調査 / 0未調査**。40件は次の静的監査対象。新規test sourceを全読解し、実装差分・変更testの根拠も`AUDIT_COVERAGE_DELTA.csv`へ追加した。よってユーザー目標の全51件監査は**未完了**。Windows実機受入と静的監査を区別する。
- **復元中断**: production `BackupService`を隔離子プロセスから呼び、DB移動、WAL移動、SHM移動、prepared DB配置後の4境界で親からプロセスツリー終了。各境界で永続journalとrollback候補/sidecarを検証し、新規production `CalendarRepository.InitializeAsync()`がrecovery pendingで拒否されることを確認。OS電源断、disk-full、ACL、Windowsは未検証。
- **通知snooze**: `SnoozeAsync`でsnooze/attempt/historyを一つのSQLite transactionにまとめる。3個のsetting keyそれぞれへSQLite trigger故障を注入し、transaction rollbackと全状態不変を確認。診断setting保存はcommit後の任意更新として扱い、失敗をsnooze失敗と誤表示しない。OS通知/DB間のexactly-onceは保証しない。
- **CSV**: bounded parserの旧StreamReader BOM互換をUTF-8(BOM有/無)/UTF-16LE/BE/UTF-32LE/BEで合成確認。不正encoding拒否、escaped quote後のfield上限、キャンセル、対象calendar immutable listを検証。最終確認dialogは全対象calendarの表示名とIDを表示し、未知IDも識別する。Excel/LibreOffice実ファイルとWindows picker/dialogは未確認。
- **Cloud検証**: `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test` **427 passed / 0 failed / 0 skipped**。`... build` Release Windows-targeted solution cross-build成功、**0 Warning / 0 Error**。Windows-targeted test assemblyはbuildでコンパイル確認のみで、Windows runtime/UI testは未実施。現行sourceからwin-x64 FDD/SCDを`dotnet publish`で一時領域に作成し、FDD 29件/SCD 483件の全payload SHA256を生成・再照合。checksum list SHA256はFDD `fa86f5bc5181da4d4605990cebb58f79898cec6e200be0d3a1699bf7ad23c0f5`、SCD `48caed52c4b6672eb6649899bb4176289a27d13356c481ca94f112c9bb7e6218`。PowerShell未導入のため、`publish-release.ps1`のmanifest/license検査手順自体は未実行。`git diff --check`は最終差分で確認済み。
- **未完了slice**: 検索の再帰予定/QuickSearch最適化、同期センター残機能、月表示予定AutomationPeer実装、Windows UI/IME/DPI/スクリーンリーダー受入、残40ファイルの完全静的監査。今回、preview後に新規競合を含めない検索/同期設計を保ち、無関係な追加リファクタは行わなかった。

Phase 8M–8Nの完了条件は**未達**。具体的には静的監査残40件、Windows専用のWPF/通知/DPAPI/IPC/accessibility実機受入、sync center/recurrence quick search/UI automationの実装または受入を残す。

# Phase 8I～8J Cloud exit gate update (2026-12-02)

# Phase 8K～8L remaining closure (2026-12-02)

開発ブランチ `renewal/develop`、作業開始SHA `0799859db38d200dd5fe5168bad16a19d42e2c2a`。指示書SHA `e1fe93da3834cac8c610e621a4fe157331e62e28` のCOMMON/8I–8J/8K–8Lを参照専用で確認し、指示書ブランチはmergeしていない。アプリのTFM、NuGet、client_secret認証方式、DB schemaは変更なし。実Google/OAuth/ユーザーDBおよびGitHub Actionsは不使用。

- **CSV import safety**: CSV parserをWPF非依存Coreへ移し、実読取サイズ・フィールド・レコードの上限、構文/型エラー診断、全行previewを実装。UIはpreview後に利用者が有効行の取込を明示承認し、保存先calendarと同期予定を確認する。承認時はpreviewの不変snapshotを一度だけ保存し、同時に発生したevent ID競合をtransaction内で拒否。eventとstable Google create intentは同一transactionで保存する。キャンセル・承認なし・重複・上限超過はDBを書き換えない。合成データCore testsを追加。
- **Search**: 通常予定DBページ検索で、別COUNT queryを結果fingerprint scan内の行数集計に統合。read transaction、filter/order、snapshot fingerprint、LIMIT/OFFSET、キャンセル契約は維持。synthetic SQLite 1k/10k/100kでID/順序parityを確認。100k first pageはmedian 160.47→152.05ms、allocation 52.43→32.62MB。一方next pageは151.88→156.19msと約2.8%遅く、100kでのallocationは約37.8%減。小規模も時間回帰があるため一律高速化とは結論しない。recurrence fallback、QuickSearch、全件fingerprint scanは残る。
- **Reminder reliability**: 本番Core reminder serviceに対し、retry/snooze state遷移とin-flight notifierを待つshutdown drainの合成動作testを追加。DB保存故障の全matrix、Windows notifierは未完。
- **Audit**: current manifest 360 paths中 **309監査完了 / 51部分調査 / 0未調査**。開始時69 partialから18 pathsを完了へ移行。新規/変更pathもcurrent ledgerへ反映。全静的監査は未完了であり、Google sync engine、repository、App/UI、Windows test等の部分調査を残す。
- **Validation**: Linux Core suite **411 passed / 0 failed / 0 skipped**（テストfixtureのSQLite一時DB cleanup修正を含む）。Phase 8K時点では次段階の最終確認予定として記録。Phase 8Mで最新コードのRelease Windows-target cross-buildを実施し、0 warning / 0 errorで成功。検索benchmark結果は上記のとおり。隔離PowerShell Linux環境でwin-x64 FDD/SCD配布スクリプトを実行し、FDD 29 payload/30 checksum entryおよびSCD 483 payload/484 checksum entryのSHA256を全件検証。Windows実行、署名、復元プロセス再起動/電源断故障注入は未確認。依存脆弱性はNuGet公式VulnerabilityInfoの取得時点snapshotで32 unique ID-versionとの一致0。NuGet CLI例外は未解決扱いとし、feed外/将来情報や全runtime/nativeの適用性を「脆弱性なし」とは判定しない。

Phase 8K–8Lの完了条件は**未達**。CSV実装と通常予定検索の最適化、Linux動作test、配布hash検証は進んだが、残51 pathsの静的監査、再起動をまたぐbackup recovery fault matrix、通知DB保存故障matrixおよびWindows実機受入が残る。

開発ブランチ `renewal/develop`、開始SHA `257c221741cb5954ca0d909fe9856e0e306b92cd`。指示書SHA `f9efcc45b0e8988b6d6807ee86592909634eb519` と親指示書を `renewal/instructions` から取得し、参照のみで確認。指示書ブランチはmergeしていない。開始作業ツリーはclean。

- 現行監査台帳: 359ファイル（監査完了290 / 部分調査69 / 未調査0）。基準282ファイル: 完了193 / 部分89 / 未調査0。静的監査完了はWindows動作受入を意味しない。今回新規 `DatabaseRestoreRecoveryJournal.cs` を追加。残69件は `AUDIT_COVERAGE_CURRENT.csv` の部分調査行を参照。
- 復元保護: restore swap前にサイズ/version/path検査付き永続journalをWriteThrough/Flushし、成功時または全rollback検証後だけ解除する。markerの破損/不明状態、marker pathがdirectoryの場合、読み取り権限/IO異常、rollback失敗ではRepository初期化・DB作成・migrationを拒否する。startupはVM/Repository初期化後に通知と自動同期を始めるため、guard失敗で後続処理に到達しない。自動/画面内復旧はなく、marker削除や候補選択をアプリが行わない。合成SQLite故障試験でmarker保持、再Repository instanceの初期化阻止、旧DB/sidecar保全を確認。電源断/ACL/disk full/Windows試験は未実施。
- 通知故障注入: 本番Application service + 本番SQLite + synthetic repository fault + fake notifierを実行。Delivered台帳保存失敗後の新サービス起動はInFlight→OutcomeUnknownとなり自動再通知0回。 marker pathがdirectoryである境界回帰テストも追加。Delivered保存後のfired/snoozed/history各write失敗後も再起動後0回再通知。注入された失敗をfixture flagでassertする。
- NuGet公式VulnerabilityInfoを直接取得し、現行project.assets 7プロジェクト/121 package-target行/32 unique ID-versionをNuGet.Versioningのrange semanticsで照合。retrieved `2026-12-02T11:52:45Z`、base update `2026-11-30T23:39:07Z`、incremental update `2026-12-02T11:39:18Z`、match 0。NuGet vulnerability CLIの過去の内部例外は解消したとみなしていない。feed外/将来の脆弱性、FDDの外部Windows Desktop runtime、SCD/native dependencyの別評価は未確認。feed URL/hashと注意点は `SECURITY_DEPENDENCY_AUDIT.md`。
- 検証: `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test` 402 passed / 0 failed / 0 skipped。`... build` Release Windows-target cross-build 0 warning / 0 error。Windows WPF/通知/DPAPI実行とGitHub Actionsは未実施。 FDDおよびSCDのwin-x64配布scriptを隔離した一時checkoutで再実行し（今回の最新ソースで再生成）、FDD 29 manifest payload / 30 checksum entries、SCD 483 payload / 484 checksum entriesの全SHA256SUMS検証に成功。成果物は一時ディレクトリのみ。

Phase 8I～8Jの完了条件は未達。特に残69ファイルの静的読解、通知のstop/dispose/snooze/retry/restore matrix、restore interruption/process restart matrix、同期/検索/UIの具体残件が残る。Cloud実装とWindows実機受入を分けて追跡する。

# Phase 8E–8F current gate (2026-12-02)

開始SHA `e1906e454a1b3b6a148f69d5f8f94753a3ea7e70`、branch `renewal/develop`。指示SHA `1f915aa5cb3016f629accd8ff7fd883c2a8e628f`のCOMMON/8C–8D/8E–8F文書を指定revisionから参照し、instructions branchはmergeしていない。

同期競合のpreview承認を広範なbool authorizationからone-use descriptorへ変更した。旧bool APIはObsolete化し、明示trueはfaulted Taskで拒否する。承認はpreviewに出たuntrusted conflictsとbinding/policy/calendar/local/remote identity、local field fingerprint、remote ETagへ束縛し、local rowを再読込する。PullはETagを再取得し、Pushは既存If-MatchとCASを維持。preview後の新規conflict、local revision/remote ETag/binding/policyの変化、同じ承認の再利用は保留する。8件のpreview承認/legacy拒否回帰が通過。

Backup restoreはsynthetic SQLiteでprepared DB swap失敗を注入し、旧DB/WAL/SHMと旧setting値の回復を確認。PowerShell 7.7は一時導入し、隔離checkoutでFDD/SCD win-x64 publishを実走。manifestとSHA256SUMSを検証し、FDDで欠損/余分/改変ファイル拒否、staging swap失敗rollbackを確認。SCDは483 payload + manifestを含む484 checksumを照合。成果物はtmpに限定し、公開・署名なし。通知はCore ledgerのInFlight restart→OutcomeUnknown/自動再送block/明示retry policyを合成テストで確認したが、ReminderNotificationService全故障行列とDB保存失敗注入は未完。

検証: `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test` **385 passed / 0 failed / 0 skipped**。`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh build`: 0 warning/0 error。Windows-targeted test suiteはcompileのみ。Windows UI/notification/DPAPI/実APIは未実行。Actions、実Google/OAuth/ユーザーDBなし。

監査は基準282 pathsで **191完了/91部分/0未調査**。最新mainに追加された候補を含むcurrent inventoryは358 pathsで **265完了/93部分/0未調査**。今回、旧管理文書14件を全読解し、現行source/testを含む追加51件も監査完了へ移行した。現行engine/BackupService等の残余部分調査は継続中。Windows実行受入とは区別する。

# Phase 8C–8D final-audit continuation (2026-12-02)

開始SHA `a6922d354a955e843661d80d83a73c59312a3231`、開発branch `renewal/develop`。指示書SHA `80f20ce878815de90752e23b516833d3e32ea486`のCOMMON/closure/final-audit指示を参照のみで確認し、instructions branchはmergeしていない。

信頼できるsync snapshot/schema/remote identity/ETagがないdirty conflictでは、旧経路がPreferLocal/PreferGoogleにfall throughし得ることをsynthetic SQLite/fake API testで再現。default経路ではpush/pullを止め、previewに両値とfield diffsを表示する。previewを確認した手動操作だけアプリhostがpolicy overrideを有効化する。MainViewModelは通常/自動/dirty-only recoveryでfalseを明示する。Application engineのpublic legacy overloadは既存直接呼出し互換のためoverride=true既定値を維持するため、別hostは保守的に動作させる場合falseを明示する。

Held stable-ID createは、current binding/canonical calendar/stable event ID/private marker/ETag/original create payload/duplicate mapping absenceを再検証し、original payloadと一致した場合だけ同期センターで明示確定できる。別payloadは保留し、Googleへ新しいPOSTや更新を送らない。最終SQLite transactionはoperation stateとlocal revisionをCASする。orphan/multiple operation/mismatchは自動復旧しない。

一括編集/削除はdialogで最新pageを確認したrow snapshotをViewModelへ渡す。DB write transaction内でselectionのrevision、remote identity/ETag、dirty/tombstone、recurrence、datetime/text/color/todo/reminder stateを再比較し、一つでも変われば全bulkを拒否する。合成SQLiteでstale selectionの拒否と最新行保持を確認。

通知helperの静的監査でprimary成功後optional fallbackの例外がfallback再呼び出しを起こす経路を修正しtest sourceを追加した。Windows-targeted test runtimeはCloudで未実施。

検証: Core suite **376 passed / 0 failed / 0 skipped**。Release Windows cross-build **0 warnings / 0 errors**。Held filtered test 1/1、bulk atomicity filtered test 1/1成功。Windows実機のWPF/通知、Google実データ/OAuth/ユーザーDB未使用。GitHub Actions未起動。

監査manifest 282基準pathsは開始時 **137監査完了 / 145部分調査 / 0未調査**。既存監査に全source読解根拠が記録され、残件が実機操作のみの31 fileに加えて8 fileを静的読解の完了により監査完了へ移行した。現在 **176監査完了 / 106部分調査 / 0未調査**。今回の変更source/test pathsを`AUDIT_COVERAGE_DELTA.csv`へ追加。「114部分調査」は文書誤記で、当時の台帳値は106。現在は91部分調査であり、静的監査とWindows実機検証は別扱い。`ISSUE_REGISTER.csv` I-002/I-004/I-009を更新し、fallback retryをI-033へ登録。

# Phase 8A–8B closure (2026-12-02)

開始SHA `375eaff0c1f77ab8a5a1259828890e35286c95e1`、branch `renewal/develop`。指示書SHA `5c209ce73a41cf2354f81212e2867595612a38c1`を参照のみで取得。

## B2 search concurrency/selection guard and B3 ICS import limits

`EventListDialog` now sends toolbar search, page movement, post-edit reload, bulk-operation preflight, and close invalidation through one latest-request coordinator. Superseded/canceled page and reload errors are discarded so stale requests cannot publish results or errors after a newer action or close. Bulk edit/delete re-query the current page snapshot before mutating; an invalidated result or missing/deleted selection aborts and refreshes the visible page. This is conservative and can ask the user to select again after any snapshot change.

The coordinator is a platform-independent Core service with four behavioral tests. `CalendarEventSearchServiceTests` now also verifies SQLite snapshot invalidation and page reset after soft delete. Existing source-structure tests were updated for the coordinator API and explicitly remain non-runtime assertions.

ICS ZIP loading now rejects compressed archives above 128 MiB, archives above 512 entries, more than 128 ICS entries, any expanded ICS above 32 MiB, total expanded ICS above 128 MiB, more than 250,000 events, lines above 1,000,000 characters, or more than 512 distinct properties per event. Expanded-byte caps are enforced on actual stream reads with a one-byte overflow probe; ZIP declared lengths are only an early rejection. The existing BOM-aware reader, folded-line handling, UID matching and TZID conversion remain. Caps are configurable to support synthetic boundary tests.

Cloud Core.Tests: **371 passed / 0 failed / 0 skipped**; Release Windows-targeted solution cross-build succeeded with **0 warnings / 0 errors**. Windows WPF interaction, mid-stream cancellation timing, and real user ZIPs were not exercised. `ISSUE_REGISTER.csv` I-032 is implemented and synthetic-tested; I-009 notes the page selection guard and remaining full fingerprint scan. The 282-path audit manifest is now **137監査完了 / 145部分調査 / 0未調査**. All original 57 untouched Windows test sources and 6 historical plan/spec documents were read and categorized; this closes the untouched cohort, not the remaining partial static audit. New/changed Core source/tests are additionally recorded in `AUDIT_COVERAGE_DELTA.csv`.

IPC B1 was separately committed and pushed as `4d2240a`. B2/B3 are implemented and validated below; this closure update is being committed and pushed separately.

---

## B1 IPC close-out
修正前はWPF `OnStartup`がIPC clientを同期待機し、`OnExit`がlistenerの`DisposeAsync`を同期待機していた。listenerの最初のawaitは`Start()`呼出し元SynchronizationContextを捕捉するため、終了dispatcher停止時に継続処理がstallする。Core testでnon-pumping context上の停止を修正前4秒timeoutとして再現。修正後はOnStartupのclient callをasync await、listenerをthreadpoolへ隔離し内部awaitをcontext-free化。通常tray shutdown drainにIPC stop/disposeを含め、OnExit fallbackは非待機`RequestStop`のみ。listener fatal errorを型名だけdebug出力し、IOException後はbackoffする。

Cloud test: `SingleInstanceActivationTests` 6件が成功（6/6）。Windows Release solution cross-build 0 warning/0 error。Windows ACL、実multi-process rapid launch、foreground policy、WPF window/tray操作は未実行。GitHub Actions/Google実データ/OAuth/user DB不使用。

B2/B3は下記の継続sectionで実装・テスト済み。監査台帳は282基準pathsとdelta pathsを継続して更新する。

---

## Phase 7C・8A継続（指示SHA 253c7aad、2026-12-02）

開始SHA `46a7fc017a27f5f84693f64fd8470edf106f8e10`、ブランチ `renewal/develop`。指示branchは参照専用で、開発branchへmergeしていない。アプリコードでは通知復元stateの同一予定revision条件、二次起動からのIPC activation、検索一覧のSQLite LIMIT/OFFSET pageを実装した。

復元時は稼働DBのReminderDeliveryAttemptをOccurrenceKeyだけでなく予定ID・calendar・revision identityで検証し、同一identityならUpdatedAtと明示retry/snoozeを比較して統合する。異なるrevisionの再通知状態を旧backup予定へ移さない。synthetic SQLite testsで新しいretry/snoozeの保持とrevision mismatchの拒否を確認。

二重起動では既存Local mutexを維持し、AbandonedMutexExceptionの所有権を処理する。SID・Windows session由来名のpipeとCurrentUserOnly、固定4-byte request/1-byte response、短いdeadlineを使い、2つ目のプロセスは起動初期化/DBを開始せず既存Dispatcherへ表示/復元/Activateを依頼する。Cloudのnamed-pipeプロトコルtestsは成功。Windowsでのsession ACL、foreground activation policy、tray/最小化実機挙動は未確認。

通常予定の一覧検索は単一SQLite read transaction内で候補抽出、COUNT、順序付き結果fingerprint、LIMIT/OFFSET page取得を実施し、最大200件だけをmaterializeする。検索文字、表示カレンダー、種別、日セルdirective、CurrentCultureIgnoreCase title、ordinal ID順を維持。各pageでcountとfingerprint用のmatched rows scanが残る。繰り返し/例外を含む検索は正確さを保つ既存展開経路へfallbackし、全件memory展開が残る。synthetic 430 row parity/filter/snapshot/culture test、編集後page先頭復帰、recurrence fallback testを追加。

Core.Tests **356 passed / 0 failed / 0 skipped**（`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test`）。Windows向けRelease solution cross-build **0 warning / 0 error**（`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh build`）。Linux上ではWPF assembly compileのみ。synthetic search/page benchmarkは1k/10k/100k件で全件検索先頭200 IDと一致、median 3.28/49.17/177.34 ms、allocation 745,528/5,461,960/52,626,080 B（合成環境のみ）。`git diff --check`成功。NuGet package、target framework/schema、GitHub Actions、Google実データ/OAuth/user DBは変更・利用していない。

coverageは基準282 pathsのうち **73監査完了 / 146部分調査 / 63未調査**。新たに既存Windows test source 20ファイルを全読解し、assertion種類を見分けて監査完了へ移行した。test paths 130件は28完了/45部分/57未調査。Windows test suiteとsuperpowers spec/plan文書の未調査/部分調査が残り、全面監査は未完了。`ISSUE_REGISTER.csv`: I-009は通常予定のbounded result memory改善だがfull scan/recurrence fallback残存、I-022はIPC実装済み・Windows受入待ち、I-032にICS ZIP無制限読込の潜在リスクを追加。

## Phase 6C～7B Cloud更新（指示SHA 199908ff、2026-12-02）

開始HEAD `282f4390c617b7721003932351a4f11998a4ea70`、作業ブランチ `renewal/develop`。指示branchは完全SHAで参照し、開発branchへmergeしていない。

7Aでは既存backup v1を維持しつつ、復元ZIP 4 GiB+64 MiB、16 entry、manifest 64 KiB、DB 4 GiBの上限、必須entry重複拒否、manifest/DBの実stream bounded copy、declared/actual byte一致、復元先空き容量（DBの2倍+64 MiB）を追加。SQLite integrity/migrationを通すまで稼働DBを移動しない。復元DBの通知fired/snoozeを同じoccurrence keyで保守的に維持し、配送attemptは予定ID・revision・calendar等のidentity一致時のみmerge。平文ZIPであることを作成前に確認させる。暗号化は独自実装せず未導入。

7BではFileAppLoggerから例外本文・stack traceを除き、CRLF/control文字を整形、recordを16 KiB以下、日次5ファイル×5 MiB以下、30日保持に制限。release scriptへabandoned mutex handling、停止後にpublishが欠ける場合のprevious出力回復、SDK/RID/deployment/package license/file SHA-256 manifestとSHA256SUMS生成を追加。OAuth key/DPAPI設定、scope、token移行は変更していない。

Cloud Core.Tests: **347 passed / 0 failed / 0 skipped**。Windows Release solution cross-build: 最新変更後に成功、0 warning / 0 error。Windows/WPF UI/DPAPI、pwsh release script実行はCloudで未検証。NuGet.org feedで現復元package advisory照合は各project「no vulnerable packages」(2026-12-02実行)。`DEPENDENCY_INVENTORY.csv`は7 projects/121 project-package-target rows/32 unique package versionsへ更新した。feed時点外の脆弱性を否定しない。実Google/OAuth/user DBとGitHub Actionsは未使用。

本Phaseは7A/7Bの重要な実装slice完了。通知stateの異なるrevisionや復元DBにイベントがないattemptはmergeしないため、それらの重複配送防止導線は未解決。force-kill/各move故障、ディスクfull実測、Windows ACL、PowerShell/FDD/SCD実走、同期診断PII、I-007 immutable account subject、6C IPC/lifecycle残課題と全監査は継続。開始時監査282 paths (31 complete / 115 partial / 136 untouched)。今回変更版は `AUDIT_COVERAGE_DELTA.csv` に記録する。

## Phase 5C継続・6A～6B（指示SHA ae18fa37、2026-12-02）

開始HEAD `c4b02852fb1304389dd8cb9b5d4139b3a6bffc0d`、開発ブランチ `renewal/develop`。`renewal/instructions`のCOMMON/前Phase/Phase 5C-6A-6Bを指示SHA `ae18fa376053cd56eeff675f31ebe30a66ab00c2`から参照し、mergeしていない。起動・終了をasync drain化し、終了中の操作受付停止、startup/automatic sync/reminder/search/refresh/task persistence drain、15秒後の明示的終了/待機選択、初期化失敗後の再試行を接続。reminder serviceにin-flight attempt ledgerを加え、終了前InFlight記録、配送結果unknownの自動再送抑止、通知センターからの明示再通知と予定revision検査を行う。時刻処理をTimeProvider注入可能にし、予定/終日/ToDoの純スケジュール計算をCoreへ抽出した。Google Calendar同期再照合で複数operation時の例外再発を防ぎ、安定ID重複mappingをpreview/最終transactionで保護し、intent予約IDを通常Pullで二重取り込みしない。READMEの通知方式記述を実装に合わせた。

Cloud Core.Tests **339 passed / 0 failed / 0 skipped**。Release solution Windows cross-build成功（warning/error 0）。WPF/Windows test assemblyはcompileのみ。IPCによる二次起動window activation、OS終了/DPI/monitor/音声実機、通知の完全なfailure/restart/restore/TimeProvider注入service matrix、検索の真のDB pagingとWindows操作、全同期race、旧issueを含む全コード監査は未完了。監査基準282ファイルは31完了/115部分調査/136未調査。新規コード6ファイルとApplication側同期engineの増分監査をAUDIT_COVERAGE_DELTA.csvに記録する。Google実データ、OAuth、ユーザーDB、GitHub Actionsは使っていない。

本作業は6A/6Bの中核sliceおよびC同期修正は実装済みだが全要件の完了ではない。I-022はIPC activation未対応、I-023はアプリ所有taskのdrain改善済みだがOS終了/全非同期所有者を未検証、I-024はledger/explicit retryありだがpopupとDBを跨ぐexactly-onceなし、I-029 README文言訂正済みだが実機確認と旧Toast設定整理は残る、I-030 command全箇所監査は継続。Windows実行はlocal Windows gateに残す。

## Phase 3B継続・Phase 4A–4B検索基盤（2026-12-02）

開発ブランチ`renewal/develop`、開始SHA`52fb484ea24de4c859ff77da13c72373362b3c19`。指示書SHA`9e00616e3e75f91f920f4632d0fb4e0d0148eef0`は参照のみで使用。最新の監査内容とベンチ結果は`SEARCH_PERFORMANCE_AUDIT.md`。

同期では、3-way text mergeがnetwork request直前にDB上のlocal revisionとsnapshot identity/ETagを再読込し、開始時snapshotとの差異を検出したらHTTP updateを送らないようにした。schema/identity不明または非text concurrent change（時刻、繰り返し、通知/ToDo等）を含むケースは予定全体を上書きせず保留する。synthetic SQLite/fake APIによる二つのregression testを追加。同期センターの手動field解決UI、全操作race/restore matrix、実API検証は未完了で、I-004全体を解決済みにしない。

検索はproduction pathをCoreの`CalendarEventSearchService`へ集約し、Appが同サービスを利用する。SQLiteでcalendar/date候補絞りと4 index、UI→Repository→recurrenceのcancel伝播を追加した。Allは保存範囲内の単発予定を含む一方、繰り返し展開は1900-01-01〜2100-01-01未満かつ50,000 occurrence上限。超過は結果に示す。synthetic SQLite 1k/10k/100kの同一production service計測は`SEARCH_PERFORMANCE_AUDIT.md`を参照。FTSは意味互換性未確認のため追加せず、全候補メモリ上Contains/sortとpaging未対応は残る。

最新検証: Linux Cloud Core suite **316 passed / 0 failed / 0 skipped**。Release solution cross-build **0 warning / 0 error**。合成benchmarkは最新版を`SEARCH_PERFORMANCE_AUDIT.md`に記録。Windows上のUI/通知/DPAPIと実Google API/OAuthは未検証。GitHub Actionsは起動していない。

Phase 3B/3Cおよび4A/4Bの状態は一部完了・継続中。検索のtest/data paging、Windows実行、複雑なrecurrence/タイムゾーン負荷、同期利用者向けconflict解決UI、広範囲failure matrixは次工程の課題。

## Phase 3B残課題修正・3C本番統合（2026-12-02）

開発ブランチ `renewal/develop`、開始SHA `fd37f4e9eee10cec1d7d50879344dcfd851d287c`。指示書 `renewal/instructions` SHA `b55af84c218f21c77375aa42ce2e18313af7f5ff` を参照のみで使用。A: schema v3へ非破壊`reason_code`を追加し、未送信取消とrestore reconciliationを構造化。旧英語診断から取消reasonを移行し、restore後も取消済みintentを不明送信扱いにしない。作成回復後のremote pullが同じlocal rowを使ってsnapshotを保存するようidentityを補正。Recurrence splitでは新series master、移動例外、旧masterの順で実行計画を並べる。例外を普通のCreateとして送らない。

C: clean Pullと通常の条件付きUpdateで、実Google Event JSON・ETag・account/calendar/local/remote identityをschema v2 snapshotとして保存。Pullのevent upsert＋snapshot、およびmerge時のlocal text/ETag/dirty state＋snapshot更新はSQLite transaction内。信頼済みschema v2、同一binding/calendar/event、baseline ETag一致、通常非ToDo/非繰返しで、日時/zone/終日/色等の非テキストfieldがbaseline/local/remote間で同一の場合に限り件名/場所/説明を3-way mergeし、現在remote objectの他fieldを保持したIf-Match更新を行う。設定のPreferLocal/PreferGoogleは真のテキスト競合に適用。Previewも同じeligibility/policy判定を利用。基準不明、ETag不一致、日時/recurrence/ToDo/削除等はこのmerge経路で自動解決しない。I-004全体は未完了。

通常のcreate/response-loss/DB失敗回復と今回のmerge/rollback/policy/preview/migrationを含むCloud suite **307 passed / 0 failed / 0 skipped**。Release solution cross-build **0 warning / 0 error**、`git diff --check`成功。CloudにWindowsDesktop runtimeがないためWPF/Windows実行、DPAPI、実Google API/OAuthは未検証。Phase 3Bは未完了: split操作全体の依存関係・再起動/undo/DST行列、結果不明operationの利用者向け最終解決、全create入口と要求競合行列が残る。Phase 3Cは通常予定の限定テキストmerge接続のみ。本番mergeは未対応fieldで有効化せず。

監査基準 `AUDIT_COVERAGE.csv`: 282件（30完了/91部分/161未調査）を維持。今回の変更/実読解deltaは `AUDIT_COVERAGE_DELTA.csv`。同期作成経路/merge回帰を追加調査し、検索コードは再開点のみ確認。
## Phase 3A-2 / 3B（d2953c10 / 実装継続中）

開発ブランチ`renewal/develop`、開始HEAD `a7ebc83e8ffe4aa852cb1954a5eb184d01c1d1ba`。指示SHA `d2953c1052e156ce0a594e2abaf7c80faca7287f`の3文書を参照のみで読み、開発ブランチへmergeしていない。

通常の予定編集で新規作成した予定と通常ToDoの保存は、event行と`PendingBinding` Create intentを同一SQLite transactionで保存する。同期engineはintentのIDをGoogle event IDとして送信し、private extended propertyにopaque markerを付ける。送信前にlocal revision・binding・remote ID・payloadをCASで確定し、InFlightを一度だけclaimする。Google応答のID/markerを照合し、local link/ETag/snapshot/Confirmed stateを同一transactionで確定する。schemaはv1→v2へ非破壊移行し、保存時のlocal calendar identityをremote target calendar identityと別に記録する。

同期センターに旧dirty予定の「新規として登録...」確認を追加。明示Yes後だけrevision/calendar条件付きtransactionでintentを作る。重複するlocal Google IDは同一calendar（primary alias含む）単位で検出し、イベント同期とtoken進行を保留する。送信結果不明なoperationを通常破棄や新IDで再送せず、安定ID+marker GET照合へ回す。intent付きイベントのUndo/hard-deleteは未送信なら同一transactionでintentと行を取り消し、送信開始済みまたは確定済みならdirty tombstoneを残す。

synthetic SQLite/fake APIで通常stable-ID create、remote作成後応答喪失→新engine recovery、local DB確定trigger失敗→復旧、legacy row CAS、duplicate local ID hold、hard-delete cancellation/tombstone、v1→v2 migrationを追加検証。Linux Core.Tests **282 passed / 0 failed / 0 skipped**。App/ViewModelテストを含むRelease cross-buildは **0 warning / 0 error**。WindowsDesktop runtimeがCloudにないためViewModel/UI testとWindows実画面は未実行。実Google API/OAuth/ユーザーDBは不使用。

未完了: CSV/FavGCalScheduler importやpaste等の全create入口はintent化しておらず、legacy/duplicate holdもあります。409 mismatch、result-unknown 404、cancel・concurrent claim、move/delete race、backup restoreでの古いReady/Pending operation、SDK adapterのPOST HTTP fake、全Cloud sync entryの行列テストは未完了。Google APIのstable ID uniquenessだけでexactly-onceを保証しない。I-002は部分実装のまま、3A-2/3Bは完了扱いにしない。I-004は未解決、I-007の固定OAuth token user key/immutable account subjectも残る。

# Phase 0G〜0J 状況

対象基準main `ec1ebc34f290ef42844c4c852f7da2057bd3255a`、開発ブランチ`renewal/develop`、開始HEAD `1dc6a5039d2413c5ba7c30a03f08cf99cb248cc2`。指示書 `renewal/instructions` SHA `566202b98999cdb7fdea8bac3212dcdeca96dda6`を参照し、mergeせず。

0Gの通知・起動終了/常駐監査、0Hのセキュリティ・依存関係監査、0Iの129 test source分類、0Jの暫定アーキテクチャ/実装案を文書化した。Phase 1AではApp project reference、Solution、Core/Core.Tests projectとCloud専用test commandを限定変更した。アプリ本体の機能、既存test source、schema、既存package、workflowは変更していない。NuGet復元・Windows cross-buildは成功、warning/errorなし。旧Windows test suiteはLinux未実行。NuGet CLI vulnerability reportはSDK 10.0.404でも内部例外。公式feedに取得時点の33 package unique ID/versionを照合しadvisory matchなしだったが、CLIの障害原因と脆弱性不存在は断定しない。

Phase 0Iの監査台帳は基準tree 282ファイル中30監査完了、90部分調査、162未調査。Phase 1B〜2Cで追加確認した対象を台帳へ反映した。全ファイル静的監査は未達のため0IおよびPhase 0は未完了。129 test sourceはA6/B84/C1/D37/E1に分類、CalendarWeekNumberTestsは本番実装呼出しを確認。全テスト詳細監査は未完了。Phase 1Aに限りCloudテスト基盤を並行実装する許可が指示書で与えられている。


## Phase 3A-1（前回報告時点: f1b8150b）

`renewal/instructions` の指定SHA `f1b8150b6404f1813c31a43d1359ece8e3a1f0f9`を参照し、開発ブランチ`renewal/develop`上で3A-1の単一DB・単一アカウントガードを実装中。CalendarList.get("primary")から同じ同期clientで取得した具体的primary IDを設定内bindingと比較し、未確認・不一致・再確認要求・照合不能では同期engineのイベント操作前に停止する。初回bindingは手動UIの明示Yes/No確認後に永続化し、binding確認だけでは旧dirty行の作成許可にならないことをUIで説明する。OAuthパス変更、token clear、restoreで再確認状態を要求する。

合成SQLite/SDK HTTP binding testsと既存sync fakeのprimary/binding fixtureを追加。3A-2の安全側部分として、Google IDがないdirty通常予定が1件でもあるcalendarはSync/Pull/Preview/metadata refresh/targeted retryのイベント操作を止め、sync tokenとローカル行を保持してdiagnostic/previewの「新規登録確認待ち」に表示する。通常/対象同期のこの保留動作を含むLinux Core.Tests **274 passed, 0 failed, 0 skipped**。Release solution cross-build **0 warning, 0 error**。

当時は3A-2未完了としていた。後続作業は上記「Phase 3A-2 / 3B」報告を参照。Windows runtime、WPF prompt、実Google API/OAuthは未実施。


|Phase|状態|
|---|---|
|0A|完了|
|0B|完了|
|0C〜0F|静的調査成果あり。実機/負荷/異常系検証は未完了|
|0G|静的監査成果あり。Windows/強制終了/故障注入未実施|
|0H|静的監査・公式advisory feed照合。vulnerability CLI報告未取得|
|0I|継続中。baseline 282中191完了/91部分/0未調査。current 358中265完了/93部分/0未調査|
|0J|暫定案。実コード監査の進捗に合わせて更新|
|1B|完了: .NET 10 TFM/SDK/CI/publish調整。PowerShell本体未実行|
|1C|完了: CalendarEventとpure helper依存closure抽出|
|1D|完了: recurrenceとCSV sanitizerのCore動作テスト拡張|
|2A|完了: SQLite Infrastructure分離・本番Repository/BackupのLinux動作テスト106件|
|2B|完了: Application同期engine分離・fake Google API/実SQLiteでLinux動作テスト247件|
|2C|完了: I-001条件付き削除・412保留、I-003既存IDの404再作成停止、I-006 instancesページング、I-008 Debug出力最小化。Linux 258件成功|
|3A|部分実装: primary binding、通常schedule/ToDo atomic intent、旧行の明示「新規として登録」、duplicate ID detection/hold。全create入口・backup/move lifecycle未達。|
|3B|部分実装: 本番engine stable-ID/private-marker Create、CAS、atomic success commit、response-loss/DB-failure fake recoveryを実装。受入れ行列とrestore/adapter HTTPを未完了。|
|3C|未着手: snapshot persistenceのみ。merge engineは未実装・未接続|

Phase 1A: 完了（週番号Coreテスト3件）。Phase 1B: 完了。App/Testsはnet10.0-windows10.0.17763.0、Core/Core.Testsはnet10.0。Linux Core.TestsはPhase 1Bで3件、Phase 1Cで39件、Phase 1Dで68件が全て成功。Release solution cross-build warning/error 0、FDD/SCD win-x64 publish合成出力確認。実Windows app実行、Actions、PowerShellスクリプト本体は未実行。Phase 1C/1D完了。68件中、recurrence regressionは29件。

詳細は `LIFECYCLE_REMINDER_AUDIT.md`, `SECURITY_DEPENDENCY_AUDIT.md`, `TEST_CLASSIFICATION.csv`, `TEST_AUDIT.md`, `RENEWAL_ARCHITECTURE.md`, `IMPLEMENTATION_PLAN.md`。今回の限定Phase 1Aを超えるコード変更には別途指示を要する。

---

## Phase 0C〜0F 履歴

対象: `renewal/develop`。監査開始HEAD `8005293ec0cde846551fb89da83c43996fed4f4e`、監査日2026-12-01。指示書 `renewal/instructions` SHA `03882dcd49d79e866bc6ef5f68adbfdb77246127`は読み取り専用で参照し、マージしていない。

0C DB/データ保護、0D日時/繰返し/ToDo、0E UI/UX静的監査・wireframe、0F検索/性能監査の文書成果を作成した。既存アプリ/テスト/schema/依存/UIは変更していない。全コードを監査完了扱いにしていない。対象282ファイルの進捗は`AUDIT_COVERAGE.csv`: 現在282対象中190未調査、92部分調査、0監査完了。段階調査後の件数をPhase 0I向けに引き継ぐ。対象テストはコードと一部assertionを確認したが、既知のLinux/Windows Desktop制約があるため実行していない。

主な確認事項: event/tag atomic writer、WALとUTC ticks migration、SQLite backup snapshotと復元前検証/rollback、CSV部分取込、DBにremote-ID一意制約なし、DST overlap既定offset、RFC recurrence bounded expansionと広範囲負荷、固定1900–2100検索範囲、検索結果generation guardとcancel不足、展開後の全件メモリfilter。検索用Microsoft.Data.Sqlite synthetic probeではSQLite 3.53.4/FTS5を確認したが、アプリ性能は測定していない。詳細は各監査文書と`ISSUE_REGISTER.csv`。

Phase判定: 0C〜0Fの**監査成果と設計提案は完了**。実機/UI/全テスト/性能/実データの検証と全対象ファイル監査は未完了。Phase 0G以降へは進まない。

|Phase|状態|成果|
|---|---|---|
|0A|完了|main整合・Cloud再現性|
|0B|完了|Google Calendar同期監査|
|0C|調査成果完了|`DATA_AUDIT.md`|
|0D|調査成果完了|`EVENT_TODO_AUDIT.md`|
|0E|静的調査成果完了|`UI_UX_AUDIT.md`, `UI_DESIGN_PROPOSAL.md`|
|0F|調査成果完了|`SEARCH_PERFORMANCE_AUDIT.md`|
|0G|未着手|通知/常駐/起動終了|
|0H|未着手|セキュリティ/依存関係|
|0I|未着手|テスト品質/残存ファイル|
|0J|未着手|結果統合/刷新方針|


## Phase 0B履歴

Phase 0Bの同期重点監査を実施。開始時のHEADは `a50c24bc19a2a86b27d05125bc9a18ca9ca3da73`、リモートmainは `ec1ebc34f290ef42844c4c852f7da2057bd3255a`、開発ブランチは `renewal/develop`。指示書 `fd5df6aa7c821f0398de8f7d5db2222b1b2a1bc5`は読み取り専用で参照し、マージしていない。同期サービス/API/Repository、ViewModel、診断/画面、既存mock testsを調査した。410回復時の全件再取得とclean cache整理、CASによる同期中編集保護、失敗/競合時token据え置き等を確認。削除If-Match不足、新規登録の応答喪失、通常予定404再登録、予定単位競合、Instances APIの未ページング、固定OAuthユーザーkey、診断PII、retry/client disposal契約の未確認を記録。高4件・中5件。既存test assertionは確認したが未実行。詳細`SYNC_AUDIT.md`。


## Phase 2A（2026-12-01）

指示書SHA `63aef50512a682d5c3cd300fa4664f334dab596a`、開始HEAD `b744817f37b38930ad0b1944c6302bc57044e048`。`FavGCalSchedulerClone.Infrastructure`（net10.0）へ本番CalendarRepository/atomic writers/BackupService/AppPathsをCompile Linkし、Coreにrepo interfaces/設定・tagモデルを配置。Appは互換namespace/APIのままCore/Infrastructureを参照する。明示DB pathはAppData/token directoriesを作らず、指定pathのOpenConnectionが親folderを作る。schema/SQL、DB format、package versionsは未変更。

Linux Release Core.Tests **106 passed, 0 failed, 0 skipped**。旧schema migration、UTC ticks/offset、repository maintenance、metadata resilience、atomic writer、preflight restore、synthetic backup round-tripを本番InfrastructureとSQLiteで実行。Release solution cross-build **0 warning/0 error**。TMPDIR/VSTest outputsをtest専用temp rootに隔離し、全Core.Testsをserial化。App/UI/DPAPI/実DBは使っていない。


## Phase 2B（2026-12-01）

`FavGCalSchedulerClone.Application` (`net10.0`)を追加し、既存の同期サービス実装を`GoogleCalendarSyncEngine`として同層へ移動した。App側は従来の`FavGCalSchedulerClone.App.Services.GoogleCalendarSyncService`名と2つの既存コンストラクターを持つ互換ファサードを保持し、OAuth/DPAPIのcompositionはAppに残した。SQLite repositoryはCoreの同期repository portを実装する。Google SDKクライアントはInfrastructureのadapterへ分離し、従来のApp nested client型も互換の薄い派生型で残す。

Linux `scripts/cloud-env.sh test`: **247 passed, 0 failed, 0 skipped**。実SQLiteに対する既存sync service testおよびrecurrence window、pull/push race、calendar move、concurrent edit classification、todo reminder cleanup、recurrence exception recoveryをCompile Linkで実行。ViewModelを使う7 test casesとGoogle Calendar identityのViewModel casesはWindows test suite側に保持しLinux suiteへ含めない。Google SDKの実HTTP adapterはfake HttpClientFactory/handlerでPUT URL、If-Match、gzip bodyを確認し、OAuth・外部通信は行っていない。Solution Release cross-build: 0 warning/0 error。

Phase 2Bは現状仕様のLinux回帰基盤の成立を確認。同期アルゴリズムは2C対象以外変更していない。I-001/003/006/008の対策は2C gate後に実施予定。I-002/I-004は未解決。


## Phase 2C（2026-12-01）

I-001: 通常予定と繰り返し例外の既存予定削除はETag必須の`If-Match`を付ける条件付きDeleteとし、missing ETag/非対応クライアント/412/404は失敗・競合診断としてローカルdirty tombstoneを保持する。remoteが明示的に`cancelled`の場合だけ既削除として同期済みにできる。既存条件付きUpdateもETag欠落・conditional client非対応時にunconditional fallbackしないよう変更。fake HTTPでGoogle SDKのDELETE method/path/If-Matchを実検証。

I-003: 既存Google IDを持つ通常予定のGet/Update 404は自動Insertせず失敗として保留。新規ローカル予定（Google IDなし）のInsertは維持。Get/Update/Deleteの404 testでは、既存ID・dirty状態・本文・syncTokenを保持し、Insertを発行しないことを確認。412は失敗に加え競合件数として計上。

I-006: `Events.Instances` adapterが全ページ取得し、同じquery filtersとpageTokenを維持する。繰返しtokenを検出して停止。fake SDK HTTPの2ページ・token loop tests、および実SQLiteとSDK adapterを使い2ページ目の対象例外IDを選び条件付きUpdateするsync testを追加。

I-008: Debug出力から予定タイトル/説明/場所/日時、Google event ID、calendar ID、個別local IDを削除。集計件数だけを残す。永続sync diagnosticsには利用者向けの予定概要等が残るため、診断の共有/保持に関する追加セキュリティ監査は継続。

Release solution cross-buildは0 warning/0 error、Linux Core.Testsは**258 passed, 0 failed, 0 skipped**。SQLite schema/SQL/migration、Google実API操作、OAuth/DPAPI仕様、UIは変更していない。I-002 (ambiguous Insert/outbox)とI-004 (field-level three-way merge)は重大課題として未解決。

## Phase 4C–5A–5B (指示SHA 81d645e4, 実装継続)

検索の全期間以外の繰り返し展開にも50,000候補budgetを導入し、RRULE/RDATE/EXRULE/EXDATEの作業量を制限。検索キャンセル状態と詳細検索中止操作を実装。WPF共通Theme.xamlを追加し、SystemColorsをDynamicResourceとして利用、標準Button/TextBox/ComboBox/DataGridスタイルとDataGrid recycling virtualizationを定義。メイン画面の右ペインは固定330 DIPから2*:0.85*の比率（250–380 DIP）へ変更し、Window背景をシステム色へ追従させる。同期センターではCreate intentの状態・安定ID・理由を未同期行へ追加し、結果不明系に説明tooltipを表示する。

本作業中であり、検索結果のdata paging、競合差分の利用者解決、Stable-ID再照合のread-only preview→明示承認→CAS導線、Windows上の操作確認は未完了。LinuxではWPF画面を表示できない。

## Phase 4C–5C closure work (指示SHA 276e6d8, 2026-12-02)

作業基準 `renewal/develop` 42b934bd7d5661d2d22f7020377d1902cc2000bc。詳細検索に200件ごとの前/次UIページ、ページ範囲/総数/選択数を追加。検索結果は全件取得後に表示ページだけ切り出すためDB pagingではない。一括操作の対象は現ページ選択のみ。イベント順は開始/件名/ID。

同期センターにOutcomeUnknown単一作成操作の安定ID再照合を追加。GET-only previewの後に利用者の明示承認を取り、再GETでbinding/operation/local revision/remote ID/marker/ETag/payloadを検証し、local revision CAS付きSQLite確定を行う。別ID POSTやremote deleteを行わない。対象合成テスト2件追加。

メインtoolbarはwrap/reflow化しright pane表示切替を追加。予定/ToDo editorの固定幅を緩和し、ScrollViewer内の比率幅、AutomationProperties、共通keyboard focus visualを追加。Release Windows cross-build 0 warning/error、Cloud Core suite 326/326 pass。Windows実画面、IME、DPI、高contrast、支援技術は未検証。

全監査基準282 filesは29完了/110部分調査/143未調査。今回15の未調査UI/ViewModel/Dialog sourceを実読し、同期/検索/UI変更の関連sourceとeditor test assertionも台帳反映。結果17件が未調査から部分調査へ移行。根拠・残観点はAUDIT_COVERAGE.csv/DELTAに記録。作業ファイル別根拠はAUDIT_COVERAGE_DELTA.csv。

未完了: DB data paging、検索UI/WPF実動作、Google API実通信、別account/restore/orphan/moved/remote raceの全同期復旧行列、editorのWindows操作受入、残143未調査を含む全体コード監査。次はこれらをCloudで可能な合成試験から継続し、Windows受入項目は未検証として引き継ぐ。

## Phase 8G–8H Cloud closure update (2026-12-02)

Start SHA `a4d49768eb91ec9ecebb53208604a498c38f9f5c`; branch `renewal/develop`; instruction SHA `4dff7133ae8b1c2addc827167643c8c6c28c684c` (read-only reference). `ReminderNotificationService`本番実装をApplicationへ移しIReminderRepositoryへ依存させ、既存SQLite repositoryを接続。Cloud Core.Testsに本番service+SQLite+fake notifierを使った重複抑止、JSON null fail-closed、InFlight保存失敗の動作試験を追加。`BackupRestoreRecoveryException`はrollback failuresと保全対象pathを表現し、各DB/WAL/SHMロールバックを独立試行、ViewModelはrollback失敗時にrestart-required/maintenance状態を維持。

検証: Release Windows cross-build 0 warning/0 error。Linux production Core.Tests 395 passed/0 failed/0 skipped。Windows-only test runtime/UIは未実施。NuGet vulnerable listはofficial `https://api.nuget.org/v3/index.json`を示した後`Sequence contains no matching element`で終了コード1、脆弱性の有無は不明。client_secret方式、パッケージ版、schema、GitHub Actionsは変更/起動なし。

最終Cloud配布確認: `/tmp`隔離環境に公式PowerShell 7.7.0をchecksum検証後展開し、現作業treeから作成した一時copyでFDD/SCD win-x64 `publish-release.ps1`を実行。FDDはmanifest 29 files/`SHA256SUMS` 30 records、SCDは483 files/484 recordsで全hash照合成功。publish出力は`/tmp`に留め、署名・公開・Windows起動はしていない。

監査: 過去Phase管理文書14件を歴史資料として精読し、current inventoryを358件（265完了/93部分/0未調査）へ更新。Current source/testに残る部分監査があるため全ファイル監査完了とはしない。Google実アカウント/client_secret/token/user DB、Windows実機、power-loss/ACL/disk-fullは未検証。

# Phase 8K–8L Cloud closure update (2026-12-02)

開発branch `renewal/develop`、作業開始SHA `0799859db38d200dd5fe5168bad16a19d42e2c2a`。指示書SHA `e1fe93da3834cac8c610e621a4fe157331e62e28`からCOMMON/8I–8J/8K–8Lを参照専用で読解。現行main/指示branchへのmergeなし。

## 完了した具体slice

- **CSV import (I-019)**: production `CalendarCsvService`をCoreへ配置し、Linuxから同一実装を直接テスト可能にした。単一bounded file streamで10 MiB、25,000 data rows、64 KiB/field、32 columnsを制限し、引用改行/escaped quote、malformed quote拒否、重複header検出、安全な行エラーを実装。UIで読込preview・行数/エラー件数を出し、エラー行を除いて継続するときも明示確定を要求する。キャンセルは保存なし。確定は読み直しではなく同じ解析snapshotを一度だけ消費し、新規Google予定intentも同一SQLite transactionに保存。既存event ID/孤立create intent/重複IDは拒否。Formula-safe exportは維持。合成Core tests 7件。
- **Search page (I-009)**: `SearchEventsPageAsync`で重複したCOUNT scanを除き、fingerprint走査中の件数集計に統合。同じread transaction、filter/order/page/cancel/snapshot契約を保持。synthetic SQLite 1k/10k/100kでID/order parityを確認。100k first-page median 160.47→152.05ms、managed allocation 52.43→32.62MB。次ページは151.88→156.19msとわずかに遅く、割当量は同程度減少。1kでも時間回帰があるため、全規模で高速化したとは扱わない。全体行fingerprint、recurrence fallback、QuickSearch、Windows UIは未完。
- **Notifications (I-024)**: 本番Application service + SQLiteに対し、明示retry/snoozeの遷移（snooze中は送らず、期限後に送る）とStop中のblockするnotifier drainを追加試験。既存再起動/保存障害時のfail-closed試験を含めCore suite全411件成功。snoozeのDB保存失敗注入はfixtureが意図したfailureをtriggerせず、テストを除去したため未確認。Windows notification host、restore同時実行も未確認。exactly-onceは主張しない。
- `README.md`に復元journalが残った場合の保全手順と、CSV preview/確認の挙動を追記。認証方式・NuGet・TFM/schemaは変えていない。

## 監査とゲート

現行manifestは**360 paths: 309 監査完了 / 51 部分調査 / 0 未調査**。基準282件は歴史値として保持する。開始時の69 partialから、MainViewModel.ImportExport、CalendarEventSearchServiceTests、GoogleEventMapper、RecurrenceExpansionService、RecurrenceExpansionServiceTests、CalendarRepositoryAtomicWriter、RepositoryAtomicityCoreTests、BulkEventOperationRegressionTests、SyncConcurrentEditClassificationRegressionTests、SyncEditRaceRegressionTestsおよび管理文書8件の読解で合計18 pathを監査完了へ移行。Core CSV parser/testは新規pathとして完了状態で追加し、旧App parser pathはCoreへ移動した。基準との差分: 同名281 path（基準完了192→完了192、基準部分89のうち42→部分/46→完了、基準完了1→部分）、current追加79 path（完了71/部分8）。合計current 309完了/51部分。大規模App/同期/repository/UI群、残Windows.Tests、歴史文書の部分調査が残るため、Phase 8K–8Lおよび全静的監査は**未完了**。変更したMainWindow code-behind、repository/reminder service等は差分を確認したがファイル全体を読み切っていないものはpartialのまま。I-034のtemp DB cleanupはSyncEditRaceでLinux実行確認、Bulk ViewModel fixtureはcross-buildのみ。

- `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test`: **411 passed / 0 failed / 0 skipped**。
- `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh build`: Release Windows-targeted solution succeeded, 0 warnings / 0 errors. Fresh isolated FDD and SCD Windows x64 publish both succeeded from current source; FDD manifest 29 files/30 checksum entries, SCD 483/484. `sha256sum -c SHA256SUMS.txt` passed all 30 and all 484 entries. Packages stayed under `/tmp`; publish script and WPF executable were not run on Windows.
- Release notes: official .NET 10.0.15 release (2026-11-10) states security and non-security fixes; latest 10.0 SDK 10.0.404. Release page includes .NET/ASP.NET Core/Visual Studio CVEs, but package/runtime-by-runtime applicability to this WPF app has not been classified. FDD Windows Desktop runtime 10.0.15 remains external; SCD-bundled runtime/native inventory requires generated-manifest verification. Feed-level NuGet point-in-time result from 8I (7 projects/121 rows/32 package versions, no matching ranges at retrieval) reused; dependency versions unchanged. Vulnerability CLI internal exception remains unresolved.
- 未実施: fresh-process restore marker fault matrix; snooze persistence fault case (injection did not reproduce and was removed); Windows WPF file picker/notification/DPAPI/DPI/accessibility/tray and IPC; real Google/OAuth/user data; Actions. Windows-targeted build is compilation, not execution.

# Phase 9C A — Google API HTTP failure/retry contract (2026-12-03)

A slice independently verified and committed. `GoogleCalendarClientAdapterTests` now applies every `CreateHttpClientArgs.Initializers` entry rather than constructing an unauthenticated `ConfigurableMessageHandler` that bypassed the SDK service retry configuration. With Google.Apis.Core 1.74.0 and Calendar v3 1.74.0.4073, the real SDK pipeline retried a synthetic 503 once in a two-response case and capped a persistent 503 at three total requests. The retry reused the exact POST body including the same stable ID and operation marker. The verified default handler did not retry 429, 403, 500, a transport timeout, or explicit cancellation. The Core XML documents the default 503 exponential-backoff policy and `NumTries=3`.

`GoogleSyncFailureClassifier` maps 401, permanent 403, rate/quota 403 reasons, 429, 5xx/transport errors, 404, 409, 410, 412 and cancellation to fixed Japanese guidance. Writes with uncertain results are held for inspection; a create is directed to stable-ID reconciliation. Sync failure diagnostics no longer persist raw Google response or exception messages in the changed engine paths. The SDK does not retain `Retry-After` on `GoogleApiException`; tests attach a synthetic header and confirm no retry timing is exposed, so the UI advises waiting without inventing an interval. A SQLite-backed engine preview test confirms a 429 leaves local row and sync token unchanged and performs no write.

Verification: targeted Core tests **34 passed**; no real Calendar/OAuth/user DB. Existing `client_secret` authorization code and SDK versions unchanged. Affected existing files and both new files are recorded as statically reviewed in `AUDIT_COVERAGE_CURRENT.csv`; total tracked-file reconciliation is deferred to the final Phase gate after B/C slices.

# Phase 9C B — sync and restore fault matrix (2026-12-03)

Expanded existing Core-linked sync/backup tests rather than reimplementing already-covered stable-create recovery. Fake Calendar API now supports a deterministic POST barrier and per-event conditional-update failure. Added coverage for editing a create while POST is in flight (latest local revision remains dirty and the stable create is not repeated), moving that event to another calendar during POST (the wrong-calendar mapping is refused; the intent remains OutcomeUnknown and retry does not POST again), deleting during POST (the tombstone survives create confirmation and is then sent with conditional DELETE), and cancellation before the fake server commits (OutcomeUnknown, no blind POST on retry). Recurrence split now injects failure after future master creation and exception move but before shortening the source; a new engine retries only the source update, with no duplicate future master or exception. Backup restore now covers both Ready and InFlight create intents; both require remote reconciliation after restore and invalidate the prior sync baseline.

Verification: targeted Linux Core.Tests **7 passed**. No live Google/OAuth/user DB. Calendar-move fault remains intentionally held: resolving a moved local event against the original bound calendar is not automatic, but duplicate POST is prevented. Full Core suite and cross-build remain final-gate work.

# Phase 9C C — distribution license and notice gate (2026-12-03)

`publish-release.ps1` now copies each restored NuGet package's license and notice source files into ID/version-specific folders and records every relative path and SHA-256 in `release-manifest.json`. When an SPDX-expression package has no license document in its package root, the script includes the referenced official SPDX text. The scripts fail before replacing the previous output when package license metadata or required text is absent, unsafe, or incomplete. The .NET runtime packs are resolved from the exact RID restore's `project.assets.json` `downloadDependencies` and the actual published runtimeconfig. FDD records .NET/Windows Desktop external runtime requirements but bundles no runtime-pack license files. SCD records/bundles .NET Core runtime, Windows Desktop runtime, and win-x64 apphost pack documents by ID/version. The release build is serialized with `-m:1` after an environmental MSBuild worker exit during one SCD run.

Current source evidence: RID `win-x64`, runtime packs `.NETCore.App.Runtime`, `WindowsDesktop.App.Runtime`, and `.NETCore.App.Host`, all version **10.0.15**. The exact restored packs include LICENSE and/or THIRD-PARTY-NOTICES (Core runtime: both; Windows Desktop runtime: LICENSE only; apphost: both). NuGet package inventory: 18/18 license metadata resolved; 22 source documents across package-specific paths. SPDX `MIT.txt` and `Apache-2.0.txt` are unmodified from SPDX License List commit `cc4fe1ac462bd3ad3c81a07234baf7d9541ee871`, with hashes in `docs/third-party-licenses/README.md`.

Verification using isolated copies and verified PowerShell 7.7.0, never the tracked `publish/` directory: FDD completed (**51 manifest payload files, 18/18 packages, 22 license documents, 2 external runtime requirements, 52 checksum rows, 0 mismatches**); SCD completed (**510 manifest payload files, 18/18 packages, 22 package docs, 3 exact runtime packs/5 runtime docs, 511 checksum rows, 0 mismatches**). Application LICENSE is not declared; the manifest marks `not-declared` and warns that the rights holder must confirm distribution terms. A missing-SPDX-source injection caused release collection to fail and kept a sentinel in the prior output. No application execution, signing, public release, or legal determination was performed. One SCD run failed with MSB4166 worker exit; single-node retry passed.

SPDX synthetic tests: package-root traversal rejection, missing/invalid package cases, license source containment, expression-document fallback, same-basename isolation, and path/hash output all passed. No NuGet package or application target framework was updated.

# Phase 9C D — persistent partial-calendar notice (2026-12-03)

The deliberate 10,000-work display cap still falls back to the recurring master, preserving data and avoiding unbounded expansion. Previously its partial-result warning only occupied the transient `Status` field and could disappear after sync/export/other commands. A separate `CalendarDisplayWarningText` now follows the latest successful calendar snapshot, remains visible in the StatusBar while recurrence instances are omitted, exposes a tooltip/AutomationProperties.HelpText, and clears when a complete snapshot is loaded. A stale navigation generation cannot update or clear it after an awaited refresh. Search behavior/budget and recurrence results were not changed. Linux Core behavior test covers truncated → repeated-truncated → complete transitions; Release Windows cross-build verifies XAML binding compilation. Actual WPF layout, live UIA, DPI, and simultaneous status message presentation remain Windows acceptance work.

## Phase 9G remediation checkpoint (2026-12-04)

Applied validated slices for R-001–004 and R-008. See [FINAL_REVIEW_REMEDIATION.md](FINAL_REVIEW_REMEDIATION.md) for per-ID evidence, unresolved R-005–007/R-009–015, model/tool constraints and handoff gate. Core tests 471/471; Windows Release cross-build 0 warnings/errors; PowerShell 7.5.4 fixture and FDD/SCD publish/hash verification succeeded. Full Phase 9F independent review, Windows acceptance and several fault/performance validations remain incomplete; this is not an overall handoff approval.


## Phase 9H correctness and test reliability (2026-12-05)

Phase 9H対象開始SHA `a51d653d17bcec618472b6b1ad2e796f367fa6a1`。H-01〜H-06とcase-only license fixtureを個別コミット済み。詳細な原因・修正・コマンド・制約は[PHASE_9H_RESULTS.md](PHASE_9H_RESULTS.md)。Core suite **479/479**、Windows-target Release cross-build 0 warning/error、H-05 Debug/Release各5/5、PowerShell license fixture pass。Windows runtime/UIは未実施。Phase 9F independent review未完了と指示書に列挙された別R残件は未完のまま。現行コード全体の再監査完了とは扱わず、今回の変更箇所/影響範囲を確認した。
