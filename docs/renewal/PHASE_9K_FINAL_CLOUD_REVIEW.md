# Phase 9J–9K 最終Cloudレビュー・引継ぎ記録

## 結論

Phase 9JのJ1–J7と、Cloudで実施可能なK2/K3作業は実施した。作業対象の製品コード確定SHAは `0ab15deabcfb641bf8aefff590fca508a1203bb2`。K1の全体独立レビューは未完了で、403追跡ファイル中、全文確認56、部分確認31、未確認316。K2でDialogAsyncGuardの例外文面露出を抑制したが、guardを通らない画面catchに潜在リスクI-043が残る。したがって全工程完了、P0/P1不在、ローカル引継ぎ可能とは判定しない。ChatGPTの再レビューとユーザー承認待ちで停止する。ローカルCodexへの移行は行わない。

独立レビュー台帳は [INDEPENDENT_REVIEW_COVERAGE.csv](INDEPENDENT_REVIEW_COVERAGE.csv)。この台帳は既存静的監査台帳とは別のもの。レビュー対象403件の内訳は完了56 (13.9%)、部分調査31 (7.7%)、未確認316 (78.4%)。基準SHA外で後から作成した本レポートと独立レビュー台帳自身は分母に含めない。レビューした範囲にCritical/Highの新規未解決指摘を確認していないが、未確認が316件あるため全体としてCritical/Highがないとは結論できない。別管理の静的監査台帳は今回の報告書・coverage文書を加え405/405件で整合。

## 基準・制約

- 開発ブランチ: `renewal/develop`
- Phase指示: `renewal/instructions` @ `99de55ebeecb968cefad7627f4b9f74ac9ed4180`。指示ブランチはfetch/showによる参照のみで、mergeしていない。
- K1/K3製品コード検証SHA: `0ab15deabcfb641bf8aefff590fca508a1203bb2`
- K1のファイル数は同SHAの `git ls-tree -r` の403パス。各path/blob SHAは独立レビューCSVに記録。
- 実Google Calendar、実OAuth/token、実ユーザーDBは使用していない。認証コードは既存client_secret.json・ブラウザOAuth方式を維持。
- GitHub Actionsは手動起動していない。workflowはpush triggerだが、GitHub Actionsが認識する `[skip ci]` をcommit messageに含める。Push前にskip条件を確認する。
- CloudはDebian 13 x64。Windows Desktop runtimeがないためWPF/Windows固有testの実行ではなく、Windows target compileまで。

## J1–J7 統合結果

J1–J7の設計判断、個別再現条件、測定値はこのファイルと [PHASE_9J_RESULTS.md](PHASE_9J_RESULTS.md) に保持する。主な成果:

- FavGCal importのasync context復帰と保存後処理境界、restore leaseとSQLite handle順序、recurrence exception索引、通知候補照合、SQLite atomic writerの安全な重複照会削減を修正・検証。
- recurrence/J4/J5は本番経路の合成fixtureを用い、同条件比較で性能・割当量・結果の完全一致を測定。根拠のないcacheや仕様変更は導入していない。
- OAuth client_secret方式、scope、token保存場所、DPAPI保護を変更していない。public client IDやprimary calendar IDをtoken発行先の証明と扱わず、不一致や不確定時は保留する。
- J5までのCore full suiteは513/513、Windows Release cross-buildは0 warning/0 error。K2後の最終値は下記K3に記録。

## K1 — 独立レビュー網羅率

K1は未完了。レビュー担当ごとの既読範囲と証拠は独立台帳に保存した。以前の静的監査完了を独立レビュー完了へ転用していない。同じblob全体を読み終えた証拠のあるファイルのみ「完了」とした。旧SHA/dirty treeの報告は同じblobまたはK2差分の再確認が裏付けられる場合以外、「部分調査」または「未確認」とした。review agentのモデル・推論強度は実行情報から独立確認できない。

| 状態 | 件数 | 対象割合 |
|---|---:|---:|
| 完了（全文確認） | 56 | 13.9% |
| 部分調査 | 31 | 7.7% |
| 未確認 | 316 | 78.4% |
| 対象スナップショット合計 | 403 | 100% |

K1時点の変更差分とK2対象差分の限定的な再レビューは行った。レビュー対象範囲を超える全機能の旧main parity、すべての呼出経路、全XAML bindingの評価は未完了。よって全体評価やP0/P1不存在の判定はしない。

## K2 — 修正・再レビュー

