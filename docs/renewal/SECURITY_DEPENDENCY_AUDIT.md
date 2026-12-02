## Phase 8I latest official NuGet VulnerabilityInfo comparison (2026-12-02)

This dated result supersedes earlier inventory counts/feed timestamps in this historical document. Discovery followed NuGet.org service index `https://api.nuget.org/v3/index.json` to VulnerabilityInfo/6.7.0 resource `https://api.nuget.org/v3/vulnerabilities/index.json`, then fetched:

- base: `https://api.nuget.org/v3-vulnerabilities/2026.11.30.23.39.07/vulnerability.base.json`, updated `2026-11-30T23:39:07.7194407Z`, SHA-256 `482cc7f4fe3f51c890927a45b85bb4de526e5273c73f7c8c904b95b3c3de7133`.
- update: `https://api.nuget.org/v3-vulnerabilities/2026.11.30.23.39.07/2026.12.02.11.39.18/vulnerability.update.json`, updated `2026-12-02T11:39:18.2618928Z`, SHA-256 `44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a` (empty object at retrieval).
- feed retrieved `2026-12-02T11:52:45.830429Z`; base contained 666 package IDs / 8,021 vulnerability ranges. Compared all seven current `project.assets.json` inventories (six solution projects plus standalone SearchBenchmarks): 121 package/target rows, 32 unique package ID/version. `NuGet.Versioning` official SDK range parser reported **0 vulnerable row matches**. Feed hashes and row results are recorded in `DEPENDENCY_INVENTORY.csv`.

This is a point-in-time match against the retrieved official feed, not a guarantee of no vulnerabilities. The previous `dotnet ... --vulnerable` internal exception remains unresolved and was not repeated. The V3 match does not assess framework-dependent external Windows Desktop runtime or classify SCD-bundled runtime/native files against NuGet advisories. No package version was changed. `FavGCalSchedulerClone.sln` contains six projects; `FavGCalSchedulerClone.SearchBenchmarks` is the standalone seventh inventory project (Core.Tests is in the solution).

# セキュリティ・依存関係・配布監査

基準: main `ec1ebc34f290ef42844c4c852f7da2057bd3255a`、開発ブランチ`renewal/develop`。2026-12-01 static review。実認証情報、実Calendar、実DBは使用していない。

## データフローと信頼境界

|データ|入口/処理|保存・出力|観察された保護と限界|
|---|---|---|---|
|OAuth client JSON|ユーザーが選ぶファイルをGoogle client libraryへ渡す|選択パスを設定に保存。秘密JSON自体はrepositoryへ追加されていない|`.gitignore`にclient_secret/oauth/credentials JSONのignore。人手で共有された外部ファイルは未確認|
|OAuth access/refresh token|Google client library `IDataStore`|`ProtectedFileDataStore`のtoken folder|SHA-256 key filename、DPAPI `CurrentUser`、一時ファイル+flush+rename。ユーザー/端末境界に依存。ACL自体は明示設定なし。実Windowsで保護/復号未検証|
|予定/ToDo/タグ/同期状態|Google API、CSV、FavGCalScheduler取込、UI|AppDataのSQLite/WAL、設定JSON|SQLiteとZIP backupはアプリ層暗号化なし。OS profile ACLに依存。backup ZIPはユーザー指定先で平文DB entryを含む（I-026）|
|エラー/同期診断|Google API例外、予定、Repository処理|診断state、履歴、ファイルlog/Debug|Title/Description/Location/CalendarId/remote ID/exception detailを出すコード経路がある（I-008）。File loggerは30日を過ぎるlogを日次write時に削除。size上限なし|
|CSV|ローカルで選択したファイル、予定内容|export/import|式の先頭文字にapostropheを付けるsanitizerがある。`= + - @ tab CR LF`とfullwidth variantを扱うが、Excel/LibreOffice実動作と空白/control文字の前置時は未検証。入力全体をReadAllTextするため巨大CSV上限がない|
|Backup ZIP|ユーザー選択のarchive|一時DBへ展開後validation/restore|entry pathを任意パスへ展開しない。manifest/version/table/DBを検査し、restore rollbackがある。一方compressed/uncompressed sizeの上限はコード上確認できない（I-017）|
|設定/holiday CSV|DB setting、オンラインholiday CSV|local AppData|settings normalizerがtab index/range/color IDs/重複calendar IDsを正規化。URLは固定source経路を含むがredirect/error/bodyサイズのruntime試験は未実施|

