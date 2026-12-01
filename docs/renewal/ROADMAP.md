# Phase 0 ロードマップ

- Phase 0A：最新mainとの整合・Cloud環境の再現性確保（完了）
- Phase 0B：Google Calendar同期の徹底監査（完了）
- Phase 0C：DB・データ保護・バックアップ（監査成果完了。異常系/実データ検証は未完了）
- Phase 0D：日時・繰り返し予定・ToDo（監査成果完了。RFC全域/Windows timezone実測は未完了）
- Phase 0E：UI/UX・画面操作（静的監査・提案完了。Windows実機検証は未完了）
- Phase 0F：検索・パフォーマンス（監査成果完了。production app計測は未完了）
- Phase 0G：通知・常駐・起動終了処理（静的監査成果あり、Windows実機/障害注入は未実施）
- Phase 0H：セキュリティ・依存関係（静的監査・advisory feed照合あり。CLI脆弱性一覧とWindows保護実測は未確認）
- Phase 0I：テスト品質・残存ファイル（監査を継続。282対象で30完了/90部分/162未調査）
- Phase 0J：全監査結果の統合・刷新方針の暫定案あり。0I未完了のため実装開始判定は保留

Phase 0Iの実コード監査を続け、2026-12-01現在は基準tree282ファイル中30完了/90部分/162未調査。Phase 0Iと全体監査は未完了。統合設計は暫定案であり、全ファイル静的監査後に確定する。Windows実機、負荷/障害注入、脆弱性CLIの確認も別ゲート。Phase 1A以降は指示された限定sliceごとにLinux動作基盤を段階拡張している。Phase 2A〜2Cは完了したが、全体刷新・Phase 0完了を意味しない。


## Phase 1A先行slice

Cloud Linux上でCalendarWeekNumberのCore.Testsを実行できるnet9 Core/net10 testhost構成を追加（3件成功）。全体のアーキテクチャ刷新やPhase 0監査完了を意味しない。


## Phase 1B〜1D進捗

- 1B（完了）: SDK 10.0.404/global.json、全TFM net10、Core.Tests solution追加、Windows full test/Linux Core test workflow、script、publish output isolation/rollback。
- 1C（完了）: CalendarEvent/reminder/defaults/TodoMetadata、日時・TZ・CSV sanitizer・dirty tracking・date range・Todo marker処理を既存sourceのCompile LinkでCoreへ移し、App側はCoreを参照。Linux Core.Tests 39件成功。
- 1D（完了）: recurrence expansionとRRULE/RDATE/EXDATE処理を同じCore assemblyへ抽出し、既存回帰testをsource linkでLinux実行。CSV sanitizer動作testもCore.Testsへ追加。Core.Tests 68/68 passed。


## Phase 2A〜2C実装slice

- 2A（完了）: 本番SQLite repository/atomic writer/backupをInfrastructureへ分離。106 Linux tests。
- 2B（完了）: Application sync engineとGoogle SDK HTTP adapterを分離。fake API + 実SQLiteで247 tests。
- 2C（完了）: conditional Delete/Update、404再作成防止、instances pagination、Debug PII削減。全suite 258 tests。

現在も全ファイル監査は282対象中30完了/90部分/162未調査。I-002のInsert曖昧結果とI-004のfield-level merge設計を急いで実装せず、次の指示範囲として保持する。
