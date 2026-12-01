# Phase 0C～0F：データ基盤・日時/ToDo・UI/UX・検索/性能の一括監査

COMMON.mdを適用。ユーザーの新しい指示により、今回は0C、0D、0E、0Fを連続実施し、各Phaseの途中でユーザー確認を求めず、最後にまとめて報告する。共通指示の「指定Phaseのみ」はこの4Phaseを指す。原則GPT-6 Luna・軽。必要時のみ中、上位モデルは明示許可なしに使用しない。既存監査・OSS調査・テストを再利用し、同一ファイルを領域別に何度も読み直さない。

## 1. 基準と進め方
- 開発ブランチ renewal/develop、直近成果 8005293ec0cde846551fb89da83c43996fed4f4e、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時に実際のリモートSHAと作業ツリーを確認。指示書は参照のみ。
- GitHub上でChatGPTが確認した基準mainのblob数は282、AUDIT_COVERAGE.csvも282行（ヘッダー除く）、全パス一致。未調査243、部分調査39、全監査完了0。BASELINE.mdの293という件数は集計範囲・基準を照合して説明する。旧結果を無根拠に変更しない。
- 0AのTEST_CLASSIFICATION.csvは集計のみ。ファイル単位分類の不足は0Iで補完する。PLATFORM_INDEPENDENCE.mdの構成・プロジェクト数は設計段階で整合させる（0Bで修正済みなら再修正不要）。
- 0Bの同期リスク・既存保護策を前提にデータ設計を評価。LoadRemoteDeltaAsyncが全ページ取得後に計画・適用する経路と、PullRemoteEventsAsyncがページごとに適用する経路は明確に区別する。
- 4領域の担当範囲を先にAUDIT_COVERAGE.csvで整理し、関連ファイルの調査をまとめて行う。根拠、確認観点、残存観点を残す。作業制限に達した場合は進捗を保存し、未完了のPhase・ファイル・再開箇所を記録する。未調査を監査完了としない。

## 2. Phase 0C：DB・データ保護・バックアップ
CalendarRepository、AtomicWriter、TagAtomicWriter、Repository interface、BackupService、AppPaths、設定保存、CSV/import/export、UndoService、復元・maintenance・bulk operation関連処理とテストを監査。
- スキーマ、主キー/NULL/一意制約、同一Google IDの異なるカレンダー/アカウント、繰り返し親/例外の参照整合性、重複・孤児・tombstone、論理削除、UTC ticksと終日、移行の冪等性・旧DB互換性。
- SQL・パラメータ・index・query plan、WAL/接続プール、書込み競合/locking/busy timeout、トランザクション境界、CAS、atomic bulk・undo・syncTokenとOutbox導入時の原子性。
- backup/restoreの整合スナップショット、WAL、破損・不正ZIP/path traversal・巨大展開、事前検証、復元途中の失敗・ロールバック、旧DB移行、復元後の同期ID/トークン・通知・設定、クラッシュ/容量不足/権限不足。
- CSV/FavGCalScheduler移行の重複、日付・文字コード・改行・引用符・タグ・インポートの原子性、CSV式注入（詳細セキュリティは0H）、一括操作のプレビュー・undo・復元性。
- 現行強化と新スキーマの比較、account/calendar/event/operationのキー、同期基準snapshot、永続Outbox、versioned migration、旧DBの非破壊移行・重複隔離/ユーザー確認、検証とロールバックを提案する。実データの重複を確認したと主張しない。

成果：DATA_AUDIT.md。データモデル・トランザクション・移行/復元の検証計画を含む。

