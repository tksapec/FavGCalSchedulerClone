# Phase 1A Linux Core.Tests

`FavGCalSchedulerClone.Core.Tests`は.NET SDK 10.0.404を使用する。project配下の`global.json`が10.0.404（同feature bandの最新featureへroll forward）を選択する。

```bash
DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh core-test
```

scriptは一時VSTest artifact folderを用意・削除し、net10 testhostから本番Core net9 assemblyを参照する。初回はNuGet restoreを含む。Core.TestsはSDK 9専用の現行Windows workflowとの互換性を保つためSolution外で、専用コマンドから実行する。`FavGCalSchedulerClone.Core` net9 projectのみSolutionに追加し、WPF Appがそれを参照する。Cloud再作成後のSDKは`DOTNET_SDK_VERSION=10.0.404 scripts/bootstrap-cloud.sh`で再導入する。

# Cloud環境と再現手順（Phase 0A）

確認日: 2026-12-01。Cloud環境の永続性契約は参照できず、セッション終了後のworktree・workspace・ホーム領域の保持範囲は未確認。環境再作成ではローカル導入SDK、NuGetキャッシュ、一時ファイルが失われる前提で、下記スクリプトから再作成できるようにする。

- Debian GNU/Linux 13.6、x86_64、Linux kernel 6.18.64。
- .NET 9.0.318 は `/workspace/.dotnet` に元から存在。9.0.20 runtimeのみ（.NETCoreとASP.NET Core）、Windows Desktop runtimeなし。
- .NET 10.0.101 SDK / 10.0.1 runtimeを `/home/agent/.dotnet` に公式dotnet-install.shで追加。SDK 9には触れず並存。PATH順により選択されるので、明示的な `DOTNET_ROOT` を使う。dotnet-install導入はこの環境のユーザー領域に限定され、永続性未確認。
- NuGet sourceは有効な `https://api.nuget.org/v3/index.json`。NuGet cacheは `/home/agent/.nuget/packages`、確認時296 MB。キャッシュは永続と保証されない。
- `/workspace` のファイルシステムは63 GB、541 MB使用、60 GB空き（確認時）。一時作業ディレクトリ `/tmp` の保持は保証されない。
- HTTP(S)は環境proxy経由、環境ネットワークポリシーはrestricted（許可先一覧はenvironment_statusで確認、パッケージ配布/ github.comを含む）。GitHub `git ls-remote` とfetchは成功。認証情報は環境から参照せず、リポジトリへ保存しない。
- `cloud-agent-packages` helperは存在しない。root/sudo権限は使っていない。SDKはユーザー領域のため追加権限不要。システムパッケージ導入の権限・経路は未確認。
- SQLite CLIなし。Python sqlite3は3.53.1、FTS5有効。アプリ同梱SQLiteの構成とは区別する。
- LinuxからWPF向けクロスビルド可能。WPF UI、通知、DPAPI、タスクトレイ、Windows固有UIテストはWindows実機が必要。Cloud desktop capabilityは利用可能だがWindows環境ではない。

## セットアップと検証

`scripts/bootstrap-cloud.sh` は公式配布元 `https://dot.net/v1/dotnet-install.sh` から指定版だけを `$DOTNET_ROOT`（既定 `$HOME/.dotnet`）へ導入する冪等スクリプト。versionは `DOTNET_SDK_VERSION` で指定、既に同じSDKがあれば終了。標準設定は9.0.318。Phase 0Aで `DOTNET_SDK_VERSION=10.0.101` として実行し成功（SDKアーカイブ239,025,495 bytes）。公式チャネル情報: https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core 。9.0は2026-11-10終了、10.0 LTSは2028-11-14まで。

`scripts/cloud-env.sh` は check/restore/build/test を提供。SDKの自動選択は `DOTNET_ROOT` とPATHで制御し、global.jsonは追加しない（現行SDK 9と新SDK共存のため）。既存ターゲットTFMは `net9.0-windows10.0.17763.0` のまま。復元、ビルドコマンドは `-p:EnableWindowsTargeting=true` を指定。

```sh
DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh check
DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh restore
DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build
DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test
DOTNET_ROOT="$HOME/.dotnet" DOTNET_SDK_VERSION=10.0.101 ./scripts/bootstrap-cloud.sh
```

