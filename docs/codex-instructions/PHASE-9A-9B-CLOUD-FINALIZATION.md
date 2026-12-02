# Phase 9A～9B：性能・残存不具合の閉鎖とCloud引継ぎ判定
COMMON.md、PHASE-8Q-8R-AUDIT-FIRST.mdを参照。本書優先。原則GPT-6 Luna・軽、必要時のみ中、上位モデルは明示許可なしに使用しない。実モデル確認不能なら断定しない。Cloudで可能な作業を完了してからローカルCodexへ引継ぐ。途中確認不要。

## 1. 開始基準・作業範囲
renewal/develop開始SHA b75bfa2e15c9bfd504abbf06187c15df298dc1ec、main ec1ebc34f290ef42844c4c852f7da2057bd3255a。AGENTS.md、remote、作業ツリー確認。instructions参照専用。GitHub上で前回開始31faf64から5 commits ahead/0 behind、正しい履歴でPush済みと確認。PROJECT_STATUSの旧remote分岐/push未確定の記述は歴史的観測として区別し、最新節に確認結果を追記する。force push/rebase/reset/既存変更破棄禁止。
現行369/369静的監査完了（tracked370のうち台帳自身1件を除外）、Core433 pass、Windows cross-build 0 warning/error、PowerShell license fixture、FDD/SCD各18依存UNKNOWN0/全hash確認済み。Windows実行は未達。今後は全ファイル監査を繰り返さず変更箇所・影響範囲を再監査し100%の台帳網羅性を維持する。新規追加/変更の静的監査とWindows受入は分ける。
A=繰返し検索の実測性能改善、B=既知残存不具合と合成試験、C=配布/仕様/品質の最終ゲート。大規模な設計刷新や追加機能の拡大は不要。各slice独立commit。実装済み機能を再実装せず、具体的な未達を閉じる。A/Bが一部未達でも独立作業は中断しない。

## 2. A：繰返し検索の割当量を実測して削減（主要工程）
前回100 daily RRULE series、10 moved exceptions、RDATE/EXDATE/EXRULE、日本語query、Year2026/work、35,788結果、truncation=false。5測定のfirst median190.79ms/p95 522.15ms/mean allocated246,937,633B、next183.19ms/289.14ms/246,931,795B。累積managed allocationでありpeak working setではない。前回probeは/tmpのみなので、同等fixtureを既存SearchBenchmarksへ再現可能なmodeとして追加し、変更前を同じ環境で測り直す。SDK/runtime/SQLite/TZ/culture/seed/選択件数/ページID・順序/回数/GC条件を記録。元の通常検索benchmarkを維持。
- RecurrenceExpansionService.Cloneは全occurrenceにmutable CalendarEvent/新GUID初期化、Reminder list/metadataコピー、RecurrenceJson再正規化、日時等を生成し、その後SearchAsyncで検索文字列生成/全件sort、Snapshotで行ごとの文字列/UTF8 bytes生成を行う。RecurrenceSetExpanderのIcal.Net iterator/TZ処理も候補。これらは仮説であり、まず実際のallocation/CPU profileまたは段階別計測で寄与を特定。測らずに主要原因と断定しない。
- 優先は同じDB snapshot内の処理改善（不要な一時object/文字列/二重sort/再正規化、series単位で共通の検索predicateの計算、軽量なoccurrence projectionからpage200だけ完全materialize等）。既存全件SearchAsync/通常calendar/通知のmutable clone独立性と契約を保つ。通知や編集用イベントのGoogle reminder metadata/dirty fields/TZ/例外/ToDoが欠落・共有変異しないこと。軽量化する場合も生成ID、full snapshot、件数、filter、stable sort、partial/truncation、予期せぬ壊れた系列の表示、日セルdirective、全範囲outside-horizon singletonを一致させる。Ical.Netを勝手に置き換えない。予算計数とcancelを弱めない。
- 安全なページ間cacheは必須としない。DB mutation/sync/bulk/import/restore/settings/filter/culture/TZ等の全更新経路に対し、同じ読取snapshotから必要な候補field/identityを厳密に照合できる場合だけ、寿命/件数/メモリ上限付き再利用を検討。証明できなければ再展開を維持し、割当量削減に集中。全writer/schemaの大規模変更をこの目的だけで行わない。bulk editのtransaction CASは維持。
- 変更前後を同じデータ/同じ出力で比較。first/nextページ、通常1k/10k/100k、日本語・大文字小文字・culture、終日/複数日/DST、例外/削除/移動、RDATE/EXDATE/EXRULE、malformed、上限/cancel/reader解放を合成テスト。候補35,788件の全結果ID/順序/重要field/total/truncationを旧経路と照合。再現可能なbenchmarkをGitに残す。割当量の有意な削減を目標とし、例えば30%以上は目安であって未測定の保証/ユーザー要求ではない。時間が悪化した場合は条件と理由を記録し、性能だけで正確性を犠牲にしない。改善が立証できない変更は採用しない。
- I-020 通常カレンダー表示は現ExpandForRange int.MaxValueのまま。高密度recurrenceで月/週の負荷を合成測定。無制限workで表示が停止し得る場合は表示の正確性・partial通知を含む最小の安全策（有界展開/取消/明示的な部分表示）を評価し、本番で静かに予定を消さない。変更が仕様選択を必要とする場合は具体的な選択肢と影響を記録。I-009/011/020に実測を反映。A独立commit。

