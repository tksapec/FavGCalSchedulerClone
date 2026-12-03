# Phase 10A～10B：ローカルCodexによるWindows実機受入・不具合修正

## 1. 作業基準・目的
Cloud工程はPhase 9Eで完了。開始基準は renewal/develop の a1e2661f91ba3551c4b0131f587154ab8908320f。main は ec1ebc34f290ef42844c4c852f7da2057bd3255a。COMMON.md、PHASE-9E-HANDOFF-CHECK.md、開発ブランチの docs/renewal/PROJECT_STATUS.md、ISSUE_REGISTER.csv、WINDOWS_ACCEPTANCE.md を参照。本書を今回の作業指示とする。instructions branchは参照専用、マージ禁止。
Cloud最終実績：381/381静的監査完了、Core.Tests 469 pass/0 fail/0 skip、Release Windows cross-build 0 warning/0 error、PowerShell fixture、FDD/SCD本番script、18 NuGet依存 UNKNOWN 0、FDD 65 payload/66 checksum、SCD 522/523、全hash一致、Cloud必須残件0。Cloud実績はWindows動作合格を意味しない。
今回はWindows固有の実行検証、現行版からの移行互換、そこで再現した不具合の最小修正に集中。全静的再監査、Cloud完了済み機能の再実装、不要な性能改善、アーキテクチャ再刷新は禁止。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。モデル確認不可なら断定しない。

## 2. Phase 10A：開始時の安全確保・自動試験
### A1 ローカル作業場所とデータの保護（最優先）
- ユーザーが指定したローカルrepositoryで、実際のcwd、remote、branch、HEAD、git status、既存差分、AGENTS.md（存在する範囲で親dirも）を確認。取得可能な指示書を確認。GitHubの指定SHAとremote HEADの一致を確認し、予期しない先行変更は保護。dirty treeを破棄せず、必要なら専用worktree/別cloneに分離する。reset --hard、force push、clean -fd、既存branch削除、無断のmain変更禁止。repositoryが不明なら安全な範囲で探索し、不明のまま既存ディレクトリを上書きしない。
- 製品のAppPathsは Environment.SpecialFolder.ApplicationData/LocalApplicationData 下の FavGCalSchedulerClone 固定。単に作業dirやpublish先を変えても実データ隔離にはならない。現在のWindows userで普段使うアプリは終了/上書き/移行/同期させない。実profileのcalendar.db/WAL/SHM、tokens、設定、OAuth JSON、休日CSV、window-placement等にアクセス・変更・コピーしない。既存アプリを強制終了しない。
- 既存のユーザー承認済み専用Windows profile/VMを使用。実行前に実際のAppData/LocalAppData、ユーザーSID、session、single-instance mutex/IPCの分離とfixtureだけが存在することを確認。アプリ起動前に実Googleへの同期経路を無効化/遮断できる合成test環境を準備し、実認証情報を置かない。環境変数だけで隔離できたと仮定しない。隔離実行できなければ通常profileでGUIを起動しない。必要な追加環境の構築・権限昇格・OS設定変更は無断実行せず、独立して安全な自動試験/調査を進め、未実施理由を報告。実Google Calendar、実OAuth、実ユーザーDBは今回の許可範囲外。
- OS版/architecture、.NET SDK/runtime、pwsh版、既存ツールを実測。global.jsonは10.0.404/latestFeature/allowPrerelease=false。Windows Desktop .NET 10 x64 runtimeを確認。公式SDK/runtimeが不足する場合は既存承認済みの隔離環境への導入手順を提示し、無断でユーザーPC全体を更新しない。NuGet/TFM/DB schemaを無関係に変更しない。

