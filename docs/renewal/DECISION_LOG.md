# 判断記録（暫定）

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
