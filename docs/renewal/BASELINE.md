# Phase 8I current baseline refresh (2026-12-02)

対象branch `renewal/develop`、開始 `257c221741cb5954ca0d909fe9856e0e306b92cd`。SDK: `.NET SDK 10.0.404`を`DOTNET_ROOT=/home/agent/.dotnet`で使用。`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test`: **402 passed / 0 failed / 0 skipped**。Release solution cross-buildは**0 warnings / 0 errors**。本回は依存/TFM変更なし。Windows target testsはcompileのみで実行していない。

現行inventoryは359 paths、290 complete / 69 partial / 0 untouched。基準282は193 complete / 89 partial / 0 untouched。NuGet direct official feed matchは7 project assets / 121 project-package-target rows / 32 unique package ID-versionで0 match（feed/date/limitationsは`SECURITY_DEPENDENCY_AUDIT.md`）。本回変更を含むFDD/SCD win-x64 publish scriptをisolated temp checkoutで再実行。FDD 29 manifest payload/30 checksum records、SCD 483 payload/484 checksum recordsを全件SHA256照合。過去baselineは履歴として維持し、この節を現在値として扱う。

# ベースライン（Phase 0A、2026-12-01）

## Phase 0I/1A closure update（2026-12-01）

監査台帳は基準282件中12完了/93部分/177未調査。限定Core.Tests基盤で`./scripts/cloud-env.sh core-test`をSDK 10.0.404から実行し、production `FavGCalSchedulerClone.Core` net9.0 assemblyに対する既存週番号テスト3件が成功、失敗0、skip0。最初の実行ではVSTest artifacts環境変数の警告が出たため、再現scriptで一時artifact directoryを設定し再実行、警告なしで3/3成功。

.NET 9 SDK 9.0.318を明示選択し、更新後SolutionのrestoreとWindows cross-buildも成功。warning 0/error 0。新しいnet10 Core.Testsは既存workflowを壊さないためSolution外の専用test commandで実行する。旧WPFテストsuite、Windows実機/UI、通知、DPAPI、実Calendarは未実行。

## Phase 0G〜0J再確認（2026-12-01）

基準tree管理対象282件。監査coverageは0完了/92部分/190未調査。テストsourceは129個別分類、A6/B84/C1/D37/E1、Fact/Theory属性800、Assert呼出文字列3042（実行test case数ではない）。Linux Windows Desktop runtime欠落によりtests未実行。SDK10.0.404 restore/build成功、warning/errorなし。Vulnerability CLIは内部例外、NuGet公式feedの33 unique ID/version照合は当日advisory matchなし（脆弱性不存在を意味しない）。詳細は`SECURITY_DEPENDENCY_AUDIT.md`。

対象: `renewal/develop` / `ec1ebc34f290ef42844c4c852f7da2057bd3255a`。Debian 13.6 x64、SDK 9.0.318（/workspace/.dotnet）および追加SDK 10.0.101（/home/agent/.dotnet）。詳細はCLOUD_ENVIRONMENT.md。

|コマンド|終了|結果|
|---|---:|---|
|`git ls-remote origin refs/heads/main`|0|ec1ebc34f290ef42844c4c852f7da2057bd3255a|
|`git fetch --no-tags origin renewal/instructions`|0|指示書SHAをFETCH_HEADへ取得。ブランチはマージせず|
|`/workspace/.dotnet/dotnet restore FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true --verbosity minimal`|0|mainで両プロジェクト復元|
|`/home/agent/.dotnet/dotnet restore FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true --verbosity minimal`|0|SDK 10で両プロジェクト復元、TFMは変更なし|
|`/home/agent/.dotnet/dotnet build FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true --no-restore --verbosity minimal`|0|Windows向けクロスビルド成功、警告0、エラー0、14.25秒|
|`/home/agent/.dotnet/dotnet test FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true --no-restore --no-build --verbosity minimal`|1|.NET 9.0 runtime不足でテストホスト起動失敗。前回のWindows Desktop不足も既知。テスト実行数0|
|`dotnet list FavGCalSchedulerClone.sln package --vulnerable --include-transitive`|1|NuGet source表示後 `Sequence contains no matching element`|
|同調査をSDK10、--no-restore、verbose、NuGetAudit=all復元後に再実施|1|同一例外。project.assets.jsonにrestore errorなし、監査feedはNuGet.org。脆弱性結果なし|
|NuGet脆弱性probe: classlib + Newtonsoft.Json 13.0.4|0|同じsourceで「no vulnerable packages」正常表示。NuGet通信/監査feed一般は動作。旧SDKのsolution集計/Windows-targetingとのCLI相互作用が候補だが原因未確定|