| 指摘/変更 | 対応・根拠 | 検証/境界 |
|---|---|---|
| I-038 snooze期限の耐久性 | retry attemptにもnullable `RetryScheduledUntil` を保存し、通知・ToDo・複数候補の全経路で期限の遅い方を尊重。旧状態の両期限欠落時はOutcomeUnknownへfail-closed。 | missing/corrupt map、legacy、期限前後、explicit retryのsynthetic SQLite tests。 |
| I-039 recurrence splitのRDATE | split occurrenceは新DTSTARTで表しRDATEから除去。RRULE外RDATEや未対応形式を保存前に拒否。TZID/VALUEとDATEのlocal-date意味を維持。 | RDATE/RRULE/DST/DATE/malformed regression matrix、production helper/expander harness。 |
| I-040 月表示drag | MouseDownで捕捉した予定segmentを維持し、hit area外でも押下/threshold条件でdragを開始。 | source/drag state testsとRelease cross-build。WPF pointer runtimeは未実施。 |
| I-041 DialogAsyncGuard privacy | 共通guard経由の例外本文/stackの表示を固定一般文面に変更し、Debugでは型名のみ。 | source regression test + cross-build。guard外の直接catchはI-043で未解決。 |
| I-042 recurrence cancellation test race | 固定sleepを外し、最初の実occurrence展開で同期するtest-only barrierを追加。 | barrier導入後のfocused testとCore full suite。 |
| I-043 直接catchの例外文面 | `SettingsDialog`, `SyncDialogs`, `MainWindow`, `FavGCalImportDialog`等でraw `ex.Message` をUIへ渡す経路を確認。実漏えいは未確認。 | 修正/実UI marker test未実施。データ内容の安全な分類と影響範囲を追加レビューしてから修正判断が必要。 |

K2後、全Core suiteで一度、旧10ms待機テストが517 pass/1 failとなり、単体再実行では1/1 pass。時間依存で再帰展開到達を保証していない原因を確認し、deterministic barrierへ置換した。その後の最終コードでは518/518 pass。失敗を隠したりtestを無効化したりしていない。別担当の静的reviewerがbarrierによる実処理到達・cancel後の挙動を確認したが、Windows UI runtime testではない。

K2後の独立再レビューは変更箇所と影響経路のみ。同期/データ保全等の全コードを独立レビュー済みとは扱わない。

## K3 — 最終Cloud品質・配布ゲート

すべて製品コードSHA `0ab15deabcfb641bf8aefff590fca508a1203bb2` の新規cleanroom worktree `/tmp/favgcal-9k-cleanroom` で実施。SDK global.jsonの選択は.NET SDK 10.0.404。OS Debian 13 x64、runtime 10.0.15。SDK 9.0.318も環境に存在するが今回の対象build/testではSDK 10.0.404を使用した。

| 確認 | コマンド/結果 |
|---|---|
| 環境・restore | `./scripts/cloud-env.sh check`; `./scripts/cloud-env.sh restore` 成功。全projectをrestore。NuGet/GitHub/Microsoft build metadataへのネットワーク到達を確認。 |
| Core全suite | `./scripts/cloud-env.sh core-test` — 518 passed / 0 failed / 0 skipped、exit 0、Release net10.0。 |
| Windows向けcompile | `./scripts/cloud-env.sh build` — Release solutionとWindows test assemblyのcross-build成功、0 warning / 0 error、exit 0。WPF test実行ではない。 |
| restore crash child-process | `dotnet test FavGCalSchedulerClone.Core.Tests/FavGCalSchedulerClone.Core.Tests.csproj -c Debug --no-restore --filter 'FullyQualifiedName~RestoreCrashInChildProcess_LeavesJournalAndBlocksFreshRepository'` — 4/4 pass。Releaseも同じfilterで4/4 pass。Linux子プロセス/kill試験。 |
| recurrence production harness | `/tmp/recurrence-split-check` — production `RecurrenceRuleHelper`と`RecurrenceSetExpander`経由でPASS。 |
| PowerShell license fixture | 公式GitHub PowerShell 7.5.4 x64 archive。公式release API digest `1fd7983fe56ca9e6233f126925edb24bf6b6b33e356b69996d925c4db94e2fef` と取得archive SHA-256一致。`Test-ReleaseLicenseMetadata.ps1` pass。 |
| FDD/SCD | production `publish-release.ps1`で隔離out-dirへ新規win-x64発行。詳細下記。アプリ自身のLICENSEは未宣言であり、権利者判断待ち。公開/署名なし。 |
| diff/CSV | cleanroom source `git diff --check` pass。management CSVの件数・重複・欠落チェックを最終文書更新時にも再実行する。 |

発行物は `/tmp/phase9k-release-artifacts/{fdd,scd}` に保持。リポジトリの既存publish成果物は上書きしていない。

| 構成 | payload/manifest files | SHA256SUMS entries | NuGet dependencies | package license/attribution docs | runtime packs/docs |
|---|---:|---:|---:|---:|---|
| FDD | 65 | 66 | 18、UNKNOWN 0 | 34 docs | apphost `Microsoft.NETCore.App.Host.win-x64` 10.0.15、2 docs。`Microsoft.NETCore.App` と `Microsoft.WindowsDesktop.App` 10.0.0外部runtime要件。 |
| SCD | 522 | 523 | 18、UNKNOWN 0 | 34 docs | .NET runtime/Windows Desktop/apphost pack 10.0.15、計5 docs。 |

