# Phase 10A — Windows環境準備・受入再開（一括指示）

## 対象と目的
- renewal/develop @ bb25c95833e63ab9554f3e699ff8520797ff4093。前回Phase 10からは管理資料5ファイルのみ変更。製品コードに変更なし。
- COMMON.md、PHASE-10-WINDOWS-ACCEPTANCE-AND-LOCAL-HANDOFF.md、AGENTS.md等適用指示、docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.mdを確認。Phase 10のW0〜W6の制約を維持。本指示は環境準備の手順と安全な先行作業を補足。
- GPT-6 Luna・低（軽）原則、必要時のみ中、別/上位モデルは明示許可時のみ。独立レビュー/サブエージェントの利用はユーザーの最新指示・許可範囲に従う。禁止時はspawnしない。Superpowersの利用可能な実手順を適用し、未使用/確認不能を明記。
- main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 b8a56a02505efeaa06d9dd1b16f841e073eff803、指示書branchは参照専用。既存worktreeの状態を確認し、無断reset/上書きしない。実Google/OAuth、実ユーザーDB/設定/token、通常profileでのアプリ起動禁止。公開、署名、PR/merge、Actions禁止。実運用移行は別承認。

## A — SDKの準備（ユーザーの手作業を減らす）
Windows x64、PowerShell 7.7.0、SDK 8.0.412/9.0.313、WindowsDesktop runtime 10.0.12が前回確認済み。現状を再確認。
- この指示をユーザーがローカルCodexへ与えた場合、公式Microsoftの.NET SDK 10.0.404 Windows x64を、検証専用の新規ディレクトリへ取得・展開する非管理者インストールを許可する。system-wide install、既存SDKの変更、永続PATH/registry/OS設定変更は許可しない。既存SDKが指定条件を満たせば再取得しない。
- Microsoft公式 release metadata https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json から指定版/RIDのSDK ZIP URLと公式hashを確認し、取得したファイルのSHA-512を照合してから展開する。公式hash/対象版/安全な取得先を確認できない場合は実行せず理由を報告。公式資料 https://learn.microsoft.com/ja-jp/dotnet/core/install/windows および https://learn.microsoft.com/ja-jp/dotnet/core/tools/dotnet-install-script を参照。任意スクリプトの未検証実行、TLS検証回避、実行ポリシーの永続変更禁止。ディレクトリはユーザーが許可した開発領域または専用test profile内の新規領域。既存ファイル上書き禁止。
- 当該プロセス内だけの DOTNET_ROOT/PATH または絶対パスでdotnetを選択。global.jsonを変更せず、solution rootでdotnet --version/--info/--list-sdks/--list-runtimesを確認。SDK/WindowsDesktop runtime、x64、必要な実行依存を記録。test profile側でアクセスできる安全な配置を確認（通常profileへの権限付与やACL緩和禁止）。ネット/取得/権限の不足時は具体的なblockerのみ報告。

## B — 隔離環境の確認と安全な先行作業
- VMの新規構築を必須にしない。既に利用可能な破棄可能Windows VM、または専用の標準ローカルWindowsアカウントの別GUIログオンセッションを優先候補とする。専用profileではEnvironment.GetFolderPath(ApplicationData/LocalApplicationData)が通常profileと分離、実DB/設定/tokenが存在しない、同一ユーザー/セッションの既存アプリIPCと衝突しないことを確認。ACL/DPAPI別ユーザー試験等の不足は別途記録。単なるworktreeや環境変数の変更は隔離とみなさない。Windows Sandboxが既に利用可能なら適否を評価してよいが、機能有効化・再起動・VM作成・アカウント新設・管理者権限昇格は別途ユーザー承認。パスワードや資格情報をチャット/ログ/commitへ記載しない。
- 専用profile/VMがない場合でも、SDKが準備できたら安全な別worktreeでrestore/buildを先行可。事前にcsproj、targets、scripts等を確認し、既存AppData/通常アプリに触れるcustom taskや起動処理がないことを確認する。test/アプリ起動はPhase 10の隔離ゲートを満たすまで禁止。安全なbuildが実施可能なのにGUI未準備だけを理由に停止しない。
- 隔離profileが利用可能になれば、安全ゲートを再確認してPhase 10のW1〜W6を連続実行。GUIアクセス/権限不足の項目のみ保留し他の安全な作業を継続。既存の合成ライセンスfixture成功は同一script/blobなら再利用し、製品変更等で必要な場合に再実行。W4のFDD/SCD生成は隔離出力で行い、起動は隔離profileのみ。製品コードをテスト都合で無断変更しない。
- 通常profileのアプリ起動や実OAuth実データを使う簡易試験へ切替えない。OS設定や既存AppData移動・リネームによる回避禁止。

## C — ユーザー操作・結果
- ユーザー作業は可能な限り、専用標準アカウント作成/初回ログオン、必要な権限承認、GUIでしかできない操作に絞る。専用アカウント作成が必要ならWindows設定 > アカウント > 他のユーザーからローカル標準ユーザーを作り、そのユーザーでサインインする手順を提示。会社管理PCの権限制約を尊重し、無断で追加/変更しない。Codexがそのセッションを使えるか実際に確認し、使えなければ手動検証項目をまとめる。SDK導入のための追加コピー&ペーストは極力不要にする。
- 可能な作業を実行し、Phase 10受入結果に追記する。SDK/環境/隔離/restore/build/test/GUI/配布物を実施済み・未実施・失敗に分離。記録を更新してrenewal/developへ非force commit/push、[skip ci]、remote SHA/他branch/Actions/clean確認。実データや秘密、生成物はcommitしない。
- Windows必須受入未達なら完了とせず、必要なユーザー操作を一括報告。達成時もChatGPTレビュー待ちで停止し、実運用・main反映・公開は行わない。
