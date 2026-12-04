# Phase 9H 結果

- 指示書: `PHASE-9H-CORRECTNESS-AND-TEST-RELIABILITY.md` SHA `7ef7105ed6f2c0bcdc62de2b6d0ac71771e64ea2`
- 対象開始SHA: `a51d653d17bcec618472b6b1ad2e796f367fa6a1` / branch `renewal/develop`
- 実装はH-01〜H-06の再現、最小修正、個別コミットで実施。指示書branchは参照のみ。修正候補branch、mainは変更していない。
- .NET SDK 10.0.404 / Core `net10.0` / Windows app・tests `net10.0-windows10.0.17763.0`。NuGet/TFM/schema、client_secret認証方式は変更なし。

## Superpowersの使用

`systematic-debugging`で各指摘の実経路/故障条件を確認し、`test-driven-development`で再現fixtureを先に追加してから最小修正、`executing-plans`でH項目を個別sliceとして実行、`verification-before-completion`でCore/クロスビルド/差分を最終確認。`receiving-code-review`で既存候補を前提にせず、現行実装とテスト証拠から各項目を評価。

## H-01 旧FavSchedule破損レコードの可視化・安全解析 — 完了

`FavScheduleParser`をApplicationへ切り出し、App importerが同じproduction parserを使用する。結果に受理イベント、拒否レコード数、入力hash、限定された安全な警告を含め、record境界内で文字列/Google IDを読む。切断・越境・不正IDは該当recordを拒否し、IDを推測して新規同期対象にしない。欠損ToDo metadataは壊れたrecordと別集計。preview後のファイル変更もhash/source確認で安全停止する。

検証: `FavScheduleParserTests` 5件をCoreで実行し成功。正常/異常混在、record境界越境、metadata分類、IDなしToDo、header-onlyを確認。Windows importer integration testはReleaseクロスビルドでcompile、WindowsDesktop runtimeがなく実行未実施。該当diff確認済み。

## H-02 復旧後選択同期snapshot — 完了

不確実なcreate回復後に選択対象dirty行を復旧前の古いリストから選んでいた。最新のcalendar-scoped snapshotから選択集合を作るよう変更し、calendar scope、selected local ID、未解決intentの保留を保持。

検証: SQLite + Google API fakeでunknown POST後のstable-ID照合、回復snapshotのETag/revisionを使う条件付きupdate、dirty解除、insert 0回/update 1回を確認。対象 `GoogleCalendarClientAdapterTests` を含む全Core suiteで通過。

## H-03 import commit後の表示更新失敗分類 — 完了

CSV/FavScheduleのatomic saveが成功した後のrefresh/settings/reload例外をpost-commit warningとして分離。保存済みデータを「取込失敗」と表示せず、再取込による重複を避ける案内をUIへ返す。設定保存/reload/refreshを別々に捕捉し、ログ失敗もcommit結果を覆さない。

検証: Core fault-injection test 2 caseで、実SQLite save後にrefreshを失敗させ、eventとcreate intent 0/1件が残り例外本文をユーザー向け結果に出さないことを確認。Windows CSV/FavSchedule caller testsはクロスビルドのみで実runtime未実施。

## H-04 Quick Search query/page不整合 — 完了

検索語変更時に旧結果、page、snapshot、選択を無効化し、query Aのpageをquery Bで再利用しない。入力変更ごとの自動検索は導入していない。

検証: Windows-targeted regression testで201件以上のA結果から次pageへ進んでBを入力した際の旧結果/page/button state無効化を追加。Windows test runtimeは未実施、Release cross-buildでcompile。

## H-05 restore crash probeの構成依存 — 完了

子プロセスがRelease固定で別/古いassemblyを使い得た。親の実行中test assemblyのpathを子markerに渡し、`dotnet vstest <same assembly> --TestCaseFilter ...`で実行する。

検証: DebugとReleaseそれぞれで次を実行し5/5成功（各4 swap boundary + probe guardを含むfixture）。

- `DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH dotnet test FavGCalSchedulerClone.Core.Tests/FavGCalSchedulerClone.Core.Tests.csproj --configuration Debug --no-restore --filter FullyQualifiedName~BackupRestoreProcessCrashTests` — exit 0, 5 passed.
- 同コマンド `--configuration Release` — exit 0, 5 passed。

親/子のassembly path照合、DB/WAL/SHM各swap境界、prepared install、journal/rollback/fail-closed、child stop/timeout/cleanupを維持。これはprocess/power loss hardwareそのものの試験ではない。

## H-06 Startup/shutdown stale source test — 完了（Windows実行待ち）

stale `StartAsync()` と `await startup.StopAsync` literalを現行CancellationToken/Task.WhenAll/activation-server stop契約に合わせた。テストは構造assertionであり、startup/shutdown実動作の代替ではない点を分類Dに明記。

検証: Release solution cross-buildでcompile。WindowsDesktop runtimeがないためこのWindows testを実行したとは扱わない。

## 終了ゲート・検証結果

- Linux Core full suite: `DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH ./scripts/cloud-env.sh test` — exit 0, **479 passed / 0 failed / 0 skipped**。基準471から+8。
- Windows-targeted Release cross-build: `DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH ./scripts/cloud-env.sh build` — exit 0, 0 warnings / 0 errors。これはWindows runtime testではない。
- H-05 Debug/Release個別行列: 各5 passed。
- PowerShell fixture: `/tmp/phase9g-pwsh/pwsh -NoLogo -NoProfile -File scripts/tests/Test-ReleaseLicenseMetadata.ps1` — exit 0。case-only `LICENSE.txt`/`license.txt` collision fixture pass。
- `git diff --check` — exit 0（最終管理文書差分後）。
- FDD/SCD publish/hashは今回の製品配布変更がないため再実行せず、Phase 9Gに記録した証跡を再利用。今回のPowerShell fixtureのみ再実行。

## 変更コミット

- H-05: `d7999dac26ada9ca22d9b7f39a345a5a6453978a`
- H-06: `ffe05656bca8d6e551ea7da069b0fdb751cf6a88`
- H-04: `c377bcc2eb8880b3856c31949e35d74a05efa680`
- H-02: `daf02a91d3a7d27173325d533bab6a701d4da105`
- H-01: `ff8eeea19c7eac87107dd9b59c994f3acd97a120`
- H-03: `57a1ab47506400e3ba176dcbc9569c3e40637c49`
- Exit gate case-only fixture: `78a21f0d3bdb49bcab331b67af91d412cef716e7`
- 管理資料: 本Phaseの最終コミットに記録。

## 範囲・未解決事項

今回のH-01〜06と明示されたexit gateはCloud検証可能範囲で完了。Windows Desktop runtime、WPF/UIA、実Windows DPAPI/ACL、実Calendar/OAuth/ユーザーDBは未確認。Phase 9F全体独立レビューの未完了判定は変更しない。

指示書が列挙するR-005 OAuth、R-006 cancellation propagation、R-007/013 recurrence parity/performance、R-008/014 notification load/drain、R-010 classification、R-012 cross-instance restore、R-015 diagnostics privacy、R-004 performanceは今回のH-01〜06完了に含めない。R-011 UIAとDPAPI/ACL等はWindows-only acceptanceに区別して残す。Phase 9HのCloud slice完了はプロジェクト全体の完了/ローカルhandoff承認ではなく、ChatGPT再レビュー待ち。
