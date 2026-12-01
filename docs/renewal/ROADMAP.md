# Phase 0 ロードマップ

- Phase 0A：最新mainとの整合・Cloud環境の再現性確保（完了）
- Phase 0B：Google Calendar同期の徹底監査（完了）
- Phase 0C：DB・データ保護・バックアップ（監査成果完了。異常系/実データ検証は未完了）
- Phase 0D：日時・繰り返し予定・ToDo（監査成果完了。RFC全域/Windows timezone実測は未完了）
- Phase 0E：UI/UX・画面操作（静的監査・提案完了。Windows実機検証は未完了）
- Phase 0F：検索・パフォーマンス（監査成果完了。production app計測は未完了）
- Phase 0G：通知・常駐・起動終了処理（静的監査成果あり、Windows実機/障害注入は未実施）
- Phase 0H：セキュリティ・依存関係（静的監査・advisory feed照合あり。CLI脆弱性一覧とWindows保護実測は未確認）
- Phase 0I：テスト品質・残存ファイル（監査を継続。282対象で17完了/93部分/172未調査）
- Phase 0J：全監査結果の統合・刷新方針の暫定案あり。0I未完了のため実装開始判定は保留

Phase 0Iの実コード監査を続け、2026-12-01現在は基準tree282ファイル中28完了/89部分/165未調査。Phase 0Iと全体監査は未完了。統合設計は暫定案であり、全ファイル静的監査後に確定する。Windows実機、負荷/障害注入、脆弱性CLIの確認も別ゲート。Phase 1Aの小規模Linux Core.Tests基盤のみ監査と並行して許可された。


## Phase 1A先行slice

Cloud Linux上でCalendarWeekNumberのCore.Testsを実行できるnet9 Core/net10 testhost構成を追加（3件成功）。全体のアーキテクチャ刷新やPhase 0監査完了を意味しない。


## Phase 1B〜1D進捗

- 1B（完了）: SDK 10.0.404/global.json、全TFM net10、Core.Tests solution追加、Windows full test/Linux Core test workflow、script、publish output isolation/rollback。
- 1C（完了）: CalendarEvent/reminder/defaults/TodoMetadata、日時・TZ・CSV sanitizer・dirty tracking・date range・Todo marker処理を既存sourceのCompile LinkでCoreへ移し、App側はCoreを参照。Linux Core.Tests 39件成功。
- 1D（完了）: recurrence expansionとRRULE/RDATE/EXDATE処理を同じCore assemblyへ抽出し、既存回帰testをsource linkでLinux実行。CSV sanitizer動作testもCore.Testsへ追加。Core.Tests 68/68 passed。