## 3. Phase 0D：日時・繰り返し・ToDo
CalendarEvent等モデル、GoogleEventMapper、GoogleCalendarTimeZone、RecurrenceExpansionService/RuleHelper/SetExpander、MainViewModel.Recurrence/EventEditing/Todo/Tags、TodoEditorDialog/ScheduleEditorDialog、TagService、TodoReminderPolicy等を監査（同期済み範囲を再監査しない）。
- 終日の日付と排他的終了日、時刻付きイベントの瞬間と現地時刻、IANA/Windows TZ、DSTの欠落/重複、月末・うるう年・深夜・複数日・日付変更線、表示TZと元TZの保存。
- RFC5545/Google仕様に沿ったRRULE/RDATE/EXDATE/RECURRENCE-ID/COUNT/UNTIL/BY*、開始・終了・duration、例外の移動/削除・元の開始時刻、シリーズ分割・全体編集、無限展開防止、不正/非対応ルールの保持、Ical.Net利用範囲と独自実装の重複。既存テストにあるケースと不足を整理。
- ToDoのタグ互換（#todoA56%等）、優先度なし、0～100%、完了/再開、件名/説明のタグ保持、期限なし/期限日、表示フィルタ、通知と通常予定の差、同期・複製・Undo・CSV移行。Google Tasks APIへの移行を前提としない。既存タグ互換を優先し、必要なら別方式との比較を行う。
- README上の仕様対象外と内部実装を区別し、実際の操作可能範囲、維持すべき互換性、正式サポートを追加する場合の条件を整理する。
成果：EVENT_TODO_AUDIT.md。日時/繰り返しの契約、境界条件表、ToDoの改善案、検証計画。

## 4. Phase 0E：UI/UXの全面監査と再設計案
MainWindow.xaml/.csとpartial、MonthEventLayer、ViewModels、Views/Dialogs、Commands、WindowPlacement等の画面・操作・状態遷移を確認。既存のキーボードや操作性を壊さない。
- 月/週/日・一覧・検索・ToDo・同期センター・通知・設定の現行情報設計、操作の発見性、画面遷移、入力/編集・ドラッグ・複製・Undo・一括編集・日付移動、閉じる/キャンセル・未保存変更保護。
- 月表示の予定密度と複数日予定、表示しきれない予定の展開、週/日の時間軸、選択・フォーカス、今日に戻る設定、検索結果から元予定への遷移。既存FavGCalScheduler風の高速操作は維持対象。
- 同期中/未同期/失敗/競合/オフライン/認証切れを明確に区別し、バックグラウンド動作を妨げない通知、エラーの復旧導線、破壊的操作の確認、状態の一貫性。
- キーボード操作、ショートカット競合、IME確定、フォーカス復元、スクリーンリーダー/UI Automation、色だけに依存しない状態表現、ハイコントラスト、DPI 100/125/150/200%、最小ウィンドウ、マルチモニター、ライト/ダーク。
- 既存WPF UIを刷新する案と、画面構成をゼロベース再設計する案を比較。WPF維持を初期候補とし、WinUI/Avalonia等の技術変更は明確なメリット・移行リスクがある場合のみ比較。テーマ/共通コントロールライブラリ導入は必要性と保守性・ライセンス・依存を評価。見た目だけの刷新を避ける。
- 推奨画面のワイヤーフレームをMarkdown/テキストで作成。メイン画面（カレンダー、日程/ToDo、ナビ、検索、同期状態）、予定・ToDo編集、統合検索、同期センターを最低限含める。狭幅/標準/広幅の配置、キーボード操作と主要ユーザーフロー、空/読込中/エラー/競合状態、現行からの移行方針を示す。新規機能候補は効果・コスト・優先度で整理する。
- 実機画面や画面キャプチャを確認できないCloud環境では、XAML/コードからの静的評価と提案に限定。実表示、DPI、操作性を実測確認済みとしない。Windowsでの確認手順を残す。
成果：UI_UX_AUDIT.md、UI_DESIGN_PROPOSAL.md。不要な画像生成・実装は行わない。

