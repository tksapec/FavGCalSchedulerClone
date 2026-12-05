# Phase 10 Windows受入結果・ローカル引継ぎ

- 実施日: 2026-12-06 (Asia/Tokyo)
- 指示書: `renewal/instructions` @ `278827b03513c5386912e0281ad7e63a0188a4ec` (参照のみ)
- 対象branch/SHA: `renewal/develop` @ `9eae42041e8a9b5d90973c7c583a72ca457f1ff2`
- 判定: **Phase 10未完了。Windows合成profile受入は未成立。ChatGPT最終レビュー待ちで停止。実運用移行なし。**
- 実Google Calendar/API/OAuth、実client_secret、実token、既存DB/予定、既存アプリ起動、GitHub Actionsは使用していない。

## W0 — Windows・隔離安全ゲート

- Windows 10.0.26300 x64上のPowerShell 7.7.0を確認。環境はDell G3 3590、HypervisorPresent=True。これだけでは破棄可能VMであることやsnapshot復元可能性は証明できない。
- 初期checkoutは `main` @ `ec1ebc34f290ef42844c4c852f7da2057bd3255a`、作業tree clean。originをfetchし、指定基準SHAと一致する `origin/renewal/develop` を確認後、別worktree `C:\Users\e1399\.codex\worktrees\phase10-favgcal\repo` のbranch `renewal/develop` を基準SHAから作成。初期SHAは指定値と一致。
- AppPathsは現在のWindowsユーザーの `%APPDATA%\FavGCalSchedulerClone` (calendar.db/tokens) と `%LOCALAPPDATA%\FavGCalSchedulerClone` (祝日/配置設定) を使用する。実profileと異なる専用profileでないためアプリを起動していない。環境変数だけの差し替えでは隔離としない。
- SDK pinは10.0.404。利用可能SDKは8.0.412/9.0.313で10.0.404なし。10.0 runtimeおよびWindowsDesktop runtime 10.0.12は存在するが、SDK要件を満たさない。dotnet --infoではglobal.jsonなしと表示されたのは当初main checkoutでの結果。Phase worktreeのpinを確認後、dotnet build/restore/test/publishは実行していない。
- 既存アプリプロセスは見つからなかったが、単一起動mutex `Local\FavGCalSchedulerClone.SingleInstance` とIPCがあるため、既存セッション境界を試験で検証できていない状態で起動しない判断を維持。
- 既存checkoutには触れず、合成テスト用に別worktreeのみ作成。アプリ、既存設定、profile、OAuth、ユーザーデータに変更なし。

## W1 — Windows Release build / 全自動テスト

- **未実施 (環境・安全ゲート)**。10.0.404 SDKがなく、さらにsolution全体のテストが実profileでAppPathsを解決し得るため、専用Windows profile/破棄VMを確認できるまで実行していない。
- restore/build/test、TRX、project別pass/fail/skip、Windows test assembly実行数は未取得。Cloud Core 544 passやcross-buildをWindows結果として流用しない。
- restore crash probe Debug/Release Windows試験も未実施。

## W2 — データ保全・同期・認証境界

- **未実施 (Windows runtime/隔離環境不足)**。合成DB/別profile、Windows ACL/mutex/file-share、DPAPI CurrentUser、fake APIのUI接続を実行していない。既存OAuth/DBには接触していない。
- Cloudで既に確認されたI-058/I-059などを再試験したとは扱わない。

## W3 — GUI/操作性/通知

- **未実施 (安全なGUI profileなし)**。WPF、UIA、通知、tray/IPC、DPI、IME、高コントラスト、DST、検索ページ、import/export等の画面操作・撮影をしていない。画面成功を主張しない。

## W4 — FDD/SCD Windows配布物

- `pwsh -NoProfile -File .\scripts\tests\Test-ReleaseLicenseMetadata.ps1`: **成功** (`Release license metadata fixtures passed.`)。実行対象SHAは指定基準SHA、合成NuGet/license fixtureのみ。
- FDD/SCD publish scriptは実行していない: .NET 10.0.404 SDKなし。従って Windows生成物、manifest/hash/runtime/license照合、起動確認なし。既存 `publish` 出力を変更していない。Cloud publish結果はWindows生成物と同一扱いしない。

## W5 — 修正・再検証

- Windows受入中に再現された製品不具合なし。ただし大半のWindows項目が未実施のため不具合なしの判定ではない。製品コード修正、独立差分review、回帰テスト、Windows再検証は発生していない。
- 既知のI-044 (未再現候補) とI-052 (低優先改善) は変更なし。

## W6 — 記録・次段階

- 管理資料のPhase 10結果、受入手順の状態、最新プロジェクト状態、coverage inventoryを更新。実績と未実施を分離。
- 独立reviewは実施していない。今回変更した管理文書のみ差分を自己確認した。コード差分なし。
- 必要なユーザー操作を以下へまとめる。操作完了後は同一worktree/基準から再開し、profile解決先を起動前に実確認する。

### 再開時に必要なユーザー操作

1. アプリの通常profileと完全に分離した、破棄可能なWindows VM snapshot (推奨) または専用Windows test accountを準備し、既存profileをアプリに渡さない。VM/accountの削除やOS設定変更は本作業で行わない。
2. VM/profile内に .NET SDK 10.0.404とWindows Desktop runtime 10.0系、PowerShell 7以上が使える状態を用意する。system-wide installが必要ならユーザーが実施する。
3. WPF GUIを表示できるデスクトップセッションを用意する。high contrast/DPI変更はその隔離profile内でのみ行う。

準備後の作業: 実際の `Environment.GetFolderPath` の解決先とmutex/IPC境界を確認し、合成データだけを置いてW1からW6まで継続。全必須項目の証拠が揃うまで最終受入は未完了。実運用への移行、通常profileでの起動、実OAuth/Calendar、既存DB移行、main反映、配布公開は別承認待ち。

## 実施環境・利用ツール

- PowerShell: 7.7.0; Windows x64 build 10.0.26300; installed SDK 8.0.412/9.0.313; runtime includes .NET/WindowsDesktop 10.0.12; required SDK 10.0.404 unavailable.
- Superpowers実使用: `using-superpowers`, `executing-plans`, `systematic-debugging`, `verification-before-completion` を読み、該当する安全ゲート・検証方法を適用。`requesting-code-review` は独立reviewerの要求を記載するが、ユーザーのサブエージェント禁止指示を優先し今回はreview dispatchなし。独立レビュー未実施。
- メインモデル/推論強度はホストから独立照会できず、GPT-6 Luna Lowであることを確認不能。上限遵守を断定しない。サブエージェント未使用。
- GitHub Actions禁止を守るため、commit `[skip ci]` とpush `ci.skip` を使用する。main・instructions・候補branch変更、PR/merge/release/publishはしない。
