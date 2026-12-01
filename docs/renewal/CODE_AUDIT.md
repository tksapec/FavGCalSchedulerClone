# コード監査（途中）

全面監査は未完了。Phase 0Bでは同期領域を重点調査し、対象と進捗は AUDIT_COVERAGE.csv、個別根拠・条件・提案は ISSUE_REGISTER.csv、詳細は SYNC_AUDIT.md。既存I-001～I-008を実装とテストに照合し、追加I-016を登録。ソース/モック根拠であり、通信障害の実環境再現ではない。

同期は全ページ取得、410後のclean cache回復、通常更新If-Match、pull CAS、skip/失敗時token据え置きがある。一方、削除に条件付き操作がなく、新規登録の応答喪失後の冪等性、通常予定404再登録、全管理対象フィールドの競合方針、Instancesの1ページ限定、アプリ側再試行分類が残る。Google本番への接続・テスト実行はしていない。

SQLiteはWAL、eventsのローカルID主キー、複数インデックス、カラム追加とUTC値補完をトランザクション内で実施する。Google IDの複合インデックスは非一意。移行、バックアップ、並行アクセスの完全性は未監査。

DI登録とRepositoryインターフェースは存在するが、MainViewModelは多くのpartialに分かれ、具体Repositoryを受けるコンストラクターもある。責務境界や循環依存の完全な評価は未実施。検索は範囲取得・繰り返し展開後のメモリ内Contains、Allは1900-2100年未満、処理にキャンセル引数がない。日本語正規化・複数語・検索仮想化の総合評価、FTS移行可否、性能実測は未実施。

セキュリティ: OAuth tokenはWindows CurrentUser DPAPI保護を使用。同期のDEBUG出力に件名等を含む。CSVセルに式接頭辞を無害化する実装があるが、全入出力経路・外部アプリでの有効性は未確認。固定OAuth user IDの実害は未検証。

UIはXAMLにショートカットとドラッグ＆ドロップがある。Windows実機表示・キーボード・スクリーンリーダー・DPI・複数モニター・ダークモードは未評価。READMEと繰り返し実装には正式サポート範囲の区別が明記されているため、実装の存在のみで不整合と断定しない。README全体と実装の照合、通知、終了、非同期、リソース、セキュリティ、テスト品質は未完了。


## Phase 0C〜0Fの統合所見（2026-12-01）

DBはSQLite/WAL、UTC ticks、イベント/タグのatomic writers、snapshot backup、restore preflightとrollbackを備える。DBのremote key一意性/foreign keyはなく、CSVは有効行だけを部分commitする。詳細 `DATA_AUDIT.md`。

日時・ToDoではGoogle timezone IDとOffsetを保持し、DST gapを拒否、既存offsetがあればoverlapを保持する。新規overlapの明示選択、RFC全域互換と広範囲展開上限は未確認。詳細 `EVENT_TODO_AUDIT.md`。

UIは既存WPFの月/週/日、ToDo一覧、shortcut、bulk edit、sync/backup導線を維持しながら段階刷新できる。Cloudでは実機表示/accessibility/DPIを検証していない。WPF維持案と画面wireframeは `UI_DESIGN_PROPOSAL.md`。

検索はrecurrence展開後にメモリ上でsubstring filterし、Allは1900〜2100固定。generation guardはstale commitを防ぐが計算はcancelしない。providerベースFTS5 synthetic probeは検索仕様/アプリ性能を保証しない。詳細 `SEARCH_PERFORMANCE_AUDIT.md`。

この追記で未調査ファイルを監査完了に変更しない。ファイル単位状態は `AUDIT_COVERAGE.csv`、候補管理は `ISSUE_REGISTER.csv`。
