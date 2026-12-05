# Phase 10 — Windows実機受入・ローカル最終品質確認（統合指示）

## 目的・基準
Cloud開発を終了し、Windows固有の実行時検証へ移行する。Cloud完了は製品完成/実ユーザーデータ移行/公開配布の承認ではない。
- repository tksapec/FavGCalSchedulerClone、作業 branch renewal/develop、基準 HEAD 9eae42041e8a9b5d90973c7c583a72ca457f1ff2。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 renewal/chatgpt-review-repair b8a56a02505efeaa06d9dd1b16f841e073eff803 は変更しない。指示書branchは参照のみ。
- COMMON.md、AGENTS.md等の適用指示、docs/renewal/PHASE_9L_RESULTS.md、PHASE_9K_FINAL_CLOUD_REVIEW.md、PHASE_9J_RESULTS.md、WINDOWS_ACCEPTANCE.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、INDEPENDENT_REVIEW_COVERAGE.csv、TEST_CLASSIFICATION.csv、PROJECT_STATUS.md、README、global.json、配布scriptを確認。COMMONのCloud原則は本PhaseのWindows受入についてのみローカル実行に読み替える。
- 9L報告のLinux Core 544 pass/0 fail/0 skip、Windows-target cross-build 0 warning/error、FDD/SCD隔離発行、独立レビュー409件＋自己参照除外2件を前提とする。これらはWindows実行の成功を意味しない。I-044（未再現の順序候補）、I-052（Cloud installer pinning）は非阻害残件として保持。新たな再現証拠がない限り今回の仕様変更対象にしない。
- GPT-6 Luna・低（軽）を原則、必要時のみ中。サブエージェントも同制限。別/上位モデルはユーザー明示許可時のみ。設定変更不可や実際のモデル・推論強度の照会不能は未確認と報告。Superpowersの実体を確認し、using-superpowers、systematic-debugging、TDD、executing-plans、requesting/receiving-code-review、verification-before-completion等を利用可能な範囲で適用。不要な再委任・Cloud全体監査の繰返し禁止。
- W0〜W6を一括指示とする。各段階でユーザーへのコピペを要求せず、可能な自動作業を連続実施。必須のGUI操作や権限・隔離環境が不足する場合は該当項目を保留、他の安全な作業を続行。最後に必要な手動操作だけを一つの短いチェックリストにまとめる。
- 許可範囲: リポジトリ確認、隔離worktree/test環境でのrestore/build/test、合成データのみを用いた実行、検証で発見した問題の最小修正、管理資料更新、指定branchへの非force commit/push。既存アプリ/ユーザーprofile/DB/設定/tokenを無断変更・削除・移動・上書きしない。実Google Calendar/API/OAuth、実client_secret.json、実token、実ユーザーDB、実予定情報は使用禁止。実OAuth/データ移行/通常利用は別のユーザー明示承認が必要。main/候補/指示書branch変更、PR、merge、release、公開/署名、GitHub Actions起動、force push、破壊的reset/clean、無断依存/TFM/schema変更を禁止。commit [skip ci]、push前workflow条件確認、可能ならci.skip併用。

## W0 — 作業場所・Windows環境・隔離確認（安全ゲート）
1. 実際のWindowsローカル環境か確認（WSL/Linux cross-buildを実機扱いしない）。作業場所、repo root、remote、git status --short、HEAD、branch、既存未コミット差分、worktree一覧を確認。既存作業を保全し、基準SHAをgit fetch等で取得、別の安全なworktree/checkoutで作業。基準不一致なら差分を確認し、無断reset/checkoutで変更を失わない。指定SHAを基準にした作業branchの更新はfast-forwardに限定。
2. OS版/architecture、.NET SDK/runtime（dotnet --info、dotnet --list-sdks、dotnet --list-runtimes）、global.json（10.0.404、latestFeature、prerelease不可）、pwsh 7以上を確認。Microsoft.WindowsDesktop.App 10.0系を含む対応runtimeが必要。既に有効なSDKを再導入しない。インストール/管理者権限が必要なら公式経路・対象版・理由を示しユーザー許可待ち。無断システム設定変更禁止。
3. AppPaths.csの実装を確認: Environment.SpecialFolder.ApplicationData + FavGCalSchedulerClone (calendar.db、tokens)、LocalApplicationData + FavGCalSchedulerClone (JapaneseHolidays.csv、window-placement.json)。単に環境変数や作業フォルダを変更するだけで隔離済みとみなさない。破棄可能なWindows VMまたは専用のテストユーザープロファイルを使用し、実際のEnvironment.GetFolderPath解決先が既存ユーザーprofileと別であることを起動前に確認する。実アプリ/本番データを開かない。既存アプリの単一起動mutex/IPCへ接続しない。別profileでもIPC/session境界を確認、隔離できないなら起動しない。既存プロセスを無断終了しない。
4. テストコードとAppPathsの直接/間接利用、test temp directory、外部通信、時間・文化・profile依存を確認し、全テスト実行も合成profileで行う。安全なfixture/テストユーザーがない場合、読み取り専用調査と安全なbuildだけを行い、テスト/アプリ起動は未実施と明示。ネットワークは許可されたGitHub/NuGet/公式取得経路のみ。fake Google API/HTTP handlerを使い、実Googleのendpointへ通信しない。実OAuthファイルが存在しても読まない/使わない。
5. 検証成果物・ログ・fixture保存場所を分離。合成データのみ。実secret/DB/個人情報・全環境変数・ユーザー絶対パスを外部送信/commitしない。失敗時は合成DB・journal等を隔離保存し、無断消去しない。