`CalendarRepository`のparameter binding、JSON deserializationの旧形式互換、temporary SQLite fixtureは既存テストにある。SQL/CSV/ZIPの悪意ある大規模入力、権限差、破損/圧縮率、平文情報の保護をproduction条件で試験していない。これらは潜在リスクと実際の確認済み挙動を分け、漏えい/攻撃実績を推測しない。

## OAuth・ログ・local data

- `GoogleCalendarApi.cs`はCalendar events scopeとcalendar list readonly scopeを使用。token storageはCurrentUser DPAPI。OAuth `user` keyが固定でGoogle account識別子と同期状態を分離していない点はI-007で継続。
- `ProtectedFileDataStore.cs:56-84`はUnprotect/ProtectをCurrentUserで実施し、キー名をSHA-256 filenameにし、一時ファイルをCreateNew/WriteThroughで保存後にrenameする。端末/ユーザー移行時の回復、profile ACL、token backup/restoreは今回未実施。
- SQLite database/backupに予定件名・本文・場所・ToDo metadataなどが含まれる。backup ZIPに暗号化設定はない（BackupService.cs:35-52）。既存schema/migrationを壊す自動暗号化は提案せず、任意backup encryptionのUXと鍵回復を別設計する。
- I-008の同期Debug出力は件名、説明、場所、日時、IDsを含む。`FileAppLogger`は任意context/exception message/stacktraceを保存するため、上位のexceptionがrequest bodyやpathを含む可能性を排除できない。log pathと診断のACL/共有・保持運用は未確認。
- CSV exportのsanitizerは明示対策あり。ただしspreadsheet formula parsingはソフトごとに異なるため、コード観察だけで安全と言い切らない。ImportはUTF-8 text全体をmemoryへ読み込み、形式/値エラーを行単位で収集する。
- `git ls-files`のmanifestでOAuth secretファイル名は見つからず、既知形式のprivate key/API key文字列も管理対象ファイルの走査で検出されなかった。合成fixture内のdummy test dataを実secretとは扱っていない。

## Dependencies、脆弱性、licenses

`FavGCalSchedulerClone.App/obj/project.assets.json`と`FavGCalSchedulerClone.Tests/obj/project.assets.json`をSDK 10.0.404、NuGet.org source、`NuGetAudit=true`/`NuGetAuditMode=all`の強制restore後に読取り。`DEPENDENCY_INVENTORY.csv`に52 project/package行、33 unique package ID/version、direct/transitive、target、nuspec license metadata、当日feed range-matchを記録。package updateは行っていない。

- restoreは成功しNU1900/NU1905等のaudit feed取得warningなし。
- `dotnet list ... package --vulnerable --include-transitive`はSDK 10.0.101/10.0.404、旧式`dotnet list`/新式`dotnet package list`、project指定、`--no-restore`で`Sequence contains no matching element`を返す。脆弱性レポートの出力としては使えない。package listの非vulnerable modeも同じ。
- NuGet.org公式VulnerabilityInfo `index.json`のbase (`2026-11-30T23:39:07Z`) とupdate (`2026-12-01T11:39:10Z`)を取得し、52行の復元済みpackage ID/versionをadvisory version rangeへ照合。該当なし。これは照合日時点のfeedに含まれたadvisory範囲についての結果で、未知/未公開問題、NuGet CLIの障害原因、将来feed変化を否定しない。
- `.nuspec`からlicense metadataを52行全て取得。native SQLite packageは同梱`LICENSE.txt`がPublic Domainを示す。他はpackage license expression/file/urlをCSVへ記録。OS/toolchain license全体の法務評価ではない。
- CIは`actions/checkout@v4`、`actions/setup-dotnet@v4`、`actions/upload-artifact@v4`のtagを参照。固定commit SHAではない。workflowは静的確認のみで、GitHub Actionsは起動していない（I-028）。
- 配布PowerShellはstaging outputと独立intermediate dirを使い、成功時だけ既存publishを置換する。しかし旧publish削除とstaging renameの間に失敗すると旧artifactも失う可能性（I-027）。PowerShellはCloudにないため実行していない。

## SDKとruntimeサポート

- SDK 9.0.318を基準検証用に保持。Microsoft公式policyによる.NET 9 support endは2026-11-10で、2026-12-01現在support外。READMEの開発要件、CI setup、TFMはnet9のまま。アップグレード提案はI-012に統合。
- .NET 10はLTS、support endは2028-11-14。公式downloads pageは2026-12-01時点でSDK 10.0.404 / runtime 10.0.15。環境に10.0.404を追加し、現行TFM/packageは変更していない。
- WPF/Windows通知/DPAPI/WinForms trayの配布・runtime要件はWindows release gateで確認する。Linux cross-build成功をWindows deployment validationとは扱わない。