Phase 0Aの当時記載値は293ファイル（現時点で集計元未確認。差分は後節参照）、C#/XAML 48,647行、テストC# 22,737行、テストファイル128件。`wc -l` は末尾改行の扱いを含む行数。旧リビジョン測定48,549行との差はmain差分と数え方/対象確認が必要。ベースラインにビルド出力はtrackedでない。

テストはLinux上で起動していない。性能評価なし。Windows UI・DPAPI・通知の実動作は未検証。脆弱性有無は判定できない。


## Phase 0C〜0F対象・管理対象件数の照合

2026-12-01時点の`git ls-files`は297 path。Phase 0A/ChatGPT参照資料の監査対象blobと`AUDIT_COVERAGE.csv`は282 pathで一致する。差分15 pathは`docs/renewal/`内の管理文書13件と環境スクリプト2件（`scripts/bootstrap-cloud.sh`, `scripts/cloud-env.sh`）であり、コード監査対象manifestには含めない。Phase 0A記載の「管理対象293」はこの現在の297/282集計と一致せず、当時の集計元が保存されていないため差の理由は未確定。過去の値を推測で置換せず、現時点で再現できるgit/manifest値を優先する。

0C〜0Fで確認したprovider synthetic probeは`.NET SDK 10.0.101`, runtime 10.0.1, `Microsoft.Data.Sqlite 10.0.8`, `SQLitePCLRaw.bundle_e_sqlite3 3.0.5`, SQLite 3.53.4。FTS5利用可。検索比較の6回合計(ms)は1k rows: LIKE 1.24 / FTS5 0.20、10k: 11.61 / 0.31、100k: 64.27 / 0.47。EXPLAINはLIKEがSCAN。測定対象は一時console appの単純synthetic SQLで、warmup/median/memory/index-build/write costなし。アプリ性能ベースラインではない。既存テストは再実行していない。

## Phase 0G〜0Jベースライン（2026-12-01）

基準mainは引き続き`ec1ebc34f290ef42844c4c852f7da2057bd3255a`。開発ブランチ`renewal/develop`の開始HEADは`1dc6a5039d2413c5ba7c30a03f08cf99cb248cc2`。ソースコード差分はなく、Phase 0管理文書/Cloud環境スクリプトがmainに追加されている。

|コマンド|終了|結果|
|---|---:|---|
|`/home/agent/.dotnet/dotnet restore FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true -p:NuGetAudit=true -p:NuGetAuditMode=all --force --verbosity minimal` (SDK 10.0.404)|0|App/Tests復元成功。警告なし。NuGet sourceはnuget.org。TFM/package referenceは変更なし|
|`/home/agent/.dotnet/dotnet build FavGCalSchedulerClone.sln -p:EnableWindowsTargeting=true --no-restore --verbosity minimal`|0|Windows向けcross-build成功。0 warnings、0 errors、17.96秒|
|`dotnet list ... package --vulnerable --include-transitive --no-restore` (SDK 10.0.101/10.0.404、app/test project)|1|各projectで`Sequence contains no matching element`。旧式・新式package listとvulnerableなしlistでも再現。CLI結果を取得できない|
|NuGet vulnerability feed + `project.assets.json`照合|0|当日更新feedのbase/updateを取得し、復元済み52 project/package行（33 unique ID/version）を範囲照合。該当範囲なし。直接/推移依存・license metadataは`DEPENDENCY_INVENTORY.csv`。フィード照合はCLI audit reportの完全な代替ではない|
|`dotnet test`|未実行|現行test projectが`net9.0-windows10.0.17763.0`でApp/WPFを参照し、Windows Desktop runtimeなし。前回と同じWindows依存のため再実行していない。テスト数0として扱う|

SDK 10.0.404の追加は公式dotnet-install scriptから行い、SDK 9.0.318/10.0.101と共存。SDK 10.0.404と10.0.15 runtimeは公式ダウンロードページの2026-12-01時点情報を参照。現在の最新SDKとruntime patchを今後も更新確認する。


## Phase 1B 最新開発ブランチベースライン

対象開始HEAD `a5addffba36463a3b070f3e3314e092575a95c9a`、SDK 10.0.404。TFM変更後の状態で、`./scripts/cloud-env.sh restore`成功、Release solution cross-build成功（警告0/エラー0）、`./scripts/cloud-env.sh test`でLinux Core.Tests 3 passed/0 failed/0 skipped。Windows-only suiteはLinuxのWindows Desktop runtimeがないため未実行。

FDDおよびSCDのwin-x64 `dotnet publish`は隔離された一時`--artifacts-path`で成功し、実行ファイル、Core assembly、`e_sqlite3.dll`を確認。これは`publish-release.ps1`の実行ではない（PowerShell不在）。Vulnerability CLIは従来と同じ`Sequence contains no matching element`で一覧取得不能。脆弱性なしとは判定しない。NuGet監査feedの以前の照合値は基準main上の記録であり、この新TFMの依存集合に対するCLI結果ではない。


