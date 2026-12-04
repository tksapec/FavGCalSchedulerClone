# Phase 9G 指摘検証・修正結果

基準コード: `a1e2661f91ba3551c4b0131f587154ab8908320f`（開発branch開始指定 `352ff3a790953b3694b2b465987031084a40a609` との差は前回レビュー資料のみ）。候補 `renewal/chatgpt-review-repair` / `b8a56a02505efeaa06d9dd1b16f841e073eff803` は読み取り専用で比較し、候補branchを変更・統合していない。実Google/OAuth/user data不使用。

## 指摘別の判定

| ID | 調査結果・対応 | 検証/未解決 |
|---|---|---|
| R-001 | `GetRelativePath` はWindows PowerShell 5.1対象外。配布scriptにPowerShell 7要件を置き、READMEへ明記。 | PowerShell 7.5.4公式archive SHA-256照合、FDD/SCD script実行済み。Windows PowerShell 5.1実機は未確認。 |
| R-002 | package root内で検証した `license type=file` の文書はbasenameによらずlicense本文として扱う。欠損・外部path拒否は保持。 | `legal/terms.txt` 合成fixture pass。 |
| R-003 | package内文書の出力basename衝突をOrdinalIgnoreCaseで検出し、決定的suffixで両方を収録。 | nested/root `LICENSE.txt` fixtureで内容・manifest hash照合pass。FDD/SCD全checksum一致。大小文字衝突fixtureを追加。 |
| R-004 | AtomicWriterのexpected-new/intent membership照合をOrdinal ID HashSetへ変更。既存の重複・大小文字・intent対応条件は維持。 | 合成SQLite regression追加。469基準から471件pass。1k/10k/25kの性能数値は取得しておらず高速化率は主張しない。 |
| R-005 | OAuth user key固定とJSON path変更時のbinding再確認を調査。client JSON中身が同一pathで変わる場合の再認証検出、SDK token reuseはCloudで安全に実証できず。 | 認証方式・scopes・DPAPI・既存tokenは変更していない。既存I-007とも関連。解決扱いにしない。 |
| R-006 | latest-search coordinatorのgeneration、CTS交換、Cancel/Dispose後のpublication guardを確認。実際の競合再現testは未追加。 | 確定不具合なし。TCS barrierによるdispose/token取得競合は未検証。 |
| R-007 | recurrence expansionはgenerated work budget後のtruncation、例外適用、孤児例外処理を部分確認。series数×exception数走査は残る。 | 誤表示/例外消失は今回再現なし。負荷測定、malformed/moved/deleted全行列は未完。 |
| R-008 | reminder repository load、recurrence expansion、candidate iteration、delivery attempt直前へCancellationTokenを伝搬。 | production-service regressionでload中cancel後は通知0、次回scan成功/ledger Deliveredを確認。Core全suite 471件pass。unbounded expansion/TImer drain問題は解消と主張しない。 |
| R-009 | atomic save後のRefreshCalendarAsync例外はUI callerのoperation catchへ伝播し、保存済みでも失敗表示になり得る。CSV/legacy取込後処理の呼出経路を確認。 | 故障注入testを用意できず、動作再現・修正は未実施。保存後のrefresh failureをimport failureと誤表示する残存リスク。 |
| R-010 | classifierのoperation文字列分類と現在のwrite caller（create/update/delete/cleanup/merge）の値を照合。結果不明writeは固定安全分類される。 | 今回新たな誤分類は確定せず。cancelとTaskCanceledの区別、各status matrixの再実行は未実施。 |
| R-011 | MonthEventLayer AutomationPeerのowner/selection関係を静的に確認すべき範囲として整理。 | WPF UIA、focus/selection、NarratorはLinuxで実行不能。実機受入れ残件。 |
| R-012 | InitializeAsync前とRepository.OpenConnectionでpending restore journal guardがあること、restore内部のmaintenance経路を確認。 | 別Repository/process間TOCTOU再現なし。OS crash/ACL/file lock未検証。既存保護を変更せず。 |
| R-013 | RecurrenceExpansionServiceはmasterごとに例外配列を照合しており、計算量上の懸念は成立。 | correctness parityを保つindex化前後のbenchmark/testを作成しておらず、安全な修正根拠なし。未修正。 |
| R-014 | reminder候補照合の反復リスト検索を確認対象として追跡。重複OccurrenceKeyや二重配信の確定例は今回作れていない。 | 重複キーのfixtureと同一scan perf測定未実施。Dictionary化を含む修正は行わず。 |
| R-015 | exception message/stackをReminder diagnosticsのprivate settingへ保存しDebug出力する経路を確認。共有safe exportは固定allowlist formatterで別経路。 | 合成秘密文字列の診断DB/UI/共有export境界試験は未実施。漏えい確定とは扱わず、保存先ACL/共有経路確認が残る。 |

## 実行結果

- `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh test`: 471 passed / 0 failed / 0 skipped。
- `DOTNET_ROOT=/workspace/.dotnet ./scripts/cloud-env.sh build`: 0 warning / 0 error。Windows test assembly compileまで。Windows runtimeは未実施。
- PowerShell 7.5.4 archive official `hashes.sha256` とSHA-256一致。`scripts/tests/Test-ReleaseLicenseMetadata.ps1`: pass。
- production FDD publish成功: 18 packages、1 runtime pack、66 SHA256SUMS records、0 mismatch。
- production SCD publish成功: 18 packages、3 runtime packs、523 SHA256SUMS records、0 mismatch。
- 両方式ともアプリLICENSE未宣言の警告あり。配布の法的許諾判断はしていない。
- `git diff --check`: pass。

## 追加指摘と完了範囲

前回Phase 9Fのlegacy FavSchedule破損record無警告欠落、startup source testの陳腐化、quick-search query/snapshot不一致候補、選択同期のfresh snapshot候補、database refresh後の保存済み表示誤認候補は未修正。今回の範囲で根拠のある修正を見送ったものは上表のとおり。旧mainとの187-file機能差分レビュー、全382 tracked対象の独立レビュー、Windows受入れは未完了。Phase 9F全体レビュー完了やhandoff可とは判定しない。

Superpowers: `using-superpowers`、`systematic-debugging`、`test-driven-development`、`careful-code-changes` を読んで適用。レビュー候補を現行source/testで比較し、再現test→修正→検証をR-002/R-003/R-004/R-008へ適用。候補は一括採用せず変更をslice別に再コミット。requesting-code-review/executing-plans等の追加手順は利用可能スキル実体の確認・実行に至らず、実使用と主張しない。

実行環境のモデル表示はGPT-6 Lunaであり、指定GPT-6.2 Terra・軽と異なる。モデル変更手段はなく、推論強度とサブエージェント実使用モデルも確認できない。指定モデルを使用したとは主張しない。

## Commits

- `3711353` PowerShell配布とライセンス文書処理（R-001〜003）
- `b70a2a5` AtomicWriter ID照合（R-004）
- `828bf50` 通知cancel伝搬（R-008）

Cloudで実証できた修正は対象branchへpushするが、R-009等の未解決項目と未完了全体レビューが残るためPhase 9G完了・ChatGPT最終承認待ち移行条件は満たさない。
