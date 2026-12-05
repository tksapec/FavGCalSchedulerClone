# Phase 9L — 独立レビュー・修正・Cloud判定

- 指示書: `renewal/instructions` @ `8195123a3c0c995a02411753589ebef83406bf4a`（参照のみ）
- 開始対象: `renewal/develop` @ `0d9c647086ada74c18434be49cedd765913ec328`
- 実施日: 2026-12-05（Asia/Tokyo）
- Google/OAuth実接続、実ユーザーDB、GitHub Actions、公開配布は未使用。

## 判定

Phase 9LではCloudで可能な修正、レビュー、テスト、資料更新を進めた。ただし、**独立レビューは409件完了、部分調査0件、未確認0件、明示除外2件**。Cloud作業は完了。ローカル移行は行わず、ChatGPT最終レビューとユーザー承認を待つ。静的監査台帳と独立レビュー台帳を混同しない。

基準K1は403パス（全文56、部分31、未確認316）。Phase 9L再開時のcoverageは411パス（base HEAD 405 tracked + 6 Phase 9L additions）で、完了299・部分38・未確認73・理由付き除外1。今回、部分38はすべて閉じ、未確認73から72件を完了へ、1件を自己参照除外へ移行。最終は**409完了**、**部分0**、**未確認0**、**明示除外2**。6つのPhase 9L追加パスは今回の変更セットに含め、コミット後のinventoryで追跡する。K1開始時と現行分母の差8件は後続ファイル追加による。全文reviewは動作実機検証を意味しない。

独立レビュー証跡は [`INDEPENDENT_REVIEW_COVERAGE.csv`](INDEPENDENT_REVIEW_COVERAGE.csv)、静的監査は [`AUDIT_COVERAGE_CURRENT.csv`](AUDIT_COVERAGE_CURRENT.csv)、問題状況は [`ISSUE_REGISTER.csv`](ISSUE_REGISTER.csv) を参照。新規結果資料は自己参照を避けるため独立レビュー台帳で理由付き除外とし、対象分母から隠していない。

## L1 — エラー文面と診断プライバシー

- UI、ViewModel status、debug/診断の例外経路を独立reviewerが呼出元から確認。未知例外本文/inner exceptionを画面へ出さず、固定文面に置換した。Googleの既知失敗分類、account-binding拒否、キャンセル、write outcome unknown、復元マーカー/復元中断、操作後refresh失敗、移行元変更の安全案内を維持する。
- 旧版がSQLite設定へ保存した `sync:last-result` / `sync:history` / `sync:last-failures` の自由文は、診断読込時に安全な固定要約へ変換する。失敗理由・例外本文・Google error text・予定名は表示用に置換し、既知failure category、HTTP status (100–599)、結果数・時刻などを保持。読み込み時のDB一括削除や履歴破棄は行わない。`ReminderMetadataRefresh` / `TodoReminderCleanup` も安全な定型案内に対応。
- Import source-changed warningはPullの完全成功を断定せず、部分失敗があり得ること、取得済み変更がlocal DBに反映済みの可能性、local import停止と再解析を案内する。
- 同期センターのローカルdirty/discard操作がcommit後のcalendar refreshで失敗する際のMedium findingを修正。専用の結果不確定文面を追加し、例外後に診断snapshotをbest-effort再読込してstale rowsを減らす。
- CSV import analysis / OAuth JSON local settings / local token deletionのoperation分類を明示。Google API操作はGoogleRead分類。
- 合成secret断片を formatter と synthetic SQLite の本番 `LoadDiagnosticsAsync` へ渡して検証。WPF UI表示/DispatcherはLinuxで未実施。

## L2 — 独立レビューの進捗と制約

- 既存reviewerのみを再利用し、追加agentは生成しなかった。レビュー依頼はユーザー指定のGPT-6 Luna Low制限内としたが、実際のモデル/推論強度は実行環境から独立検証できない。Superpowers `requesting-code-review` / `receiving-code-review` 手順を適用。独立reviewerは変更しておらず、担当作業と自己レビューを区別した。
- 追加full read: 配布・環境スクリプト6、祝日CSV1、管理文書10、再帰/復元/CSV/DB/通知等のコードとテストを複数batch。パス/blob SHA/証拠はcoverage CSVに記録。祝日CSVは形式・重複・順序・範囲を検査したが、公式原典との全件照合は未実施。
- 確認された追加事項: READMEの繰り返し予定対応範囲にある旧説明と既存seriesの限定編集/split実装・受入手順の矛盾を修正。`schedule.ini` path集合候補は、confirmed importがimmutableな解析済みイベントsnapshotを使うため、確認後の並べ替えによる取込結果差は再現されていない。新規analysis時の複数ファイル重複優先順位は未確定で候補として残す。SyncOperationGateのbarrier testはgate保持中に追加したdirty itemが解除後の実同期選択に含まれることをassertするよう更新し、独立review済み。
- **全対象pathを独立review台帳に記録した。** 追加のfull/current-diffレビューにより、409件は完了、部分0件、未確認0件。`INDEPENDENT_REVIEW_COVERAGE.csv`と`PHASE_9L_RESULTS.md`自身は、自己判定を避けるため根拠付き明示除外。独立レビュー台帳・静的監査台帳とも411パスで現在の作業対象inventoryと一致する。

## L3 — 指摘事項の収束

