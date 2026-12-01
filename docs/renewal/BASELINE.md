# ベースライン（Phase 0A、2026-12-01）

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