### A2 Windows上の自動試験
- test sourceが実profile・実APIへアクセスしないことを確認し、安全な専用profile/VMまたは明示的temp pathで実行。合成test dataと一時領域を利用。失敗時は原因を切り分け、テスト期待値を弱めて成功にしない。
- dotnet --info、dotnet --list-sdks、dotnet --list-runtimesを記録。
- dotnet build .\FavGCalSchedulerClone.sln --configuration Release
- dotnet test .\FavGCalSchedulerClone.Core.Tests\FavGCalSchedulerClone.Core.Tests.csproj --configuration Release
- dotnet test .\FavGCalSchedulerClone.Tests\FavGCalSchedulerClone.Tests.csproj --configuration Release
- Core.Testsは469件を基準に件数・失敗・skipを確認。Windows.Testsは実行前に列挙した件数と実行結果を比較。Windows runtimeでのみ動作するWPF/STA/Dispatcher/DPAPI/IPC/UIAなどのtestを重点確認。両suiteに共通sourceが含まれるので合算を独立ケース数と断定しない。必要時だけ対象testを再実行。既存Windows suiteが失敗した場合も独立して可能な受入を進める。
- PowerShell 7の既存fixture scripts/tests/Test-ReleaseLicenseMetadata.ps1 を実行。release scriptはrepository直下publishを置き換えるため、専用worktree/cloneの一時出力で実施。FDDとSCDを区別して保存し、実際のscript（pwsh -File scripts/publish-release.ps1 / -SelfContained）で生成。全manifest/SHA256、apphost/runtime/依存license文書、アプリlicense未宣言、実際の版を確認。前回件数は参考、実出力と一致させる。ユーザーの既存publishやインストール先を置き換えない。公開/署名なし。

## 3. Phase 10B：Windows実画面・移行・運用受入
docs/renewal/WINDOWS_ACCEPTANCE.mdの各行を実施可能な範囲で実際に操作して判定。自動test/静的読解/実GUI/手動確認を区別。実画面を確認していないものを合格にしない。デスクトップ操作が利用不可なら、必要な手動試験手順を用意して環境制約とする。環境設定を勝手に変えない。

### B1 起動・既存版からの移行互換
- 隔離profileでFDD/SCDの実exe起動、初回DB作成、終了・再起動、既存設定/ウィンドウ配置を確認。FDDは.NET 10 Windows Desktop x64外部依存、SCDは同梱runtime。SDK/Runtimeの存在・適用版を実測。旧mainの合成DB/schema/設定を隔離領域で作成し、別保存してから新versionへ移行。旧データの予定/ToDo/タグ/繰り返し例外/通知/設定/同期紐付け/dirty行の意味、件数、migration前後の整合性を確認。初回binding未確認・restore後の再確認で同期を止める契約を確認。実ユーザーデータを使わない。
- 既存client_secret JSONの読込形式、既存OAuth broker/Calendar scopes/DPAPI CurrentUser/token保存path維持を確認。合成DPAPIデータを同一Windows userで保存→再起動相当→読出しし、別userの復号拒否/ACLは承認済み隔離環境で可能な場合だけ試験。実Googleログイン、実token refresh/revocation、実client_secretや実DB移行は別途明示承認まで行わない。同一userの既存token再利用は設計上の互換性と実認証試験を区別。

### B2 UI/UX・基本機能・アクセシビリティ
- 月/週/日/年、複数日予定、予定/ToDoの新規・編集・削除・Undo、コピー/貼付、一括編集、タグ/色/休日、繰り返しと例外、設定保存、検索/CSV/ICSを合成データで実操作。元版の操作契約を維持し、今回変更点を優先。
- 960/1180/1600 DIP、利用可能な100/125/150/200% DPI・複数monitor・high contrast・日本語IMEを確認。月予定のTab/矢印/Enter/Space、focus/選択、AutomationPeer identity/selection/UIA tree、Narrator/NVDA利用可能時の読み上げ。支援技術やmonitorを利用できない場合は未実施と記録。無断インストール/OS設定変更禁止。
- QuickSearchの201件以上で前/次/最終/0件、検索語変更、取消、再検索、編集後の結果、古いsnapshot無効化を確認。通常/繰返し検索の正確性と実操作の応答性。10,000-work display capの部分表示警告が一時Statusに隠れず完全snapshotで消え、検索/通知に誤適用されないこと。上限の変更は今回無断で行わない。
- DST重複/欠落時刻、既存offset維持、開始終了の候補選択を実dialogで確認。CSV UTF8/16/32、mixed invalid、承認取消、対象calendar名/ID、duplicate/size cap、明示承認とatomic保存。コマンド失敗時の安全な日本語通知/取消の区別。

