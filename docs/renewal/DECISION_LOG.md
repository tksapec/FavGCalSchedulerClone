# 判断記録（暫定）

- D-013: 通知の外部配信とローカル永続記録は原子的にできないためexactly-onceを要件にしない。永続intent/outbox、起動後回復/診断、有限retryポリシーを設計する（I-024）。
- D-014: local DB/backupの暗号化は自動導入しない。鍵回復、旧backup互換、Windows ACLを調査し、必要なら任意backup暗号化から評価する（I-026）。
- D-015: 現行test sourceはA6/B84/C1/D37/E1に分類。Linux testは純.NET projectをApp/WPF依存から分離した後に限り実行可能とする。
- D-016: 0G〜0J統合案は監査未完了のため暫定。全面監査前に全体設計を確定しない。限定的な先行実装は個別指示がある場合に限り、その許可範囲内で行う。
- D-017: Phase 1Aの最初のLinux動作テストはCalendarWeekNumberに限定。同じAppソースをnet9.0 Core assemblyへCompile Linkし、Appはそのassemblyを参照。既存Windows testsは残し、既存test sourceもnet10 Core.Testsからlinkしてコピーしない。Core.Testsは現行SDK9専用workflow互換のためSolution外の専用command。正式な純.NET責務抽出は後続バッチ。

- D-001: 現在の `work` のHEADをまず測定。リモートmainが1コミット先行しているが、ブランチの無断変更は行わない。最新mainの評価は未実施。
- D-002: アプリ本体・DBスキーマ・依存関係・TFMの変更をせず、管理文書のみ作成。
- D-003: LinuxでWindowsターゲット参照パックを使いクロスビルド。Windows固有ランタイムのテスト中断を成功として扱わない。
- D-004: 一部の行だけ確認したファイルも「部分調査」とし、網羅レビュー済みとしない。候補は確認済み挙動・潜在リスク・改善提案に分類する。
- D-005: Phase 0Bは開始時 `a50c24bc19a2a86b27d05125bc9a18ca9ca3da73` とPhase 0A文書を基準にする。指示書SHA `fd5df6aa7c821f0398de8f7d5db2222b1b2a1bc5`は参照のみでマージしない。
- D-006: 同期方式の長期候補はローカルファースト＋永続Outbox＋基準snapshotによる3-way merge。移行コストが大きいため、まずETag削除、Instancesページング、エラー分類等の低リスク改善を優先する。設計提案であり実装承認ではない。
- D-007: Google Calendar同期の監査はソース・合成モックテストのアサーション確認に限定し、未実施の通信障害や実Google APIでの再現を確認済みに含めない。

- D-008: 0C〜0Fは指定範囲の文書監査・設計提案のみ。現行アプリのコード/schema/tests/dependencies/UIには触れない。実機確認と性能未測定を監査済みと扱わない。
- D-009: DB refreshは現在のID/dirty/tombstone/recurrence/TZ/reminder互換を保ち、account-calendar-event keyと永続Outboxを検討する。既存duplicateを自動削除せず、実データ存在を推測しない。
- D-010: DST overlapで新規日時を確定する仕様は未決。既存offsetの維持を優先し、新規編集では候補を明示する案を提案する。
- D-011: FTS5は現providerで利用可能と一時確認したが、1語synthetic SQL probeのみ。FTS採用・検索意味変更はまだ決定しない。日本語正規化と1〜2文字fallback、index lifecycleを実データ分布で評価する。
- D-012: 初期UI刷新はWPF維持案を推奨。OSS README/licenseのfeature referenceは確認したが、OSS実装コード/Windows visual/利用者 usability testは未確認。

- D-018: .NET 10.0.404をroot global.jsonで選び、`rollForward=latestFeature`（同minor内の新しいfeature bandを許す、prerelease無効）とする。App/Windows Testsはnet10.0-windows10.0.17763.0、Core/testsはnet10.0。Windows最低API target 17763を保つ。
- D-019: Linux workflowはCore.Testsのみ、Windows workflowはSolution全テスト+coverageとする。release scriptはSDK10の`--artifacts-path`、一意temp、排他mutexとrollback可能なpublish directory swapを使う。PowerShell実行環境なしのため同等dotnet publishは確認したがscriptは未実行。

- D-020: Phase 3Aではschema version 0→1とCreate operation/snapshotの永続store APIだけを先行する。初回アカウントbinding、legacy dirty ambiguity、duplicate Google mappingの診断/利用者解決がない状態でoutbox送信経路を有効化しない。3A gate未達のため3B/3C本番経路は停止。旧versionへ戻す場合はbackupをrestoreし、新schema DBを旧binaryで開いて同期安全とはみなさない。

- D-021: 3A-1の単一DB account guardはCalendarList.get("primary")が返す具体IDを照合用bindingとして扱う。不変Google account subjectとはみなさない。同じevent-sync clientの取得値が永続bindingと異なる/取得不能/再確認中なら、event APIと同期token/local applyを実行しない。初回UI確認はaccount associationだけであり、3A-2の未解決legacy createを承認しない。OAuth path変更・token clear・restoreで再確認を要求し、別account移行は別DB/明示移行手順に保留する。

