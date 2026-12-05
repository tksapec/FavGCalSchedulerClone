# Phase 10B — 現在のWindowsアカウントでの受入試験（一括指示）

## 目的・優先指示
ユーザーは「テスト環境の作成は不要です、私のアカウント上(今操作しているアカウント)でテストしてください」と明示した。別Windowsアカウント、VM、Windows Sandboxの作成を要求しない。現在のWindowsアカウント、現在のGUIセッション、既存のSDK/worktreeを利用する。Phase 10/10Aの別profile必須条件は本指示で置換する。ただし実ユーザーデータ/認証情報の利用や破壊的操作の許可とは解釈しない。合成fixture用一時ディレクトリとテストプロセスの論理的分離は維持する。
- 対象 repository tksapec/FavGCalSchedulerClone、renewal/develop @ 144173e9626957d77731919adb8234a4451de19b。配布修正 cad4aef4b42df511cf912a9d8bad0991f5df102d。main ec1ebc34f290ef42844c4c852f7da2057bd3255a、候補 b8a56a02505efeaa06d9dd1b16f841e073eff803、指示書branchは参照専用。
- COMMON.md、AGENTS.md等、PHASE-10-WINDOWS-ACCEPTANCE-AND-LOCAL-HANDOFF.md、PHASE-10A-WINDOWS-ENVIRONMENT-AND-RESUME.md、docs/renewal/PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.md、各台帳を確認。W1〜W6の品質項目を維持する。本指示と旧隔離条件が矛盾する場合は本指示優先。
- GPT-6 Luna・低（軽）原則、必要時のみ中。サブエージェントも同制限、ユーザーの最新許可/禁止指示を優先。他/上位モデルは明示許可時のみ。Superpowersの実体を確認し、systematic-debugging、TDD、requesting/receiving-code-review、verification-before-completion、executing-plans等を適用。モデル/スキル/独立担当が確認できない場合は明記。
- 既存アプリ・本番AppData・通常設定・実DB・OAuth秘密/tokenに触れない。既存プロセスを終了、停止、アクティブ化、入力操作しない。実Google API/OAuth接続禁止。main/候補/指示書変更、PR/merge、公開/署名/release、Actions、force push、破壊的reset/clean、無断の依存/TFM/schema更新禁止。[skip ci]、push前workflow条件確認。通常profileのACL変更、管理者昇格、グローバル環境変数/システム設定変更、既存AppDataの移動/リネーム/バックアップからの上書き禁止。

## B0 — 現状確認と先行可能な自動テスト
- 前回worktree、git status、remote HEAD、既存差分、現在のWindows user/session、SDK 10.0.404専用配置、pwsh 7.7.0、WindowsDesktop runtime、既存の配布成果物を確認。SDK再導入・全監査の繰返し不要。既存processの存在は確認のみ、実データ内容は読まない。
- すべてのテストproject・fixtureを、AppPaths、直書きAppData、SpecialFolder、ログ、設定、backup、DPAPI、named mutex/pipe、Google/HTTP、process起動、外部パスへのアクセスの観点から調査し、合成専用temp rootを使用し本番経路に到達しないテストを先行実行する。Core 544基準。Windows-targetedテストも安全なものから実行。名前やproject分類だけで安全とみなさない。全suiteの実行を無条件に許可するわけではない。危険なcallsiteを特定しB1の最小対策後に残りを実行。
- NU1510警告2件の対象package/projectと理由を確認し記録。依存参照を無断削除しない。前回の配布fixture、FDD/SCD実発行/全hash照合、I-060独立レビューは同一成果SHAなら再利用可。最新変更に必要な検証のみ実施。

