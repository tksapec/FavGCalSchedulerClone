# 現行機能一覧（暫定、READMEと一部コードによる）

Phase 0G時点の追加確認: 通知はWPFアプリ内popupが実装され、右下に表示後14秒で閉じる。READMEのWindows通知ON/OFFとToast関連の設定プロパティは実装のアプリ内通知説明と整合するか確認が必要。Google Calendar側popup/email通知とは別管理。詳細は`LIFECYCLE_REMINDER_AUDIT.md`。これは全機能の網羅確認ではない。

- 月・週・日表示、日付移動、ショートカット、ドラッグ＆ドロップ、予定・ToDo編集。
- Google Calendar双方向同期、手動プレビュー、自動同期、競合処理と診断。
- SQLite保存、タグ、検索、CSV入出力、FavGCalScheduler取込、ZIPバックアップ・復元。
- 通知、リマインダー、タスクトレイ、日本の祝日、表示設定。
- READMEは繰り返し予定の作成と詳細編集を正式サポート対象外としている。既存データの防御的処理は存在する。

機能一覧は網羅性・実際の動作・設定条件を未検証。全画面とコードに照合して更新する。

## Phase 8G current implementation update (2026-12-02)

通知スケジューラの本番serviceとrepository/notifier契約はWPFから独立したApplication assemblyで実行できる。アプリのWindows popup/audio adapterは引き続きWindows-only。Cloudでfake notifierと本番SQLiteを用いる通知配送・ledger故障注入が可能になった。バックアップ復元はprepared DB swapだけでなくsidecar退避/rollback failureをsynthetic I/O adapterで注入でき、回復失敗時はrestart-required保護状態を示す。その他の機能一覧の完全網羅・Windows実機動作は未確認。