- D-022: 3A-2のgateが成立するまでは、Google IDのないdirty通常予定を含むcalendar全体を同期対象から保留する。Insert fallback、title/date推測、remote pullによる重複local生成を避けるため、Sync/Pull/Preview/metadata refresh/targeted retryではevent API操作・local apply・sync token更新を進めずdirty行を保持する。3A-2のuser-visible intent resolutionが未提供なので、このholdを完了とせず3Bを無効のままとする。

- D-023: Phase 3A2の安全保留は「intentのない旧dirty row」に限定する。通常schedule/ToDoのユーザー明示新規保存はatomic PendingBinding intentを作り、sync engineはstable ID+private markerで送る。未対応import/pasteはintentを推測で付けず従来保留にする。
- D-024: 3B Createは送信前にstable remote ID、payload/revision、account binding、remote calendarをCAS確定し、送信済み/結果不明からReadyへ戻さない。結果不明時は同ID GET+marker照合のみ。Create成功時のlocal link/ETag/snapshot/ConfirmedはSQLite一transaction。移動中のlocal calendar不一致は誤紐付けず保留する。Google APIの絶対exactly-onceは主張しない。
- D-025: schema v1→v2ではCreate operationにlocal calendar identityを追加し、remote target calendarとは別に保存する。primary alias等のlocal値を勝手に書換えず、遅延Create完了が移動後の行へ誤結合することを防ぐ。
- D-026: Phase 8Gで通知service本体をApplicationへCompile Linkし、`IReminderRepository`を通して本番SQLite実装へ接続する。Windows WPF popup/audioは既存App adapterに残し、Cloud testsは本番service+SQLite+fake notifierを実行する。serviceの公開namespace/source pathと認証方式は維持し、通知配送とDB commitのexactly-once性は主張しない。
- D-027: Restoreのrollback operationは互いに独立して試行する。rollbackそのものが失敗した場合は元例外・rollback errors・残存 recovery pathsを返し、アプリはRepository maintenanceを保持してrestart-requiredにする。利用者が回復ファイルを保全できる診断を優先し、自動削除しない。OS kill/power-loss atomicityは別受入れ対象。

## 2026-12-02 — CSV parsing in Core and explicit import preview

Moved the CSV service implementation into the platform-independent Core assembly so Linux can execute the production parser directly. File/record/field/column caps and a one-shot parse snapshot prevent unbounded reads and preview/confirm TOCTOU. UI must explicitly confirm importing valid rows when other rows fail. Existing data remains protected by atomic event+create-intent writes and duplicate ID rejection. Windows picker runtime acceptance remains separate.

## 2026-12-02 — Reuse fingerprint scan for paged result count

Compute total matched rows during the existing stable-order fingerprint scan and eliminate the duplicate count query. This keeps snapshot invalidation semantics intact. Benchmark evidence is mixed for latency, though large synthetic dataset allocation falls; do not claim universal speedup.

- D-028: Google.Apis.Core 1.74.0 default retries only HTTP 503, up to three total attempts; transport exceptions, 429, 403 and 500 do not auto-retry in the verified Calendar SDK pipeline. An automatic 503 POST retry repeats the same stable-ID/marker payload. Application guidance must classify status + structured Google reason and keep uncertain writes held for reconciliation; no second app-level retry is layered on top. `Retry-After` is not retained in the final SDK exception, so the UI must not claim an exact wait interval. This was verified with synthetic transport, not live Google/OAuth.
- D-042: A stable create whose local event is moved to another calendar during an in-flight POST remains `OutcomeUnknown`; do not attach the original calendar's remote ID to the moved local row or allocate a new ID. Retry performs stable-ID reconciliation only and remains held until the original binding is resolved through the sync-center contract.
- D-043: FDD must state external .NET/Windows Desktop runtime requirements without bundling runtime-pack documents; SCD must derive included runtime frameworks from `runtimeconfig.json` and exact RID pack versions from `project.assets.json`, then carry the corresponding pack license/notices. License expressions/URLs alone do not count as the original license text; when a package has no license text, use the canonical referenced SPDX text or fail the staged release before swapping the old output. The app itself has no declared LICENSE, which remains a rights-holder release decision.
- D-044: The 10,000-work recurring-calendar display cap remains an intentional bounded-rendering policy that may omit individual occurrences. Its warning must be separate from transient operation status and follow only the latest successful calendar snapshot; a complete snapshot clears it. Search completeness and budget are independent and unchanged.
- D-045: FDD and SCD both ship the win-x64 apphost executable, so both carry the exact restored `Microsoft.NETCore.App.Host.win-x64` license/notice documents. FDD continues to require .NET/Windows Desktop frameworks externally and does not bundle their runtime packs; SCD carries framework runtime packs derived from its runtimeconfig and exact RID restore. For package SPDX fallbacks, include the original nuspec and its explicit copyright field; never infer NodaTime's copyright holder from author metadata. Keep its exact same-version upstream LICENSE/NOTICE, and report absent copyright metadata explicitly.
- D-046: A recurrence split recovery after repository reconstruction is verified with a fresh `CalendarRepository` and sync engine on the same synthetic SQLite path. The test checks stable operation ID, no duplicate POST/exception update, retained old-master recurrence and sync token on failure, and the later conditional source update. This is recovery after repository/engine reconstruction only; it does not claim an OS/application process restart test.
