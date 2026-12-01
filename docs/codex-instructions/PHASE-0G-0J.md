# Phase 0G～0J：信頼性・セキュリティ・全ファイル監査完結・刷新設計統合

COMMON.mdを適用。ユーザーの指示により0G、0H、0I、0Jを連続実施し、途中確認を求めず最後にまとめて報告する。原則GPT-6 Luna・軽、必要時のみ中。自らモデルを選択/確認できない場合はユーザー設定に従い、断定しない。重複調査・不要な実行を避ける。

## 1. 基準と重要な残課題

開発ブランチ renewal/develop、直近成果 1dc6a5039d2413c5ba7c30a03f08cf99cb248cc2、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時に実際のリモートSHA・作業ツリー・AGENTS.mdを確認。指示書ブランチは参照のみ。
前回までの成果は docs/renewal を参照。基準mainの監査対象282ファイル中、190未調査、92部分調査、全観点の完了0。問題台帳は21件（高4、中14、低3）。これらは全監査の完了を意味しない。
ChatGPTの再レビューでは、UIの主要実装であるMainWindow.xaml.cs、MonthEventLayer.cs、各種画面操作partial等も未調査の一覧に残っていた。テスト128ファイルの分類は集計のみでファイル単位の根拠がない。0Iで必ず補完する。前回の検索プローブはFTS5 unicode61の単純な英単語検索とLIKE比較のみ。アプリ性能・日本語部分一致・trigram・index更新コストの実証とは扱わない。
0A～0Fの静的調査を活用し、未確認の観点を中心に1回の読解で関連領域をまとめて評価する。作業制限で完了できないときはチェックポイントを保存し、未完了のファイル・観点を明示。数合わせで監査完了としない。

## 2. Phase 0G：通知・常駐・起動終了・状態管理

App.xaml/.cs、ApplicationStartupService、ReminderNotificationService、IReminderNotifierと各Notifier、通知履歴/スヌーズ/設定モデル・画面・ViewModel、トレイ、WindowPlacement、ApplicationInteractionGuard、AsyncOperationGate、AsyncRelayCommandと関連テストを確認。
- 起動順序、設定/DB読込み失敗、初期化途中の例外、二重起動、フォアグラウンド復帰、ウィンドウ位置、トレイ終了・OS終了・強制終了、バックグラウンド同期/通知/設定保存の停止・排他・リソース解放。
- 通知の対象・時刻・時刻変更・DST・端末スリープ/復帰・長時間停止・起動時追いつき、重複配送、未配送、スヌーズ、完了ToDo、予定変更/削除、複数通知、通知の永続化と履歴、配送成功と永続記録の境界。既存のgrace、再通知、失敗隔離、maintenance pauseを確認。
- Dispatcher/スレッド、Timer再入、async void、キャンセル伝播、fire-and-forgetの例外、イベント購読解除、DI lifetime、HTTP/SQLite/Windowsリソース破棄。通知以外の共通基盤の不備も台帳化する。
- 現行の保護策を尊重し、TimeProviderまたはclock抽象化、純.NETの通知判定、Windows配送adapter、永続通知状態、有限再試行と障害診断、明示的なライフサイクル管理を比較・提案。OS通知のexactly-onceを保証できるとは断定しない。
成果：LIFECYCLE_REMINDER_AUDIT.md。状態遷移、既存対策、故障ケース、実行可能なテストとWindows確認計画。

## 3. Phase 0H：セキュリティ・依存関係・配布