## Phase 2A baseline（最新Cloud実行）

基準開始HEAD `b744817f37b38930ad0b1944c6302bc57044e048`、SDK 10.0.404。NuGet restore成功、Release solution cross-build成功（warning 0/error 0）、Linux `scripts/cloud-env.sh test` 106 passed/0 failed/0 skipped。既存Core 68 testsにSQLite/repository/backup系既存テストをCompile Linkし、本番Infrastructureを使用。temp directoryで完全隔離。

Vulnerability CLIの既知internal exceptionは再実行せず、2Aでは脆弱性なしと扱わない。Windows runtime/tests/Actionsは未実行。


## Phase 2B baseline

Application同期engine/Infrastructure Google SDK client adapter分離後、Release solution cross-build 0 warning/0 error。Linux Core.Tests 247 passed/0 failed/0 skipped。外部Google API/OAuthなし。従来sync service + SQLite regression testsは現行仕様を記録するもので、2C対象の欠陥を修正済みとする結果ではない。


## Phase 2C current baseline

Release Solution cross-build: 0 warning/0 error。Linux Core.Tests: 258 passed/0 failed/0 skipped。2C合成testはGoogle SDKをfake HTTPへ接続し、実API通信なし。既存Windows test assemblyはcross-buildでコンパイルされるが、Windowsでの実行は未実施。


## Phase 3A current verification

開始HEAD `d7447ebd463d47e6d1d006aa47c399f8a3614482`。Cloud `scripts/cloud-env.sh test`: 265 passed/0 failed/0 skipped。Release solution cross-build 0 warning/0 error。追加7 SQLite testsを含み、既存suite 258件維持。NuGet dependency/version変更なし。Windows runtime/UI test、GitHub Actions、Google OAuth/APIは実行なし。


## Phase 8G Cloud verification (2026-12-02)

Target start SHA `a4d49768eb91ec9ecebb53208604a498c38f9f5c`; SDK selected through `global.json` is .NET 10.0.404. Application/Infrastructure/Core.Tests run in Linux; WPF App/Windows.Tests compile with `EnableWindowsTargeting` but cannot execute here.

|Command|Exit|Result|
|---|---:|---|
|`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh build`|0|Release Windows-targeted solution cross-build succeeded; warnings 0, errors 0. |
|`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test`|0|Production Core.Tests: 395 passed, 0 failed, 0 skipped. Includes production ReminderNotificationService + SQLite/fake notifier, backup prepared-swap/WAL/SHM displacement/rollback failure injection. |
|`DOTNET_ROOT=/home/agent/.dotnet/dotnet list FavGCalSchedulerClone.sln package --vulnerable --include-transitive --no-restore`|1|Official NuGet.org source was selected; CLI failed with `Sequence contains no matching element`. No vulnerability conclusion. Existing package-feed range inventory is not a complete substitute for the failed report. |

No package, TFM, database schema, Google auth/client_secret mechanism, OAuth scope, GitHub Actions, or real user/Google data changes/tests. Windows runtime notification delivery, WPF/UI/DPAPI, startup/tray/IPC, disk-full/ACL/power-loss are unverified.

### Final release-script revalidation for Phase 8G (2026-12-02)

PowerShell 7.7.0 official Linux x64 archive was downloaded to `/tmp`, matched the previously recorded SHA-256 `c89d9c682d2c403dfe726f3df948e359675235a5bd6fab535776de69729ca0cb`, and extracted without system installation. On an isolated source copy of the Phase 8G working tree, `scripts/publish-release.ps1` completed for win-x64 FDD and SCD. FDD manifest lists 29 payload files and SHA256SUMS contains 30 records including the manifest; every manifest file hash was recomputed. SCD manifest lists 483 payload files and SHA256SUMS contains 484 records including the manifest; all hashes were recomputed. Output stayed under `/tmp`; no Windows launch/signing/release publication. A temporary `dotnet` wrapper adds `-m:1` to restore/publish to avoid the previously documented MSBuild child-node issue.

## Phase 8K–8L post-change baseline (2026-12-02)

On starting revision `0799859db38d200dd5fe5168bad16a19d42e2c2a`, restored and ran Linux Core suite after CSV/search/reminder changes: 411 passed, 0 failed, 0 skipped. Release Windows-targeted build succeeded with 0 warnings/errors. Fresh isolated FDD/SCD regeneration succeeded and all SHA256SUMS entries passed: FDD 29 payload/30 entries, SCD 483 payload/484 entries. Executables were not run on Windows. Current source audit manifest is 360 paths, 309 complete / 51 partial / 0 uninspected; baseline 282-path historical manifest is not rewritten.