## 5. Phase 0F：検索・パフォーマンス
MainViewModel.Search/CalendarNavigation、SearchDialog/EventListDialog、EventSearchOptions、CalendarRepositoryのquery、RecurrenceExpansionService、キャッシュ・prefetch・month layout・コレクション更新、関連テストを監査。
- 現行検索の年/全期間/期間/カレンダー/種別の意味、非表示カレンダー、検索対象フィールド、繰り返し例外、検索結果と実イベントの一致、並行検索・キャンセル・結果の世代管理・IME・選択維持。
- 1900～2100年固定範囲と無限繰り返しの扱い、全件展開を避ける計画、DB候補抽出と例外展開の順序、AND/OR/除外・タグ・優先度・進捗・場所等の絞り込み、日本語NFKC・全角半角・かな・英数字の表記揺れと誤一致。原文は変えず検索用正規化を行う案を検討。
- SQLite FTS5 unicode61/trigram、既存Contains/LIKE、1～2文字検索のfallback、SQLの安全性、インデックス同期/再構築・移行、繰り返し例外の独立した検索、検索結果のページング・仮想化・debounce・CancellationTokenの伝播。FTS5採用を無条件に決めず、実際のSQLite providerで利用可否を確認する計画を立てる。
- 起動、月移動、キャッシュ無効化、繰り返し展開、SQLite I/O、WPFレイアウト・仮想化、同期中のUI応答、メモリ増加・リソース解放を評価。既存の高速化コードと回帰試験を尊重する。
- 可能な範囲で合成データ（1千/1万/10万件など）による比較プローブを一時領域で実施。現行SQL/候補抽出と検索案を比較する場合は、データ分布、DB/SQLite版、実行条件、反復回数、時間・メモリ、query planを記録する。別SQLite実装の結果を本番providerの結果としない。現行アプリを実行できない場合はアプリ性能の実測とは扱わず、計画と制約を記録。目標値は暫定として測定条件・妥当性を明記する。
成果：SEARCH_PERFORMANCE_AUDIT.md。検索仕様と比較案、推奨アーキテクチャ、測定結果（可能な場合）と受入基準案。

## 6. 公式資料・類似OSS
ChatGPTが確認した参照候補を利用し、対象コードに関係する箇所だけ参照する。URL、確認日、該当箇所、ライセンス（OSS）と採否の根拠を記録。外部アクセス制約は明記する。コード転用は禁止。
- SQLite: https://www.sqlite.org/pragma.html / https://www.sqlite.org/backup.html / https://www.sqlite.org/wal.html / https://www.sqlite.org/fts5.html
- iCalendar: https://www.rfc-editor.org/rfc/rfc5545.html
- WPF: https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/optimizing-performance-controls / https://learn.microsoft.com/en-us/dotnet/desktop/wpf/controls/ui-automation-of-a-wpf-custom-control / https://learn.microsoft.com/en-us/dotnet/framework/ui-automation/accessibility-best-practices
- KOrganizer: https://github.com/KDE/korganizer （予定/ToDo/検索/表示）
- WPF UI: https://github.com/lepoco/wpfui （テーマ、共通UI）
- Ical.Net: https://github.com/ical-org/ical.net （現行依存の仕様・挙動）
- 0Bで取得したgdata-provider/WinDozCal資料は必要範囲のみ再利用。WinDozCalの未完成Google providerを完成実装とみなさない。
関連するOSSの実装または公式機能説明を少なくとも2件比較し、機能説明とコード確認を区別する。OSSを丸ごと読み直さない。

## 7. 管理・検証・完了
docs/renewalの既存台帳・監査範囲・進捗・ロードマップ・判断記録を更新する。個別監査文書にはコード位置、根拠、既存対策、リスク、改善案、検証計画。I-005、I-009～I-011、I-014/I-015等を再評価し重複登録しない。新指摘は優先度・確認済み挙動/潜在リスク/改善提案・実行検証有無を区別する。4Phaseの各完了可否を個別に記録し、残る監査範囲を0G～0Jへ明確に引き継ぐ。
今回は管理・監査・設計文書のみ変更可。一時領域の合成プローブは可。アプリコード、既存テスト、スキーマ、依存関係、UI実装を変更しない。既知のWindows依存テスト失敗を再実行しない。実ユーザーDB・OAuth・Google API実データを使わない。
各Phaseの終了時点で文書を更新してチェックポイントを残すが、ユーザーの応答待ちで停止せず次の指定Phaseへ進む。最後にCSVの一意ID/カバレッジパス・文書の整合・git diff --checkと差分レビューを実施。renewal/developへコミット・Push（[skip ci]と可能ならci.skip、Actionsの明示起動禁止）、リモートSHA確認。作業制限で中断したときも安全な成果だけ保存し、残工程を明示する。
報告は各Phaseの完了可否、監査進捗（分母/未調査/部分/完了）、重要指摘、推奨設計、OSS比較、実測/未検証、文書、コミット/Push、次の0G～0Jへの引継ぎを簡潔にまとめる。今回は0Fまで。0G以降と実装には進まない。