- I-043: 未知例外表示に加え、保存済みlegacy sync diagnosticをread境界でsanitize。既知categoryとactionable guidanceを保護。
- I-046: Pullがcalendar単位に失敗しても正常returnし得るため、source-change文面を「照合処理を実行、全て正常とは限らない」に修正。
- I-047: importer/restoreテストの `ThrowsAnyAsync<Exception>` を実コード経路に一致する `FileNotFoundException` / `InvalidDataException` へ狭化。データ未変更assertionは維持。Windows test runtimeは未実行。
- I-048: sync center local mutation後のrefresh throwで「変更保持」と誤案内し、古い行を表示する経路へ不確定文面とbest-effort diagnostic reloadを追加。
- I-049: import分析、local settings、token削除の分類を修正。OAuth path設定とremote APIを含む混合handlerはstage-aware分類を追加。
- I-050: READMEの繰り返し編集機能の記述矛盾を修正。
- 独立test reviewerのI-051: privacy testがsentinel全体だけを検査するギャップを修正し、token/client_secret/title/body/email/path個別断片とlegacy `FailureReason` を検査。
- I-044は現行immutable snapshotの確認後に操作順だけを変えても差異が生じず、未再現候補。I-045はbarrier regression testを追加し独立review・クロスビルド済み。I-056 compile blocker、I-057 fixture cleanup、I-058 完了済み同期結果の保護、I-059 復元通知ledger厳密検証を修正・レビュー。I-052 bootstrap installer hash pinningは低優先改善として残る。

## L4 — Cloud最終品質

最終検証ログ:

- SDK: .NET `10.0.404`、Linux Cloud。通常PATHには入らず `/workspace/.dotnet/dotnet` と `DOTNET_ROOT` を指定。
- Test classification inventory: 170 unique test source files (A45/B83/C2/D38/E2), 1,071 `[Fact]/[Theory]` attributes and 4,637 `Assert.` text matches; no blank count cells.
- Core Release full suite: **544 passed, 0 failed, 0 skipped**; command `DOTNET_ROOT=/workspace/.dotnet /workspace/.dotnet/dotnet test FavGCalSchedulerClone.Core.Tests/FavGCalSchedulerClone.Core.Tests.csproj -c Release --no-restore` (exit 0, Linux, .NET SDK 10.0.404).
- Release Windows-target solution build: `DOTNET_ROOT=/workspace/.dotnet /workspace/.dotnet/dotnet build FavGCalSchedulerClone.sln -c Release -p:EnableWindowsTargeting=true --no-restore` 成功、0 warnings / 0 errors。Windows runtime/WPFは未実施。
- 依存変更はないため、直近の公式feed照合（SDK 10.0.404 / NuGet.org / 6 solution projects / 該当advisoryなし、point-in-time）を引継いだ。既存 `publish-release.ps1` を隔離コピーでFDD/SCD双方実行、`Test-ReleaseLicenseMetadata.ps1` synthetic fixtures pass。FDD: 65 payload / 66 checksums / 18 NuGet packages / UNKNOWN 0 / 34 package license documents / apphost license+notice 2 files / external .NET Core + Windows Desktop runtime 10.0.0。SCD: 522 payload / 523 checksums / 18 NuGet packages / UNKNOWN 0 / 34 package license documents / runtime/apphost pack licenses+notices 5 files / bundled runtime packs 10.0.15。すべてのmanifest/hash/path実ファイルが一致し、secret/token/user DB名の混入0。Manifest SHA-256: FDD `84beed596cc80e6fc26db62c081e448bb7072c666dbdce1ca5e45ee85e29a40a`, SCD `4b3d179fd4a2700bf46ea78fb6a52b78fd20fbaf12f5167d6288c10ca7c1bed8`; checksum manifests: FDD `46b143b6fe605543557f032d232966042896fd46bffdccd46f19c148b5273abc`, SCD `17ec4d80d5f07643f32f0dd9cea129ae5b6e7a11c13532dd11725789956fa5df`. Artifacts are temporary/unpublished at `/tmp/phase9l-release-output.Tm4nQE`. Application license remains not declared; no license choice was invented and no public distribution is authorized.
- Windows-targeted BackupService regression test はsolution cross-buildでcompile済み。個別test起動は試みたがLinux hostに `Microsoft.WindowsDesktop.App` 10.0.0がないためTestHostがabortし、passに数えていない。

## 未実施・残存リスク・再開位置

- Windows実機のWPF/notification/tray/DPAPI/ACL/IPC/UIA/PowerShell実行と画面故障注入はCloud未実施。Windows acceptance手順は `WINDOWS_ACCEPTANCE.md` を参照。
- 実Google Calendar/OAuth、real user DB、実通知は使わない。GitHub Actionsは起動していない。FDD/SCD成果物は隔離tempへ生成・検証したが、public release/signing/リポジトリpublishは行っていない。
- 依存advisoryは9Kでのpoint-in-time feed結果を引継ぎ、新規依存変更なし。将来のadvisory不在を保証しない。
- 再開位置: Cloud必須項目は完了。残るWindows runtime受入は `WINDOWS_ACCEPTANCE.md` の合成profile手順で行う。I-044は現行immutable import snapshotで再現しない候補、I-052は低優先のinstaller integrity pinning改善候補として管理。
- Final status: Cloud必須コード/テスト/配布作業は完了。独立レビューは409件完了・部分0・未確認0（自己参照除外2）。I-044（再現しない候補）とI-052（低優先改善）は未解決候補として記録。ローカルCodexへ移行せずChatGPT最終レビューとユーザー承認を待つ。
