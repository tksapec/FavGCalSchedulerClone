# Phase 8A～8B継続：全コード監査と残存不具合の閉鎖
COMMON.md、PHASE-7C-8A-8B.mdを参照、本書優先。Cloudで可能な実装、静的監査、合成試験、性能計測、クロスビルド、配布確認をすべて完了後にローカルCodexへ引継ぐ。Windows固有実行は別受入ゲート。原則GPT-6 Luna・軽、必要時のみ中、上位モデルはユーザー明示許可なしに使用しない。実モデルを確認できない場合は断定しない。途中確認不要。

## 1. 開始基準と方針
renewal/develop開始SHA 375eaff0c1f77ab8a5a1259828890e35286c95e1、main基準 ec1ebc34f290ef42844c4c852f7da2057bd3255a。開始時AGENTS.md、remote、作業ツリー確認、指示branchは参照専用。前回356 Core.Tests成功、Release cross-build警告/エラー0。監査基準282件中73完了/146部分/63未調査。未調査はTests57件、docs/superpowers6件のみ。前回の通常予定SQL page、通知復元identity/snooze、二次起動IPCを再利用。
新規大規模基盤は原則追加しない。今回はA=全残未調査の監査と部分監査の閉鎖、B=直近変更の回帰修正と外部入力保護、C=検索・同期・通知の残存機能、D=配布と総合品質。Aを独立した主要工程とし、B/C/D未達で停止しない。実装とテストを優先。完了済み調査/試験をむやみに繰り返さない。独立sliceごとにcommitして成果を残す。

## 2. A：全コード監査（最優先・独立バッチ）
- 63未調査（57 test、6 docs）を全て実読することを今回の第一目標とする。Testsは本番コードとの対応、正常/異常/境界/競合のassertion、fixture隔離、意味のある失敗検出、source文字列検査とbehavior testの違い、Windows依存の理由を確認。docs/superpowersは旧仕様・履歴と現実装の整合、採用/廃止判断を確認。歴史資料を最新仕様へ勝手に書き換えない。
- 並行して146部分調査から完了へ進める。App側のModels/Services/ViewModels/Viewsをグループ単位で全読解し、特にDB、同期、通知、保守/終了、取込、検索、設定、日時/recurrence、Undo/一括処理を優先。小規模ファイルは利用箇所/依存/testをまとめて確認し、実読と根拠が揃えば完了へ。関連test45部分も不足観点を埋める。完了判定は既存基準と整合させ、静的完了とWindows実行受入を区別する。未読行・未確認契約があるものを完了扱いしない。
- 現在の基準282パスは維持し、追加・変更ファイルはAUDIT_COVERAGE_DELTA.csvで現版の監査根拠を管理。現行ファイル一覧との差分を照合し、新規コードも漏らさない。基準台帳の完了数だけで最新全ソース監査完了としない。旧版監査済みでも変更で必要なら再監査する。確認関数/観点/関連テスト/残件を短く記録。自動集計・参照検索は補助であり、実読の代替ではない。
- 高リスク問題は再現→最小修正→回帰試験。重大度/再現有無を区別。新規issueの追加だけで止まらず安全に直せるものを直す。監査未達の場合は具体的な残ファイルと再開順を記録。全63未調査削減と部分調査の大幅な完了移行を目指すが、件数を埋める形式監査は禁止。少なくともテスト未調査の解消を独立commitにする。

## 3. B：今回の差分で確認した問題と新規I-032
### B1 二次起動IPC/終了
開始SHA App.xaml.cs:50～66でTryActivateAsync(...).GetAwaiter().GetResult()、OnExit:106付近でDisposeAsyncを同期待機している。SingleInstanceActivation.csの内部awaitは呼出しSynchronizationContextを捕捉し得る。WPF dispatcher上で同期waitするとtimeoutも含めcontinuationが進めない可能性を再現し、async起動/停止または適切なcontext-free transportで修正。通常tray終了の非同期drainへIPC停止を含め、OnExitのfallbackは安全に限定。Windows固有の画面確認は別。UI dispatcherを同期waitで塞がない。
- IPC client IOException後のTask.Delay(deadline.Token)取消が想定外に例外伝播しないか、serverの継続IOException/ACL/起動失敗によるbusy loopやunobserved fault、Stop/Dispose競合、callback timeout、cancel時の遅延activation、topmost復元、mutexとpipeのuser/session範囲を点検。固定message、CurrentUserOnly、deadline、二次側DB未初期化を保持。単一thread synchronization context、無効/途中/timeout message、並行stop、正常再起動等の決定的Cloudテスト。
### B2 検索ページ競合
EventListDialog.cs:108～111の前/次page処理、ReloadAsync/LoadPageAsync:500付近は個別CTSを作るが、toolbar検索の世代guardと共有していない。新検索後に旧pageが公開される/close後更新/一括・編集対象切替等を確認。全page/再検索/編集後reloadを同一request coordinatorでcancel/latest-winsに統合。busy時の操作範囲、選択、filter/snapshot、破壊操作前identity/revision再確認、例外/取消/close/restoreをテスト。純状態モデル＋実SQLiteでCloud動作検証。WPF実行は別。
### B3 I-032 ICS ZIP
GoogleCalendarExportCompareService.LoadFromZipAsyncはentryをReadToEndAsyncで全読込。既存BackupService bounded copy等を再利用し、合理的なarchive/entry数、entry展開量、合計byte、ICS行/イベント数/文字長を制限。宣言値のみを信じない。正常複数ICS、folded line/文字コード、日時・TZID、破損、entry数、圧縮高比率、上限、取消を検証。既存比較契約を維持し、比較対象UIDの重複やrecurrence ID、calendar間混同、欠損DTSTART/DTENDの扱いを確認し、安全に直せる不具合を修正。正当な大容量入力を不必要に拒否しない。テスト専用小上限で実行し巨大メモリ消費を起こさない。関連CSV/FavGCal/holiday入力境界も監査で必要な最小修正。
B1/B2/B3独立commit。実装済みとWindows未検証を区別。