## W1 — Windowsネイティブbuildと全自動テスト（最優先）
- Windows PowerShell/pwshで以下を実際のsolution rootから実行。各終了コード、SDK、対象SHA、成功/失敗/skip、TRX pathを記録。必要な隔離を確保してからテストする。
  dotnet --info
  dotnet restore .\FavGCalSchedulerClone.sln
  dotnet build .\FavGCalSchedulerClone.sln --configuration Release --no-restore
  dotnet test .\FavGCalSchedulerClone.sln --configuration Release --no-build --logger trx --results-directory <隔離結果dir>
- Core.Tests 544は基準数。Windows test assemblyも本当に実行されたこと、各test projectのdiscovery/runtime/failure/skip件数を別集計。Fact/ theory属性数を成功数としない。net10.0-windows10.0.17763.0のテストをLinux compileのみで済ませない。古いバイナリの実行を避ける。全suiteで欠落したprojectがあれば直接test。
- 9L追加の復元通知台帳検証（I-059）、同期完了結果を保護（I-058）、I-043/048/049/051 UI例外privacy、I-045 gate、各import/recurrence/source regressionを明示確認。Windows testの失敗を安易なassert変更、skip、sleep延長、例外の握り潰しで回避しない。原因調査→決定的再現→最小修正→対象test→独立diff review→全回帰。真の環境制約は失敗と区別。
- restore crash probe Debug/Releaseを実行し親子が同じassembly、process kill/DB-WAL-SHM/journal、lease競合、再openを確認。既存ユーザーDBでは一切実行しない。test classificationを実際のWindows実行結果に合わせ更新。構造testをGUI動作試験と混同しない。

## W2 — Windows固有のデータ保全・同期・認証境界
WINDOWS_ACCEPTANCE.mdを起点として、合成fixtureで以下を実行できる範囲で確認。実Google/実OAuthは別承認待ち。
- SQLite/復元: 別repository/別process、mutex/session、file share、lease/journal、異常終了後のfail-closed、既存handle drain、DB/WAL/SHM、rollback、復元元/現行/merged reminder ledger、無効バックアップ拒否と現行DB保持、保存済み設定と通知状態、二重restore、キャンセル。ACL/read-only/アクセス拒否はfixtureのみ。電源断を保証しない。回復マーカーを手動削除して通過させない。
- DPAPI CurrentUser、ProtectedFileDataStore、token path/ACL: 合成秘密を保存/読込、可能なら別の許可済みtest profileで読込不可、平文漏えいなし、既存tokenに触れない。実際のGoogle資格情報を使わない。権限不足なら未実施。
- fake APIによるsync UI/engine: 予定/ToDo create/update/delete、安定ID、ETag/412、競合preview one-use、selected dirty、OutcomeUnknown、復旧/再同期、calendar/account binding、誤calendar拒否、timeout/cancel、SDK retry制約。既存Google accountを認証しない。fakeがUIに接続できない場合はproduction service testのみ、UI実行は未実施。
- 同期完了後にapp settings/refreshが失敗しても結果が失敗で上書きされず、再同期や破壊操作を誤誘導しないこと。同期センター local mutation後のrefresh失敗・再読込、diagnostics privacy sentinelを画面/DB/共有用formatterに確認。安全な案内は維持し、例外生文/token/title/body/path/CRLFを意図せず露出させない。