再作成時に `/workspace/.dotnet` がなければ、導入SDKを9.0.318、10.0.101の順にユーザー領域へ導入する。セットアップは管理文書とスクリプトがGitに保存される。ユーザー環境自体の永続性は未確認。

## Phase 0G〜0Jでの再確認（2026-12-01）

- Cloud環境のsession後/再作成後の永続性は引き続き未確認。workspace、home、NuGet cache、SDKの永続を前提にしない。
- OS: Debian GNU/Linux 13、x86_64。workspace overlayは63 GB、確認時2.1 GB使用・約58 GB空き。NuGet package cacheは`/home/agent/.nuget/packages`で417 MB。
- `/workspace/.dotnet`はSDK 9.0.318のみ、runtime 9.0.20。`/home/agent/.dotnet`にはSDK 9.0.318、10.0.101、10.0.404と.NET/ASP.NET Core runtime 9.0.20、10.0.1、10.0.15を確認。Windows Desktop runtimeはない。
- 公式.NET 10.0配布ページで2026-12-01時点の最新SDK 10.0.404、runtime patch 10.0.15を確認し、SDK 10.0.404をユーザー領域へ追加。SDK 9.0.318と既存SDK 10.0.101は削除/更新していない。SDKアーカイブ243,138,887 bytes。`scripts/bootstrap-cloud.sh`を2回実行し、2回目に既存SDK検出で終了することを確認。
- SDK選択は`DOTNET_ROOT`とPATHで行う。SDK9の再現コマンドは`DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh check|restore|build|test`、SDK10は`DOTNET_ROOT=/home/agent/.dotnet ...`。このcheckoutに`global.json`はないため、共有root内では最も高いSDKが選択される。将来global.jsonを導入する場合は9/10両方の再現コマンドも更新する。
- `dotnet`はlogin PATHには含まれていないため、既存の`scripts/cloud-env.sh`が`DOTNET_ROOT`をPATH先頭へ追加する方法を使用する。NuGet sourceは有効な`https://api.nuget.org/v3/index.json`。環境状態ではネットワークrestricted、GitHubとパッケージ配布に到達可能。`git ls-remote`は成功。restricted allow-listの永続設定、sudo/root、Windows実行環境の権限は確認できない。
- Linuxで可能: .NET SDKによるWindows target cross-build、NuGet restore/audit、純.NET tests（将来分離後）、SQLite合成fixture、fake HTTP/API。現状のWPF test assemblyはWindows Desktop runtimeを参照し、Linuxで動作不可。
- Linuxで実行不可/未確認: WPF表示・UI Automation、WinForms `NotifyIcon`、Windows toast、DPAPI、実機マルチモニター/高DPI、PowerShell配布スクリプト。`pwsh`/`powershell`/SQLite CLIは見つからず。Python sqlite3 3.53.1のFTS5は有効だが、app同梱SQLite検証とは別。
- セッション後保持範囲、Cloud構成変更権限、remote desktop/Windows runnerは未確認。環境再作成用SDK導入コマンド、restore/build/testは既存スクリプトに記録済み。新しいスクリプトは追加していない。

