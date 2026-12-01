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