## B1 — 同一アカウント内のテストプロセスの論理分離
静的確認済み: App/Services/AppPaths.cs は ApplicationData/FavGCalSchedulerClone と LocalApplicationData/FavGCalSchedulerClone を静的に初期化。App/App.xaml.cs OnStartupは Local\\FavGCalSchedulerClone.SingleInstance mutexを先に取得、GetActivationPipeNameはuser SID/session IDに依存。同一アカウント/sessionの通常版へactivationを送る危険がある。単なるworktree、APPDATA環境変数変更、別exe名のみでは安全としない。
- まず既存のテスト注入機構を利用。必要ならテスト用起動/fixtureに限った最小の明示opt-inのパス・instance identity注入点を追加する。通常起動時の既存パス、mutex/pipe、設定・DB・認証方式、既存アプリの挙動は完全に維持。別アカウント/VM/システム構成の新設は行わない。テスト専用の一時データroot（合成DB/設定/ログ/配置/祝日/backup等）を用意することは可。
- 受入試験用の明示起動オプションまたはtest-only harnessを選定し、設計判断を記録。通常の製品動作を変えないテスト専用実装を優先する。パスの解決・妥当性確認とinstance namespaceの選択を、AppPaths静的初期化、mutex/IPC接続、DI、logger、DB初期化、holiday読込、timer開始より前に完了。不正/空/欠落/既存本番rootと同一/親子/alias/junction/symlink等の危険な指定はfail closed。テストモードで通常パスへfallbackしない。専用新規rootを生成し、一意の識別子をmutex/pipe等に適用。2つの同一テストinstanceはテスト版同士のみactivation、通常版への接続禁止。テストモードが本番設定を読み込まない・実APIに接続しないことを確認。GUI上にテスト版と明確に識別できる表示を設ける場合はテストモードに限定。
- 全データ経路のcallsiteを確認。AppPaths以外の直接パス、バックアップ復元journal/lease、ログ、音声、通知、cookie/認証、外部ファイル出力、設定dialog、token削除等も含む。テストプロセスに実OAuthファイルを渡さず、実Google client生成をtest-only fake/拒否gateで遮断。自動同期・手動同期・認証・calendar reload・通知関連Google操作などすべての入口を確認。テスト目的のDPAPIは合成secret専用、CurrentUserの同一profile成功を確認し、別user拒否は今回未実施と記録。
- テスト分離の安全性を起動前に検証。通常mode既存パス/identity互換、テストroot内の全パス、危険root/無効引数拒否、テストnamespace、実Google呼出0、通常版をactivationしないことを合成テストで確認。既存AppDataの内容読取りや書込みを試験に使わず、通常版へのアクセスなしをテスト・path trace等で確認。テスト用processだけを操作・終了。製品コード変更が必要なら最小限、理由・diff・独立レビュー・回帰を記録。安全性を立証できない入口は実行せず具体的理由を残し、他の安全な作業を継続。

## B2 — Windows受入試験の連続実施
- B0/B1安全確認後、W1全Windows自動test、Debug/Release restore crash probe、W2 SQLite/ACL/DPAPI/同期境界、W3 WPF GUI/予定/ToDo/検索/編集/drag/recurrence/DST/通知/終了/IPC/取込/エラーprivacy、W4 FDD/SCD起動を同一Windowsアカウントで実施。合成データ・テスト用プロセスのみ。OS全体のDPI、時刻、通知設定等を無断変更しない。現在の画面条件でできる試験を優先し、別条件が必要ならユーザー操作を最後にまとめる。GUI自動操作はテスト版ウィンドウのPID/instanceを確認して行う。通常アプリのウィンドウには入力しない。
- 自動テストは実際のWindows runtime実行、TRX、pass/fail/skip、project別結果を記録。Cloud compile、source assertions、合成service test、実GUI試験を区別。Phase 9LのI-058/059/043等回帰も確認。前回配布物を起動する場合もテスト分離が成立することを確認。専用test build/harnessで起動した場合は通常配布物そのものの起動確認と区別し、通常modeで確認できない項目を明示。製品コードや配布に影響する変更後は隔離FDD/SCD再発行・manifest/hash/license検証。
- 発見した不具合は原因調査→最小修正→対象回帰→独立差分レビュー→必要な全test/build/再発行。失敗/skipの隠蔽禁止。既存app停止や別アカウント作成を作業継続の必須条件にしない。未実施項目は理由/影響/代替証拠を記録。重大リスク時のみ該当操作停止、他作業は続行。

## B3 — 報告とGit
- W0の旧別profile必須条件を更新し、実際の同一アカウント内分離の設計・実証・限界を PHASE_10_WINDOWS_ACCEPTANCE_RESULTS.md、WINDOWS_ACCEPTANCE.md、PROJECT_STATUS.md、ISSUE_REGISTER.csv、監査/独立レビュー/テスト台帳に記録。新規変更の独立レビュー、テスト/配布SHA、未実施項目、NU1510対象を明示。実データ/secret/ログ/DB/生成物はcommitしない。
- renewal/developのみ非force commit/push、[skip ci]、remote HEAD・他branch不変・Actions実行履歴・clean確認。B0〜B3を可能な限り連続実施し、ユーザーに別Windowsアカウント/VM準備を再要求しない。実運用への移行、既存データ移行、通常版起動、実OAuth/Calendar、main反映は別承認。完了後ChatGPTレビュー待ちで停止。