## 3. B：既知残存不具合を具体的に閉鎖
### B1 I-035 テストfixture/時間依存（必須）
新規指摘のGoogleCalendarSyncServiceTests.cs等のGUID temp DB/json/sidecar残留と時間依存testを対象にする。実際にCore-linked suiteのtemp rootを隔離して残留を再現、所有pathをfixtureのDispose/DisposeAsync/finallyで回収しSQLite poolを解放、並行fixtureに影響しないことを確認。全temp directoryやユーザーDBを掃除しない。Task.Delayのrace同期をTCS/barrier等で決定的にできる箇所を最小修正。timeoutは安全な試験終了のため残す。Coreの対象testを反復し失敗/残留を検査、Windows-onlyはcompileと後日実行を分ける。既に直したI-034を繰り返さない。
### B2 I-030 例外表示・I-018 DST・I-029 旧設定
AsyncRelayCommandの本番全生成箇所を検索し、onExceptionなし/handler failure/想定取消の契約を確認。実際に無表示になる操作を再現可能な範囲で検証し、利用者向けエラーと安全なログ（予定本文/token/raw exceptionを無条件に出さない）を既存処理で統一。取消を不具合扱いしない。WPF非依存の命令実行testが可能なら本番クラスをリンク。Windows UIは別受入。
GoogleCalendarTimeZone.TryCreateDateTimeOffsetはDST overlap時にpreferredOffsetがない/候補外だと既定offsetで確定する。既存予定のpreferred保持、無効時刻拒否、非曖昧/終日/JSTを維持し、新規・時刻変更で曖昧な場合は2候補（offsetと対応instant）から利用者が明示選択できる編集経路を追加。schedule/ToDo/recurrence scopeの関連callerを確認し、内部mapper/既存保存データの挙動を一律変更しない。合成TZ fixtureで両候補の往復/取消/既存時刻維持、Windows dialog test source/compile。旧Toast settingは読み込み互換を確認し未使用と実装済みpopupを明記、既存設定の無断削除なし。
### B3 同期・復元・通知の具体残件
I-002/004/005の残るcreate entry/restore/recurrence split/restart matrix、承認後のlocal/remote変更とtoken/CAS保護を対象に、未実施テストを列挙して高リスクの本番経路で合成SQLite+fake API試験。既存個別one-use approval、stable ID、Held照合、重複/孤児診断を維持。安全に判定不能な重複/孤児/別bindingは理由と手動復旧手順を明示し保留（別ID POST/自動削除/全体上書き禁止）。I-004 text-only mergeの拡張は信頼baseline/日時group/色の安全性が証明できる通常予定のみ。安全な保留を仕様として整理し、無理に自動mergeを増やさない。
I-016 Google HTTP 401/403/429/5xx/timeout分類とSDKの実retry契約を既存adapter fake handlerで確認。必要ならユーザー診断と既知安全な操作の上限付きretry/cancelを修正。POST結果不明の自動再送、412の無条件retry禁止。SDK挙動の証拠なしにretryを重ねない。
I-017/I-023/I-024: 4境界子process kill、永続journal、snooze atomic 3key、Delivered保存故障/Stop drainは実施済み。未達のrestore/notification/sync maintenance競合、shutdownのtask owner/例外/timeout、手動復元手順に絞る。実SQLite WAL世代とguardの追加試験は可能な小slice。markerを勝手に消さない。手動回復手順（候補全保存、世代確認、整合性確認、marker解除の判断、同期再開前確認）がREADMEに未記載なら追記。OS電源断/ACL/Windows popup/音は別。exactly-once保証なし。
Google認証は現行client_secret.json/OAuth broker/既存Calendar scopes/DPAPI CurrentUser/既存token保存先/single-account前提を維持。I-007 immutable account identity/multiple accountは追加scope等の仕様変更を要求する場合、現状guardの限界と利用者影響を明示し判断待ちに区分。無断変更なし。
B1/B2/B3は独立。各sliceで対象回帰を実施し、実際に残るCloud作業を具体化。新規の広範なリファクタ不要。

