# Phase 0 ロードマップ

- Phase 0A：最新mainとの整合・Cloud環境の再現性確保（完了）
- Phase 0B：Google Calendar同期の徹底監査（完了）
- Phase 0C：DB・データ保護・バックアップ（監査成果完了。異常系/実データ検証は未完了）
- Phase 0D：日時・繰り返し予定・ToDo（監査成果完了。RFC全域/Windows timezone実測は未完了）
- Phase 0E：UI/UX・画面操作（静的監査・提案完了。Windows実機検証は未完了）
- Phase 0F：検索・パフォーマンス（監査成果完了。production app計測は未完了）
- Phase 0G：通知・常駐・起動終了処理（静的監査成果あり、Windows実機/障害注入は未実施）
- Phase 0H：セキュリティ・依存関係（静的監査・advisory feed照合あり。CLI脆弱性一覧とWindows保護実測は未確認）
- Phase 0I：テスト品質・残存ファイル（テスト分類成果あり。282対象の全面静的監査は未完了）
- Phase 0J：全監査結果の統合・刷新方針の暫定案あり。0I未完了のため実装開始判定は保留

Phase 0G〜0Jの文書成果を追加したが、基準tree 282ファイルのうち監査完了0、部分調査92、未調査190。したがってPhase 0IおよびPhase 0全体は未完了。統合設計は暫定案であり、全ファイル静的監査を終えた後に確定する。Windows実機、テスト実行、負荷/障害注入、脆弱性CLIの確認も別ゲートとして残る。