## Sources

- [NuGet package auditing](https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages)
- [dotnet package list](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-list)
- [dotnet restore](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-restore)
- [NuGet.Config reference](https://learn.microsoft.com/en-us/nuget/reference/nuget-config-file)
- [Microsoft .NET lifecycle](https://learn.microsoft.com/en-us/lifecycle/products/microsoft-net-and-net-core)
- [.NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)

## Static review conclusion

Dependencies were restored and advisory-feed-matched, but the normal CLI vulnerability report remains unavailable. No vulnerability-free guarantee is made. The major remaining implementation risks are sync PII diagnostics (I-008), identity/account isolation (I-007), archive size limits (I-017), and unencrypted user-controlled local backups (I-026). Further changes require a separate implementation instruction.


## Phase 7B更新（2026-12-02）

FileAppLoggerの現在実装は例外型と呼出しcontextのみ記録し、例外本文/stack traceは書かない。context/infoはCR/LFを空白へ置換し、controlを除外、最大16 KiBに抑える。日次5ファイル、各5 MiBの上限に達した場合はその日の追記を捨て、30日より古い `app-*.log` を日次write時に削除する。アプリのログACL、複数プロセス排他、異常終了時のflushはWindows実測未確認。同期診断/Debugの内容・保存期限は別途残る。synthetic secret/CRLF/rotation testsをCore suiteで実行した。

バックアップ形式/暗号化なしは継続。UIに保存前の平文注意を追加。OAuth CurrentUser DPAPI/固定 `personal-user` key/scopes/token filesは今回変更していない。配布scriptはpackage license metadata (取得できないものはUNKNOWN表示)、win-x64 RID/deployment/runtime要件/SDK version/file hash manifestとSHA256SUMSをstagingに生成する実装を追加。PowerShell未導入につき構文・動作・FDD/SCD成果物の実行検証は未実施。

`dotnet list FavGCalSchedulerClone.sln package --vulnerable --include-transitive --no-restore` はLinuxのWindows targeting要件でNETSDK1100。`-p`をCLI optionに渡した試行はunsupported argumentで終了。`EnableWindowsTargeting=true`環境変数を付けた再実行はNuGet.orgを利用し、6 projectすべて「no vulnerable packages」を返した (2026-12-02)。これは取得時のNuGet advisory feedに対する照合であり、feed障害/未知advisory/将来脆弱性の不存在は保証しない。依存更新なし。
Restore後の全7 project assetsを再集計し、`DEPENDENCY_INVENTORY.csv`を2026-12-02時点で更新: 121 project/package/target行、32 unique package ID/version。各行のlicense metadataは復元済みglobal package nuspecから採取可能な値を記録し、不明値はUNKNOWN。NuGet.org vulnerability checkで報告対象なしとされたfeed/dateを各行へ記載した。これは法的license判定ではない。


## Phase 8E dependency inventory reconciliation (2026-12-02)

`DEPENDENCY_INVENTORY.csv` has 121 project/package-target rows across 7 named projects. The current solution contains 6 projects; the additional inventory project is `FavGCalSchedulerClone.Core.Tests`, which is intentionally executed via its dedicated Linux command and is outside the solution. The 7-vs-6 count is therefore explained, not a missing project row. No package references were changed. The NuGet vulnerability-list command is not re-run in this slice; prior SDK CLI failure remains a limitation and no “vulnerability-free” claim is made here.

## Phase 8K official .NET runtime advisory review (2026-12-02)

Official Microsoft release metadata and release notes for .NET 10.0.15 (published 2026-11-10) were retrieved from `https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json` and `https://raw.githubusercontent.com/dotnet/core/main/release-notes/10.0/10.0.15/10.0.15.md`. Metadata identifies runtime 10.0.15, SDK 10.0.404 and a security servicing release. Retrieved files SHA-256: metadata `482b9d79e76b331ef4cd5bcab02af3188f874ce78fd7aae07cb6163650da87c0`; release notes `23ddbf6f44fa28c3375b0a71370771c68c894b8d07d788298dff59df5574f4da`. Notes enumerate CVEs including CVE-2026-109475 (.NET DoS), CVE-2026-105544 (.NET Elevation of Privilege), ASP.NET Core issues, and Visual Studio issues. This confirms security fixes exist in the servicing release; it does **not** classify each advisory against this WPF application's exact runtime/native deployment. FDD's external Windows Desktop runtime and the current SCD artifact still need runtime/package-by-package verification. No dependency was changed. The 8I NuGet feed comparison is reused because package versions are unchanged; its point-in-time scope and unresolved CLI exception remain as documented above.
