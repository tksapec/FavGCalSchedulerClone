# Phase 0B：Google Calendar同期の重点監査

COMMON.mdを適用し、今回は0Bのみ実施する。原則GPT-6 Luna・軽。Phase 0Aの調査・台帳を再利用する。

## 1. 基準と範囲
作業ブランチ renewal/develop、前回成果 a50c24bc19a2a86b27d05125bc9a18ca9ca3da73、基準main ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時にリモートと作業ツリーを確認し、差分があれば影響を明示する。指示書ブランチをマージしない。
同期サービス、Google APIアダプター・インターフェース、イベントマッパー、dirty field tracker、同期状態モデル・診断、リポジトリの同期関連処理・atomic writer、MainViewModel.Syncと関連する自動同期・編集・ToDo・カレンダー移動・復元の入口、同期画面・関連テストを対象とする。間接依存もデータの流れに沿って追跡する。0C等の担当範囲は必要な境界だけ確認し、重複監査しない。

## 2. 重点監査
- 初回・差分同期、全ページ取得、トークンと検索条件の対応、410時の再構築、途中失敗・競合・取消時のトークン更新、複数カレンダーの独立性、削除・移動・権限喪失。最新mainの410再試行抑止・競合skip時のトークン進行抑止を考慮する。
- 新規登録の応答喪失、登録後DB書込み失敗、再起動後の再送、409、安定したクライアント生成IDと同一性確認、既存予定の誤紐付け。タイトル・時刻一致だけで同一と判定する処理を検証。
- 更新・削除のETag、412、404の理由と再作成経路、リモートの削除を勝手に復元する危険性。通常予定と繰り返し例外の両方を確認する。Google管理フィールド、参加者、会議情報、非対応イベント種別、通知・タイムゾーン等の保持とAPI制約。
- ローカル変更とGoogle変更の競合判定、dirty fields、リビジョン/CAS、同期中の再編集・削除・カレンダー移動、同期結果の反映と未同期状態保持。異なるフィールドの変更を両方保持できるか、同一フィールドや編集対削除の扱い。
- ToDoタグ・進捗、Google通知削除処理の副作用、繰り返しマスター/例外・originalStart・ページネーション、シリーズ分割時の部分成功。
- 401/403/404/409/410/412/429/5xx、ネットワーク切断・タイムアウト、Retry-After、上限付き指数バックオフとジッター、再試行可能性の分類、再入/並行同期、キャンセル、終了/復元時の排他。
- OAuthアカウント・カレンダーID・アクセス権の分離、同期診断・ログの個人情報、失敗・保留・真の競合を区別するUI、手動同期プレビューの安全性。同期クライアントのリソース解放も確認する。
既存I-001～I-008等を検証し、重複登録を避ける。実装済み対策と残存リスクを区別し、ソース上の挙動だけで発生実績や再現成功を断定しない。

## 3. 公式仕様・OSS比較
以下の公式仕様を優先し、アクセス可能なら関連節を確認して根拠URLを記録する。
- https://developers.google.com/workspace/calendar/api/guides/sync
- https://developers.google.com/workspace/calendar/api/guides/version-resources
- https://developers.google.com/workspace/calendar/api/guides/errors
- https://developers.google.com/workspace/calendar/api/guides/quotas
- https://developers.google.com/workspace/calendar/api/v3/reference/events
- https://developers.google.com/workspace/calendar/api/v3/reference/events/insert
- https://developers.google.com/workspace/calendar/api/v3/reference/events/list
- https://developers.google.com/workspace/calendar/api/v3/reference/events/instances
- https://developers.google.com/workspace/calendar/api/v3/reference/events/update
比較候補：
- https://github.com/tozzilla/WinDozCal （ローカルファースト、SQLite、同期エンジンとプロバイダー分離）
- https://github.com/kewisch/gdata-provider （Google Calendarプロバイダー）
取得可能な範囲で少なくとも1つのOSSの関連実装を確認し、ファイル・リビジョン・ライセンス・採用可否を記録する。READMEだけで実装済みと断定しない。外部アクセス不可なら理由を記録し、無理な再試行はしない。コードの転用は今回禁止。機能・設計の参考にとどめる。

## 4. 再設計案と検証
現行仕様・テストに基づき、同期状態遷移、操作の順序、永続化境界、クラッシュ時の回復を図または表で整理する。
改善案として、既存方式を強化する案と、ローカルファースト＋永続Outbox＋3-way mergeを用いた再設計案を比較する。ローカル編集と操作記録の同一トランザクション、アカウント/カレンダー単位のキー、安定ID、再送、ETag付き更新/削除、基準スナップショット、競合の保存とユーザー解決、410でのサーバーキャッシュ再構築とローカル変更保護、トークンの安全な進行を検討する。全フィールドを無条件にマージしない（開始/終了、繰り返し等の一体性も考慮）。既存仕様・DB移行・性能・複雑性・UX・実装コストを比較し推奨案を示す。
関連既存テストの実際のアサーションを確認し、不足ケースを優先度付きで整理する。特に通信成功後応答喪失、DB書込み失敗、412、404、409、410、途中ページ失敗、並行編集、再起動、複数カレンダー、繰り返し例外、ToDo通知、トークン進行をテスト計画に含める。
Windows依存テストがCloudで起動しない既知の制約を再確認のためだけに繰り返さない。既存実コードを変更せず直接実行できる一時的な独立プローブが合理的に作れる場合のみ、合成データ・モックで限定的に検証可。実装をコピーして模擬しただけの結果を本体の再現成功としない。実行不能なケースは未実行として0I/実装段階に引き継ぐ。

## 5. 成果物・完了条件
docs/renewal配下の既存台帳・監査範囲・進捗・決定ログを更新し、SYNC_AUDIT.md等に対象コードと行番号、状態遷移、実装済み対策、指摘・影響・再現条件、公式仕様/OSS根拠、比較案、推奨案、優先度付き検証計画を記録する。指摘ごとに確認済み挙動/潜在リスク/改善提案、検証済み/未検証を区別する。
AUDIT_COVERAGE.csvは実際に確認したファイル・観点だけ更新し、部分調査を全面監査完了としない。未確認範囲と残課題を明示する。0AのTEST_CLASSIFICATION.csvが集計のみの問題は0Iでファイル単位に補完する予定として記録し、今回全面再分類しない。PLATFORM_INDEPENDENCE.mdの5/6プロジェクト表記不整合は後続設計で整理する。
完了条件は同期範囲の追跡・既存指摘の評価・新規指摘の台帳化・仕様照合・OSS比較（アクセス不可の場合は制約明記）・改善案比較・テスト計画・未実施事項の記録。未達は未完了とする。実機試験の未実施だけを理由に監査を無限に繰り返さない。
今回の変更許可は監査・設計文書のみ。アプリ、既存テスト、DB、依存関係は変更しない。合成プローブを行う場合は一時領域に限定。実ユーザーデータ・実Google API書込み禁止。差分レビューと git diff --check を実施し、renewal/develop へコミット・Push（[skip ci] と可能なら ci.skip、明示的なActions起動なし）。リモートSHAを確認する。
報告は完了可否、SHA、監査範囲/件数、重大指摘と根拠、既存対策、OSS比較結果、推奨設計、検証実績/未実施、変更文書、Push結果、次工程への引継ぎを簡潔に。次のPhaseへ進まず停止する。