アプリ内のデータフローと信頼境界を整理し、実データ・資格情報を使わずコードを確認する。
- ProtectedFileDataStore、OAuth JSON/DPAPI、認証・再認証・アカウント切替・scope・トークン削除、ローカルDB/バックアップ/診断ログの個人情報、ACL・平文・保持期間・消去・エクスポート。既存I-007/I-008/I-017の追加調査。
- 外部入力（Googleイベント、CSV、ZIP、設定、URL、ファイル、祝日CSV）、SQL/FTS式、パス・巨大データ・破損・不正文字列・CSV式注入・外部リンクの安全性。実装が持つ対策と不足を区別する。破壊的payloadや実アカウントを用いない。
- .gitignore、配布スクリプト、CI設定、プロジェクトファイル、依存パッケージとライセンス、SDK/runtimeサポート、供給網、不要な配布物/シークレット混入。公開リポジトリに機密値を記録しない。GitHub Actionsを起動しない。
- 0Aでsolution単位の脆弱性CLIが内部例外だったため、同じコマンドを反復しない。Microsoft公式NuGet Audit文書を参照し、SDK10のdotnet package list --project <csproj> --vulnerable --include-transitive --format json等のプロジェクト単位の診断を試す。必要ならEnableWindowsTargetingをコマンド/一時環境で適用し、復元時のNuGetAudit=true/NuGetAuditMode=allとNU1900/NU1905等の取得失敗警告を確認する。project.assets.jsonの解決済み直接/推移依存のID/version/targetを一覧化し、取得可能な公式advisory情報と照合する。ネットワーク等で判定不可なら未確認と明記する。小さなprobeの成功だけで本solutionを安全と判断しない。パッケージ更新・設定変更は今回禁止。
- SDK 9のEOLを踏まえ、.NET 10 LTSのサポート中patchを採用する移行計画を提案。インストール済み10.0.101を最新と仮定しない。公式配布・サポート情報を確認し、Cloud再現性とWindows配布要件を整理する。
参考資料（確認できる範囲で関連節のみ）：
https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages
https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-package-list
https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-restore
https://learn.microsoft.com/en-us/nuget/reference/nuget-config-file
https://learn.microsoft.com/en-us/lifecycle/products/microsoft-net-and-net-core
https://learn.microsoft.com/en-us/dotnet/desktop/wpf/app-development/application-management-overview
成果：SECURITY_DEPENDENCY_AUDIT.md、必要なら依存一覧CSV（秘密を含めない）。脆弱性は確認済み/未確認、直接/推移依存、重要度、advisory、対策候補を区別する。

## 4. Phase 0I：全ファイルの監査とテスト品質

ここがPhase 0の網羅性確保の最重要作業。既存AUDIT_COVERAGE.csvの全282パスを基準mainのgit ls-filesまたはtreeと照合し、重複・欠落を防ぐ。190未調査のファイルを実際に開いて内容を確認し、92部分調査の残観点も確認する。テスト・設定・データ・ドキュメントも種類に応じた観点で監査する。開発で追加したdocs/renewal、Cloudスクリプト等は別集計で内容・再現性をレビューする。
- ファイル単位で責務、呼出し元/依存、状態管理、エラー経路、境界条件、並行性、セキュリティ、回帰リスク、保守性、関連テスト等の適用可能な観点を確認。非該当は理由を簡潔に記録。内容未確認・一部確認のファイルを完了にしない。全行を理解したと根拠なく主張しない。
- 特に0E/0Fで未調査だったMainWindow.xaml.cs、MonthEventLayer、MainWindow partial、各ViewModel/dialog/command、設定/祝日/レイアウト・表示ヘルパーを実際に確認する。月/週/日切替、ナビ、drag/drop、IME、編集・Undo、複数選択、同期/通知表示、操作中のUIブロック、フォーカス、日付境界、キャッシュ・並行更新。UI_UX_AUDIT.md、SEARCH_PERFORMANCE_AUDIT.md等の所見を必要に応じて追補。
- 小さな型・データ・文書はまとめて確認可。ただしファイル単位の記録を残す。過去の調査根拠を再利用できる場合は参照し、再読を最小化する。
- 既存テスト128ファイルを実際に開いて、テスト名だけでなく代表fixture・assertion・依存を確認。TEST_CLASSIFICATION.csvをファイル単位に修正し、A=独立可能な動作、B=依存分離で移行可、C=Windows限定、D=ソース構造検証、E=その他/未確定（混在可）を根拠・移行先と共に記録する。テスト数の集計方法を明示し、ファイル数とtest case数を混同しない。
- 実際の契約挙動を検証するテスト、文字列/構造を確認するテスト、重複、脆弱なmock、例外・境界・競合・異常終了・障害注入の不足を評価する。既存Windowsテストを削除する方針にはしない。
- 重要な回帰ケースを要求/課題IDと対応させ、Core/Application/InfrastructureのLinux runnable test、fake HTTP/temp SQLite/clock、Windows専用テストと手動UI受入れに分ける。実行不能な現行テストを同じ理由で再試行しない。既存コードの直接実行が合理的に可能な一時probeのみ可。コードを写した模擬実験を本体テストとして扱わない。
成果：TEST_AUDIT.md、ファイル単位TEST_CLASSIFICATION.csv、AUDIT_COVERAGE.csv、ISSUE_REGISTER.csv、関連する既存監査文書の追補。静的監査と実行検証を別々に集計する。
静的全面監査の目標は282/282。達成できなければ0Iを未完了とし、残ファイルの優先順・再開点を示す。Windows実機確認ができないこと自体を静的監査未完了の理由にはしない。

## 5. Phase 0J：監査結果統合・刷新設計