### B3 Windows固有の常駐・通知・同期画面・復元
- IPC二重起動（通常/最小化/トレイ）、別session/user分離が利用可能な場合、既存window復元、終了時のtimer/IPC/通知/同期/検索のdrain、timeout/wait/force、Windows session-ending（隔離VMで安全に可能な場合）。本番ユーザーの稼働中アプリやPCを終了・再起動しない。
- popup/通知音/スヌーズ/再通知/履歴、タスクトレイ、期限通知、終日予定、完了ToDo除外、再起動後重複抑止。実UI表示と合成配送/DB試験を区別。音を実際に確認できなければ未確認と記録。
- 同期センターの合成API/diagnostic dataによるpreview/明示承認、保留/孤児/重複/結果不明、ETag競合の表示、共有用/詳細CSVの個人情報保護を確認。既存fake API/DI seamを用いる。架空client_secretで実Googleへ通信しない。UI確認に新規大規模fake server/本番test modeが必要なら追加仕様を無断導入しない。可能なWindows test経路を使い、実Googleは後続別承認。
- backup/restore/rollback journal/再起動guardを隔離合成SQLiteで確認。実WAL世代の保全、restore後binding再確認、通知と同期が誤って開始しないこと。故障注入はtest-owned fileのみ。実disk-full/電源断/本番ACL破壊は行わない。回復マーカーを勝手に削除しない。古いDBと異世代sidecarを混在させない。
- FDD/SCDのportable更新（旧合成版からの置換、初回/再起動、データ保全とrollback確認）を隔離copyで実施。READMEの実配布形態に従う。installer/uninstallerが存在しない場合は架空のMSI/インストーラを作らない。正式配布や現行利用版の置換は別承認。

## 4. 不具合修正・品質ゲート・報告
- 実Windowsで発生した不具合は再現条件、原因、影響範囲、最小修正、関連回帰testを記録。既存動作保持。重大なデータ損失/同期誤操作が疑われる場合は隔離fixtureを保全して該当試験を停止、他の独立試験は継続。既存問題を無断で仕様変更して解決扱いしない。
- 変更箇所と影響範囲のみ再監査し、現行台帳の網羅性100%を維持。関連テスト→最終Windows Release build/Core.Tests/Windows.Tests、変更に応じたFDD/SCDとhash、git diff --check、差分レビュー。独立レビュー利用可能時は活用、不使用なら明記。実行していない項目を成功と報告しない。
- docs/renewal/WINDOWS_ACCEPTANCE.mdの各項目の結果を別のWINDOWS_ACCEPTANCE_RESULTS.md等に記録（対象SHA/環境/操作/期待/実結果/合格・不合格・未実施・環境制約/証拠）。PROJECT_STATUS、ISSUE_REGISTER、AUDIT_COVERAGE_CURRENT、必要なTEST_CLASSIFICATIONを整合。合成データのみの証拠に限定し、個人情報/資格情報/実DB/実画面の個人情報/巨大bin・obj・publishをcommitしない。証拠は必要な範囲の安全なテキスト/合成画面のみ。既存ユーザーのローカル設定を変更しない。
- 開発branch renewal/developのみ、独立した修正/検証記録commit [skip ci]、可能ならci.skip Push、remote SHA一致と作業ツリー状態確認。main変更、PR merge、GitHub Actions起動、release、署名、公開、アプリLICENSEの決定は禁止。ユーザーの既存未commit変更はそのまま保護。
- 最終報告：環境/使用モデル確認可否、開始/最終SHA、Core/Windows test件数、build/publish、実GUI受入件数、再現不具合/修正、未実施項目と理由、実Google/実データ未使用、監査整合、commit/Push。ユーザーが実際に使用する現行環境への更新や実Google同期試験は次の承認段階。Cloud済み作業の繰返しではなくWindows受入を今回の成果とする。