独立Python照合でmanifest全path/hashと全checksum entryの実ファイルを確認。重複、欠落、license doc path不在は0。exe/dll/runtimeconfig、設定templateを確認。client_secret/token/user DB/AppDataのファイル名混入なし。FDD manifest SHA-256 `322b4736c572b4a676679f1f9e3ecca42367d4c8392ead856af1a2a173e37887`、checksums `3eb18286620d758b38b4e3ecd4bea43e699d995d6bf5a2a896e6e3e43c468d9a`。SCD manifest `44b63d29caafcb63e353b320a37826c9ec865273afc09705fa6ea65fa34c4fdf`、checksums `eb32d77820a11d32fc3506299329afeadbb099f887a4ce45a85fdf0381e10cbc`。

### 依存脆弱性照合

- NuGet CLI: prior report recorded the non-existent solution name `FavGCalScheduler.sln`; the committed repository contains `FavGCalSchedulerClone.sln`, and committed command history does not establish which name was executed at that time. At Phase 9L base, reran `EnableWindowsTargeting=true DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH /workspace/.dotnet/dotnet list FavGCalSchedulerClone.sln package --vulnerable --include-transitive --no-restore` using SDK 10.0.404 and NuGet.org; all 6 solution projects reported no vulnerable packages, exit 0. This is a point-in-time result for current sources, not a vulnerability-free guarantee.
- 公式NuGet advisory feed: `https://api.nuget.org/v3/vulnerabilities/index.json`、確認時点のindex更新 `2026-12-04T23:44:34.922811Z`。6 restored project assetsの一意32 packageと照合。advisory対象と交差した `Newtonsoft.Json 13.0.4` はGHSA-5crp-9r3c-p9vrの影響範囲 `(, 13.0.1)` 外。その他の一致なし。
- Microsoft official release metadata: `https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json`。確認時最新 .NET 10 runtime/pack 10.0.15、SDK 10.0.404、release date 2026-11-10、security release表示true。SCD runtime packsは10.0.15。
- これは確認時点のfeed/metadataとrestore済みassetに対する照合で、将来のadvisoryを保証しない。依存更新は行っていない。

## K4 — ローカル受入れ準備と引継ぎ条件

ローカル受入れ資料は [WINDOWS_ACCEPTANCE.md](WINDOWS_ACCEPTANCE.md)。Cloud Linuxの検証は `scripts/cloud-env.sh` を使うが、Windows受入でこのLinux専用スクリプトは不要。Windows実機では指定されたrenewal/develop SHAをcheckoutし、Windows上の.NET SDKで `dotnet --info`、`dotnet restore FavGCalSchedulerClone.sln`、`dotnet build FavGCalSchedulerClone.sln --configuration Release`、`dotnet test FavGCalSchedulerClone.sln --configuration Release` を実行する。その後、合成profile/SQLite/API fixtureを使い、UIA/month keyboard, drag, DST, toast/audio, tray/IPC, DPAPI CurrentUser, Windows mutex/file sharing/ACL, process crash/restore restart, PowerShell配布物のFDD/SCD起動を段階受入する。各項目の期待結果/停止条件は受入表に記載。全受入で実Calendar/OAuth/user DBを使わない。

テスト不一致、restore marker/journal不整合、曖昧な同期write outcome、既存profileが見える場合は、同期・通常起動・restore再試行を止め、合成DB snapshotを保全してから原因を切り分ける。ユーザーデータへ進む前に実DBの別backupを確認し、移行は別途明示許可が必要。

**handoff判定: 保留。** K1全体独立reviewが未完了、I-043未修正、Windows runtime受入未実施。Cloudで可能なK3必須ゲートは合格したが、これらの未完了事項があるためlocal handoff gate通過とはしない。次はChatGPTが本記録と変更差分をレビューし、未確認316ファイルとI-043の優先/作業範囲を決めてから継続する。今回ユーザーの指示に従い、そのレビュー/承認を待つ。

## Superpowers・モデル情報

Superpowersスキル `receiving-code-review`、`verification-before-completion`、`requesting-code-review` を読み、受入れと差分確認手順に実適用した。過去のJ工程では `test-driven-development` 等も使用記録あり。独立review担当はK2のscope reviewを実施した。メイン/エージェントの実際のモデル名と推論強度は実行hostから照会できず、GPT-6 Luna・低を指定されたが適合を確認できない。指定外モデルをこちらから呼び出していない。サブエージェントは既存レビュー担当の成果のみ再利用し、新たにspawnしていない。Cloud skill `cloud-environment-runtime` を環境確認に使用した。