公式版情報: [.NET 10.0 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)、[.NET lifecycle](https://learn.microsoft.com/en-us/lifecycle/products/microsoft-net-and-net-core)。


## Phase 1B .NET 10環境（2026-12-01）

開発ブランチはroot `global.json`でSDK 10.0.404を選択する。`rollForward=latestFeature`、prerelease無効。再作成時は `DOTNET_ROOT=/home/agent/.dotnet DOTNET_SDK_VERSION=10.0.404 ./scripts/bootstrap-cloud.sh`。SDK導入先は任意ユーザー領域で、環境消失後の再導入が必要。9.0.318は別導入先に残してあるが、global.jsonのため通常のrepoコマンドではSDK 10が選択される。

TFMはApp/Windows testsが`net10.0-windows10.0.17763.0`、Core/Core.Testsが`net10.0`。Windows target cross-buildでは`EnableWindowsTargeting=true`を使用する。`./scripts/cloud-env.sh check|restore|build|test`はrootで実行し、Linuxの`test`はCore.Testsのみ。Windows full suiteは`windows-test`。SDK9で再現する場合はrepoのglobal.json選択を満たす必要があり、同じrootからSDK9を強制する手順は現状用意していない。SDK9既存配布は保持する。

SDK 10.0.404でNuGet復元成功。NuGet cacheは`/home/agent/.nuget/packages`（サイズは環境依存）。PowerShell/pwshは利用できず、`publish-release.ps1`自体は未実行。FDD/SCDの等価`dotnet publish`合成出力は両方成功。GitHub Actionsは変更したが起動していない。環境のセッション後永続性は未確認。

## Phase 1C〜1D Core動作テスト

再作成後、上記SDK setupの後に `DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh restore`, `build`, `test`を順に実行する。ルート`global.json`によりSDK 10.0.404が選択される。Linux test commandはCore.Testsのみを対象とし、現在68 cases passed。CoreはIcal.Net 5.2.3の現行versionでRRULE/RDATE/EXDATE recurrence codeを含む。Windows-only WPF test assemblyはcross-buildするがLinuxで実行しない。PowerShell、実Windows UI、GitHub Actionsは未実行。


## Phase 2A test実行時のtemp隔離

`DOTNET_ROOT=/home/agent/.dotnet ./scripts/cloud-env.sh test`はCore.TestsのみをReleaseで実行し、`mktemp`で作成した一時root配下へ`TMPDIR`と`VSTEST_ARTIFACTS_DIRECTORY`を割当て、終了時に削除する。Repository fixtureは合成DB/backupをこのTMPDIR配下で作成。Core.Tests内parallelizationは無効。Phase 2Aの全106件がLinuxで成功した。


Phase 2B: `.NET SDK 10.0.404`でNuGet復元成功。`DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build` Release solution cross-build 0 warning/0 error。`DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test` 247 passed/0 failed/0 skipped、Core/Application/InfrastructureをLinux上で実行。fake HttpClientFactoryでGoogle SDK HTTP要求をfake handlerへ通した。


Phase 2C: `.NET SDK 10.0.404`、NuGet復元成功。`DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test` 258 passed/0 failed/0 skipped。`DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build` Release solution cross-build 0 warning/0 error。Google SDK fake HttpClient handlerによるconditional DELETE/Instancesページング/同期実行を含む。外部Google API/OAuth/DPAPIは未使用。


Phase 3A追加検証: `.NET SDK 10.0.404`; `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test` 265 passed/0 failed/0 skipped; `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build --configuration Release` 0 warning/0 error。新しい永続化テストは合成SQLiteを使い、実ユーザーDB/認証/Google外部通信なし。

## Phase 8E PowerShell・publish Cloud再検証（2026-12-02）

PowerShell 7.7.0の公式GitHub配布archiveを取得し、SHA-256 `c89d9c682d2c403dfe726f3df948e359675235a5bd6fab535776de69729ca0cb`を照合して`/tmp/phase8ef-pwsh`へ展開した。PATH/system package/configは変更していない。`/tmp`上のPowerShellとdotnet wrapper/cache/checkoutはセッション後の保持対象ではなく、再作成時は再取得・再検証が必要。SDKは.NET 10.0.404を使用。

一時checkout `/tmp/phase8ef-release-work`で`publish-release.ps1`のFDD/SCD `win-x64`を実行した。初回は隔離checkoutへのファイル配置ミスでduplicate source warningsが出たため、一時ファイルだけを除去して再実行し、正常結果を得た。MSBuild child-node異常終了回避の`/tmp/phase8ef-tools/dotnet` wrapper（restore/publishへ`-m:1`追加）も再現用一時ファイルで、リポジトリ・system PATHには保存していない。FDD/SCD出力、manifest/hash検証とfailure injectionの根拠は`PROJECT_STATUS.md`および`ISSUE_REGISTER.csv` I-027。Windowsでの起動、署名、release公開は行っていない。

## Phase 8K measured environment (2026-12-02)

Linux runtime benchmark ran on Debian GNU/Linux 13, x64, SQLite 3.53.4, .NET runtime 10.0.15. Available SDKs: 9.0.318, 10.0.101, 10.0.404. Available runtimes include Microsoft.NETCore.App 9.0.20, 10.0.1, 10.0.15 and Microsoft.AspNetCore.App equivalents. The benchmark compares production SQLite paging behavior using synthetic records only. It is not a Windows UI benchmark.