## W3 — GUI・操作性・通知の実機受入（合成profileのみ）
- WINDOWS_ACCEPTANCE.mdの各項目を実際に操作またはUI automationで検証。GUIアクセス不可なら未実施とし、画像/動画を見ていないのに成功としない。UI automation harnessがない場合は既存手段を優先し、不必要な新依存やproduction test hookを追加しない。ユーザーの操作が必要なものはまとめて提示。
- 起動/終了/最小化/最大化、二重起動・tray/IPC、通知/音声・ポップアップ、snooze期限・再起動・再送保留、shutdown/drain/cancel、起動途中終了、設定永続化。OS通知設定やユーザー設定の無断変更禁止。
- 月/週/日/年など実際にサポートする表示、画面幅960/1180/1600 DIP、DPI 100/150/200%、複数monitor、high contrast、IME、keyboard/UIA、focus/selection、月表示drag捕捉後hit領域外移動。設定変更は隔離profile内のみ。実在しない機能を合格対象にしない。
- 予定/ToDo新規・編集・削除・移動・複製・undo、終日、時間帯/DST overlap/gap、繰り返し例外、This-and-following/RDATE split、検索（201件以上、page/語変更/年・view変更/取消、日付境界、日本語）、10k-work部分表示警告、CSV/ICS/旧FavSchedule preview・取消・不正/変更時拒否・部分取込承認・保存後warning。旧設定sidecarと明示Pull副作用の説明を確認。実ファイル/実予定は禁止。
- 代表的な操作で体感遅延やfreezeを確認。既存合成benchmarksを必要な場合だけ実測（機器/条件/結果/再現性記録、Cloudの測定結果と直接同一視しない）。UI変更時は代表画面/サイズ/アクセシビリティの再確認。無関係な外観変更禁止。

## W4 — Windows配布物検証
- 既存publishディレクトリを上書きしないため、FDD/SCDはそれぞれ独立した新規隔離checkout/worktreeで実行。実際のscripts/publish-release.ps1は -SelfContained switchのみ、出力はrepository root/publish。架空のOutputPath等の引数を使わない。pwsh 7で .\scripts\tests\Test-ReleaseLicenseMetadata.ps1、.\scripts\publish-release.ps1、別隔離copyで .\scripts\publish-release.ps1 -SelfContained を実施。ネット取得/SDK/pack要件を事前確認。既存成果物保全。
- manifest、SHA256SUMS、全payload/relative path/hash/重複、NuGet license/notice、実runtime pack、FDD外部runtime要件・SCD同梱runtime、exe/dll/runtimeconfig、secret/token/user DB混入なしを照合。Cloud hashとWindows生成のhashが一致すると仮定しない。両成果物を合成profileで起動し、FDD/SCDを区別して記録。未署名の警告やアプリLICENSE未宣言を隠さない。公開/署名/通常profileへの導入禁止。
- 依存変更なしなら9L/9Kの公式feed照合を日時付きで再利用し、必要な現行確認のみ。依存更新は別承認。生成バイナリ・ログ・DBをGitへcommitしない。

## W5 — 修正・再検証
W1〜W4で発見した不具合を、重要度、再現条件、実証/候補、データ保全への影響、Cloud/Windows環境依存で分類。P0/P1と同期/復元/データ保全の重大不具合を優先、最小修正。無関係な再設計や仕様変更なし。TDD/対象regression、Superpowers独立diff review、実際に変更した最終コードでWindows Release build＋全自動test、関連GUI/restore/DPAPI再試験、配布物に関係する変更ならFDD/SCD再発行。必要に応じてLinux Core互換を確認するがCloud全監査を繰返さない。未再現候補I-044、低優先I-052を無断で大規模対応しない。失敗を残したまま完了を主張しない。

## W6 — 結果・次段階判定
- docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.mdを作成し、WINDOWS_ACCEPTANCE.md、PROJECT_STATUS.md、ISSUE_REGISTER.csv、AUDIT_COVERAGE_CURRENT.csv、INDEPENDENT_REVIEW_COVERAGE.csv、TEST_CLASSIFICATION.csvを必要な差分だけ更新。歴史記録を保全。最終製品コードSHA、テスト/配布SHA、文書SHA、OS/runtime/SDK、全自動test project別pass/fail/skip、手動/GUI実施と未実施、証拠（合成データのみの安全な記録）、指摘・修正・回帰結果、モデル/Superpowers、制約を明示。台帳は現tracked inventoryと整合。新規差分の独立確認を記録。
- すべてのWindows必須項目が実証され重大指摘なしなら「合成profile Windows受入完了・ChatGPTレビュー待ち」とする。未達なら具体的blockerと一括で必要なユーザー操作を示す。実運用への移行、実OAuth/Calendar、既存ユーザーDBのバックアップ/移行、通常profileでの起動、main反映、公開配布は別承認待ち。通常利用開始を勝手に行わない。
- 変更を個別commit [skip ci]、renewal/developのみに非force push（remote divergedなら無断上書き禁止）。remote HEAD、main/候補/指示書不変、Actions push履歴、作業tree cleanを確認。日本語で結果を簡潔に報告しChatGPTレビュー待ちで停止する。