## 4. C：最終Cloud品質・引継ぎ判定
- ISSUE_REGISTER全36項目を最新source/testに照合。旧I-012 .NET9未対応、I-013/014/015未監査等の古い状態は、歴史を維持しつつ最新事実へ更新。各issueを(1)Cloud実装/合成試験完了 (2)具体的Cloud実装/試験残 (3)Windows専用受入 (4)仕様判断/技術制約に分類。未達を隠さない。暗号化/複数account/全面再設計のような追加仕様はユーザー判断として分ける。新たな無関係改善で終了条件を際限なく拡張しない。Cloud実施可能な未達をWindows専用にしない。
- release license UNKNOWN0は前回成功、過去18/18 UNKNOWNの原因は再現不能・未確定。assets-relative resolverを維持。license fileの存在と配布notice/法的再配布条件を区別し、現18 packageおよびSCD同梱.NET runtime/nativeライセンスの実ファイル/公式metadataを確認。必要なnotice/文書を配布成果物に含めるべき場合は既存licenseを改変せず対応。法的適合を保証しない。不明点を明示。NuGet公式feed 121行/32 unique match0 (2026-12-02T11:52:45Z取得)は版不変なら再利用。runtime/native実versionの公式advisory評価範囲を確認し未確認を明記。過去all-UNKNOWN原因究明だけのため繰返しpublishしない。Action pinは公式SHA確認時のみ、Actionsは起動しない。
- 変更箇所と影響範囲の静的再監査、現行台帳とgit ls-files突合（自己参照除外）、全件読み直し不要。変更済み最終HEADでLinux Core全suite（433基準）、Release Windows cross-build（必要時-m:1）、Windows test compile、関連PowerShell fixture、FDD/SCD manifest/license/hash、git diff --check、差分レビュー。独立review利用可能なら実施、不可能なら自己レビュー範囲明記。実Google API/OAuth/実ユーザーDBなし。GitHub Actionsなし。main変更/PR merge/release/署名なし。生成物は一時領域のみ。各commit [skip ci]、可能ならci.skip Push、remote SHA一致確認。
- Windows受入表を操作手順、前提、期待結果、失敗時証拠/安全な停止に整理。WPF 960/1180/1600 DIP、DPI/複数monitor/IME/high contrast、月予定キーボード/UIA/NVDA、QuickSearchボタン、tray/IPC/音、shutdown、DPAPI/ACL、既存client_secretとtoken移行、FDD/SCD起動・更新・復元・CSV実操作、実Googleは別承認。合成testの成功を実機成功としない。
- 最終報告: A同条件性能と正確性、B1/B2/B3の具体修正/実際のテスト、C分類・全test/build/publish・台帳維持・remote SHA。Cloud側で未達の実装/試験がある場合は具体path/関数/合格条件に絞る。Cloud完了条件を満たせた場合は「ローカル受入へ移行可能」と報告して停止（ローカル作業は実行しない）。Windows実機未実施だけならCloud工程未完としない。