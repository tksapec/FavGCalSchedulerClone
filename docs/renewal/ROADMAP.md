# Phase 9E handoff gate (2026-12-03)

Cloud handoff check complete: current inventory 381 / 381 statically audited (0 partial, 0 uninspected; ledger self-row excluded). Phase 9E A/B/C are committed as independent slices; Linux Core suite 469/469 and Release Windows cross-build 0 warnings/errors. FDD/SCD PowerShell publish, package attribution/apphost documents, fail-closed notice preservation and full manifest/checksum hashes were verified in isolated temporary output. Remaining items are Windows-only acceptance and rights-holder/app policy decisions, tracked in `WINDOWS_ACCEPTANCE.md` and `ISSUE_REGISTER.csv`; no Phase 9 Cloud-mandatory class-2 item remains. This is not a public distribution approval.

# Phase 8E–8F current status (2026-12-02)

Phase 0I/full static audit remains open: baseline 282 = 191 complete / 91 partial / 0 untouched; current deduplicated source/test/script/config/doc inventory 356 = 214 complete / 128 partial / 14 uninspected legacy management docs. Do not confuse source static completion with Windows runtime acceptance.

Cloud gate: exact-preview sync approval and synthetic restore fault test implemented; FDD/SCD win-x64 publish scripts exercised in isolated tmp checkout; Core.Tests full Release suite 385 passed / 0 failed / 0 skipped; Release cross-build 0 warnings/errors. Notification service fault matrix remains incomplete.

# Phase 0 ロードマップ

- Phase 0A：最新mainとの整合・Cloud環境の再現性確保（完了）
- Phase 0B：Google Calendar同期の徹底監査（完了）
- Phase 0C：DB・データ保護・バックアップ（監査成果完了。異常系/実データ検証は未完了）
- Phase 0D：日時・繰り返し予定・ToDo（監査成果完了。RFC全域/Windows timezone実測は未完了）
- Phase 0E：UI/UX・画面操作（静的監査・提案完了。Windows実機検証は未完了）
- Phase 0F：検索・パフォーマンス（監査成果完了。production app計測は未完了）
- Phase 0G：通知・常駐・起動終了処理（静的監査成果あり、Windows実機/障害注入は未実施）
- Phase 0H：セキュリティ・依存関係（静的監査・advisory feed照合あり。CLI脆弱性一覧とWindows保護実測は未確認）
- Phase 0I：テスト品質・残存ファイル（継続。baseline 282中191完了/91部分、current inventory 358中265完了/93部分/0未調査）
- Phase 0J：全監査結果の統合・刷新方針の暫定案あり。0I未完了のため実装開始判定は保留

Phase 0Iの実コード監査を継続中。Phase 8G/8H開始時に依頼された旧管理文書14件は全文確認済みで、current inventory 358ファイル中265完了/93部分/0未調査へ更新した。Phase 0Iと全体監査は未完了。統合設計は暫定案であり、残る部分調査の静的読解後に確定する。Windows実機、負荷/障害注入、脆弱性CLIの確認も別ゲート。Phase 1A以降は指示された限定sliceごとにLinux動作基盤を段階拡張している。Phase 2A〜2Cは完了したが、全体刷新・Phase 0完了を意味しない。

## Phase 8G–8H closure status (2026-12-02)

- Phase 8G reminder runtime: production `ReminderNotificationService` + production SQLite repository now run in Linux `Core.Tests`; success/no-duplicate, corrupt-null ledger fail-closed, and pre-delivery ledger-write failure are tested.
- Phase 8G backup recovery: synthetic SQLite tests cover prepared swap failure, DB rollback move failure with recovery DB retained and WAL/SHM recovery attempted, and WAL/SHM displacement failures preserving the old DB generation.
- Final Cloud test run: 395 passed, 0 failed, 0 skipped. Release Windows-targeted cross-build: 0 warnings/errors.
- Audit ledger: 358 current files, 265 complete, 93 partial, 0 untouched; static inspection is not Windows execution acceptance. Remaining partial files include Windows-only tests and substantial App/UI/service source.
- Phase 8G/8H not closed: Windows notification/UI/DPAPI and recovery acceptance, complete reminder failure/restart/snooze/history matrix, additional restore rollback-failure permutations, full static audit, and NuGet vulnerability CLI report remain outstanding.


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


## Phase 3A〜3C実施ゲート

- 3A: 部分実装のみ。SQLite schema version/transactional migration/create intent + snapshot storage foundationは追加。Cloud testsは265件成功。アカウント初回binding・legacy dirty ambiguityの明示解決・duplicate mapping hold・Create call-site/outbox integrationが未達。
- 3B: 未着手。3Aの安全ゲートが未達のためCreate送信を安定Google ID/operation markerへ切替えない。
- 3C: 未着手。snapshot persistenceのみ。純merge/sync pathは未接続で既存whole-event policyが残る。

次の優先順: (1) account/calendar bindingの確認導線と不一致時write/token更新停止、(2) legacy dirty/create ambiguityとduplicate Google mappingの明示診断・resolve/hold、(3) new event save/create intentのproduction atomic integration + outbox sync. ここが合成DB/復元/競合テストで通るまで3B/3Cへ進まない。

## Phase 8K–8L current status (2026-12-02)

Current inventory: 360 files, 309 complete / 51 partial / 0 uninspected (current CSV is the source of truth). Phase 8K CSV preview/safety, search one-pass count+fingerprint, and reminder retry/snooze/stop tests are implemented and Cloud tested. Phase 8K–8L is not closed: broad A2/A3 static review and the restore process-restart, notification persistence-failure, Windows acceptance and remaining feature matrices are open.