## 4. C：機能閉鎖（未完了のまま反復しない）
### C1 検索
前回通常予定SQL LIMIT/OFFSET page 200件は実装済み。COUNT/fingerprintとpage queryでC# UDFを繰返し全一致走査、recurrence fallbackではページ毎に全展開が残る。今回は計測してボトルネックを特定し、少なくとも同一検索世代の再走査/再展開を減らす安全な小sliceを実装。
- 全件fingerprintの代替としてtransactional DB revision、snapshot generation等を比較。全更新/restore/外部変更経路の完全性が証明できないならfingerprintを捨てない。COUNT/fingerprintを同じscanで計算可能か、候補query/並び/allocを最適化。DB snapshot有効性、古いrevisionの編集、Culture変更、null/空、日時offset、削除/移動例外、日本語短語、ID順を保持。安易なOFFSET連続取得で変更時の重複/漏れを生じさせない。
- QuickSearchへのpage接続と、recurrenceを含む同一検索世代の有界結果保持/再利用を検討実装。全件展開の50,000作業上限を保持し、recurrence master/例外の正確性を維持。長時間read tx/temp DB/cacheの寿命/容量/取消/restoreとの整合。FTSは意味同値性の証明なしに導入しない。
- 同一synthetic benchmark（100k、先頭200件、既存全件643.45ms/169,052,304B、前回SQL page177.34ms/52,626,080Bは異なる取得量の比較）を使い、今回の同量比較、連続page、全結果、密なrecurrence、日本語・取消を追加。peak RSSとallocationを区別。初回/次pageの意味一致と性能を実測。既存結果の正確性を犠牲にしない。
### C2 同期（I-002/004/005/007）
安定ID照合はOutcomeUnknown単一操作のみ、通常予定テキスト3-way mergeのみ。最新コード/試験を見て未完の具体的操作を一つずつ閉鎖する。優先はHeld/restore/孤児/移動の安全な再照合・利用者選択、複数operation・予約IDの重複guard、split途中失敗/restartと旧系列/新系列/例外依存、日時/色/通知/ToDo等の独立変更を保持するfield-group merge。信頼baselineなし/非対応の真の競合は明示保留とbase/local/remote比較・解決操作。既存の同時編集/ETag/CAS/atomic snapshot/同一binding・calendar/marker検証を弱めない。未確定404を未送信扱いせず、別ID自動POST/無断削除・全体上書き禁止。fake API/実SQLiteで回復/競合/rollbackを検証し、既存正常sync regression維持。OAuth subject未確認、追加scope/認証要求やmultiple accountsの全面導入は無断で行わない。固定token keyに起因する混同を現single-account契約内で保護。
### C3 通知/復元/アクセシビリティ
前回通知mergeはrevision一致・明示snoozeを保持済み。異revision/旧backup/台帳破損/復元DBのattempt整合/通知履歴の保全、DB/WAL/SHM swap故障注入は未完。実SQLite+fake notifierのproduction decision/ledger testをLinuxで増やす。Windows popupのexactly-once保証は不要。未知状態を勝手に配送済みにしない。MonthEventLayerのキーボード/AutomationPeer等のCloud実装残件を監査で評価し、最小の実操作を追加できる範囲で実装。Windows実画面確認を装わない。
Cは完結sliceを優先し、今回未達は関数/合格条件を記録する。C全件に着手してA/Bを圧迫しない。

## 5. D：配布と全体品質ゲート
- 前回からPowerShell検証/新manifest付きFDD/SCD実生成、7projectと6project advisory照合差、ログcontext/infoおよび診断exportの個人情報最小化、rollback故障注入等が残る。前回指示のA2/A3を再参照して未実施を進める。Cloudでpwsh一時導入可能性を確認し、利用できれば構文/隔離出力/旧成果物保全を実行。利用不能なら同等dotnet publishとmanifest/hash検証のCloud手順を実行し、本番ps1未実行を明示。実行できないと推測して省略しない。旧成果物やユーザーデータを削除しない。秘密/個人情報/生成物をcommitしない。依存照合の対象・日時・feedを整合し、無関係な更新なし。安全性未確認の任意暗号化は導入しない。DB平文/backup警告/ACLの制約は明記。
- ISSUE_REGISTER全件の現版根拠を確認し、実装済み・Cloud試験済み・Cloud未実装・Cloud未検証・Windows専用・明示仕様制約を区別。I-001等の解決済み項目は既存回帰結果で維持を確認し、無駄に再設計しない。全コード監査の現版と基準版の集計、PROJECT_STATUS、TEST_AUDIT、SEARCH_PERFORMANCE_AUDIT、SECURITY_DEPENDENCY_AUDIT等を差分更新。残課題を優先順と再開位置で明示。
- 各slice対象テスト、最終Linux Core全suite（356件基準）、Release solution cross-build、git diff --check、migration/rollback/実SQLite、fake API/IPC、可能なFDD/SCDとhash、Windows test compile、差分レビュー。実Google API/OAuth/実ユーザーDB/Actions禁止。main変更/PR merge/release禁止。独立commit [skip ci]、可能ならci.skip付きPush、remote SHA一致確認。
- 報告：監査完了/部分/未調査（基準と追加版を区別）、A/B/C/Dごとの実施内容/未達、具体的修正/試験/性能、配布確認、テスト件数/失敗/skip、build、Cloudで残る作業、Windows専用受入、commit/Push。全コード監査とCloudで可能な機能実装/合成検証が完了するまではローカルCodexへ移行しない。