0G～0Iを踏まえ、0A～0Fの結論と矛盾を解消。重大リスクが残る場合は優先度を見直す。0Iが未完了なら統合案を暫定版とし、実装開始可能とは判断しない。以下を成果としてまとめる。
- 現行機能一覧と維持すべき契約・変更候補。FavGCalScheduler互換、予定/ToDoタグ、複数日、祝日、既存UI高速操作、同期・通知・バックアップ・CSV、繰り返し編集の正式サポート範囲を明確にする。機能削除やGoogle Tasksへの変更を勝手に決定しない。
- WPF/.NET 10 LTS維持を第一候補とし、段階刷新/ゼロベース並行実装を比較。実コードと既存テストから再利用・置換・廃止候補を具体化。単に巨大クラスをpartial分割するのではなく依存と責務を分離する。Core/Application/Infrastructure/App/Core.Tests/Windows.Tests等の最小限の構成、依存方向、TFM、DI/テスト境界を提案。実際にLinux上でCoreを動作検証できる構成を必須とする。
- 最優先の実装バッチはCloudテスト基盤と.NET 10移行、既存契約の固定。安全に小さく分離し、現行機能を保持する。後続のDB移行・同期エンジン改善を可能にする順序を決める。データ消失リスクの高い修正を後回しにしない。
- DB：schema version、非破壊移行、バックアップ/復元、remote identityの一意性、旧データの曖昧な関連付けの隔離、永続Outbox、操作とイベントの同一transaction、同期snapshotと3-way merge、ETag、安定IDと応答喪失/409/404/410/412の扱い。既存CAS・dirty保護・syncToken対策を再利用する。データ移行時にGoogleへ破壊的同期を行わない。段階切替とrollback計画。
- UI：既存の高速な月表示・操作を保持しつつ、レイアウトと画面状態をゼロベースで再検討。予定編集/ToDo/統合検索/同期センター/通知/設定、ダーク・高DPI・キーボード・IME・アクセシビリティ、操作回数削減。単なる配色変更にとどめない。実Windows検証は別ゲート。
- 検索：日本語の部分一致を維持できるFTS5 trigram/短語fallback/正規化案、繰り返し例外の正しい扱い、無限系列の全期間検索仕様、cancel/data paging、測定条件と性能目標。FTSの効果は実測と仕様一致で評価し、前回英単語のprobeをアプリの速度保証にしない。
- 通知/常駐/セキュリティ・依存更新・診断・配布を統合。公式資料/OSS比較結果の採否、ライセンス、未確認事項を整理する。未検証を完了とみなさない。
- Phase 1以降の工程を関連する複数ステップ単位にまとめ、依存関係、変更対象、受入条件、移行とrollback、Cloud検証、Windowsゲート、課題ID、実装順を明示する。各バッチは安全にコミット可能な単位を内包し、ユーザーの確認回数を削減する。実装の許可はChatGPTの次の指示を待つ。
成果：RENEWAL_ARCHITECTURE.md、IMPLEMENTATION_PLAN.md（必要に応じて既存ROADMAP/FEATURE_INVENTORY/DECISION_LOGを更新）、要求・課題・検証の追跡表。重複文書は避ける。

## 6. 許可範囲・完了判定・報告

今回は0G～0Jの監査・設計・管理文書のみ変更可。一時領域の安全な合成probe、読み取り診断は可。アプリ・既存テスト・UI・DBスキーマ・依存関係・ワークフローの変更は禁止。実アカウント・実ユーザーDB・Googleへの書込み禁止。
各Phase終了時に成果と進捗を記録し、途中確認なしで次へ。作業制限で中断する場合は安全な成果を保存。最後に監査一覧と基準treeの一致、分類CSVのファイル単位整合、課題ID、文書間の矛盾、git diff --check、差分レビューを確認。renewal/developへコミット・Push（[skip ci]、可能ならci.skip、Actions明示起動なし）、リモートSHA確認。
Phase 0完了条件：基準ソースの静的全面監査、各Phaseの指摘と設計・検証計画、ファイル単位テスト分類、統合ロードマップが整合していること。動作/性能/Windows/脆弱性の未確認は独立して明記し、実装・リリース時の必須ゲートを定義する。全面監査未達ならPhase 0未完了。資料の追加だけで完了としない。
報告は、0G/0H/0I/0Jの完了可否、静的監査の分母/未調査/部分/完了、重大指摘と根拠、新規課題数、依存脆弱性判定、テスト分類、推奨刷新構成と次の実装バッチ、実行検証/未確認、変更文書、コミット・Pushを日本語で簡潔に。次Phaseの実装には進まず停止する。
