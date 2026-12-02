# Phase 0F: 検索・パフォーマンス監査

監査日: 2026-12-01。コード静的監査と `/tmp` の合成SQLiteプローブを実施。プローブはMicrosoft.Data.Sqliteを使うが現行Repository/ViewModelを実行しておらず、アプリ性能測定ではない。

## 現行検索契約

`MainViewModel.CalendarNavigation.SearchEventsAsync`はFilterの範囲でRepositoryからイベントを読み、`RecurrenceExpansionService.ExpandForRange`で全対象の系列をメモリ展開し、hidden calendar/day-cell directive/kindを絞ってから`CalendarEvent.SearchText` (`Title + Description + Location`, `CalendarEvent.cs:126`)に対する1つの連続文字列`Contains(CurrentCultureIgnoreCase)`を実施し、日時/件名順に全件配列化する (`CalendarNavigation.cs:162-197`, `CalendarEvent.cs:126`)。

- Day/Month/Year/Custom範囲を持つ。Custom終端は選択日の翌日まで、Allは1900-01-01以上2100-01-01未満。Allはcalendar database実データの全件ではない (`CalendarNavigation.cs:199-220`)。
- CalendarId指定時はhidden calendarでも選択対象に含み、指定なしではvisible calendarのみ。Schedule/Todoのkind filter、day-cell directive除外がある。
- 検索はtitle/description/locationのsubstring。空白区切りAND/OR、除外、タグ/priority/progress、Unicode NFKC、ひらがな/カタカナ正規化を行わない。空白などは連続部分文字列の一部として扱う。
- Recurrence masterを指定期間で展開し、例外を評価してから検索する。広範囲では結果配列と展開配列の両方をメモリ上に持つ。`SearchEventsAsync`と`ExpandForRange`にはCancellationTokenがない。
- Quick searchはgeneration/query/view/year guardで古い検索結果をcommitしない (`MainViewModel.Search.cs:10-76`)。ただし古いDB query/recurrence計算そのものは中止しない。EventList dialogもgeneration guardを持つ。`QuickSearchConcurrencyRegressionTests`はbehavioral fixture; `EventListSearchConcurrencyRegressionTests`の一部はソース文字列/assertion順の構造テストであり実動作保証の代替ではない。
- UI DataGridは標準control、結果はObservableCollectionへ全件置換される。UI container virtualizationが有効でもdata virtualization/page limitは確認できず、全検索結果はmemoryに存在する。Microsoft WPF docsもUI virtualizationとdata virtualizationを区別する。
- MainViewModelにはcalendar refresh取消、navigation debounce/prefetch、25件snapshot cacheがあり、同一範囲の移動を減らす保護が存在する (`CalendarNavigation.cs:566-608,780-943,972-1005`)。これらはcalendar navigation向けで、全期間検索は対象外。layout/refreshは`CalendarNavigation.cs`関連処理・`CalendarNavigationPerformanceRegressionTests`, `MonthViewFastPathSourceTests`参照。

## 合成SQLite provider probe

一時console app(`/tmp/renewal-search-probe`, repo外)を.NET 10.0.101で実行。現行package versions: `Microsoft.Data.Sqlite 10.0.8`, `SQLitePCLRaw.bundle_e_sqlite3 3.0.5`; runtime 10.0.1、provider SQLite 3.53.4。合成events DBに1000/10000/100000行をtransaction insert。title/description/locationは定型synthetic text、全行の1/1000 descriptionに`renewal marker`を含める。各サイズでSQL LIKE `%renewal%` (3列OR)とFTS5 unicode61 MATCH `renewal`を各6回実行。FTS index構築時間は測定に含めない。以下は6回総時間で、median/p95/peak memoryは未計測。

|行数|LIKE matches|LIKE 6回|LIKE plan|FTS5 matches|FTS5 6回|
|---:|---:|---:|---|---:|---:|
|1,000|1|1.24 ms|SCAN events|1|0.20 ms|
|10,000|10|11.61 ms|SCAN events|10|0.31 ms|
|100,000|100|64.27 ms|SCAN events|100|0.47 ms|

probe初回ビルドでは一時プログラムの`sqlite3_libversion()`表示型がコンパイルできず、SQLite version取得を`SELECT sqlite_version()`へ変更して再実行した。アプリコードへの影響はない。

これは同じprovider/bundleでFTS5拡張を作成できる確認と、単純token searchの予備比較。ContainsのCurrentCultureIgnoreCaseとは検索意味が違い、実アプリ、文字列分布、series展開、index更新、Cold cache、1-2文字/日本語検索を測っていない。FTS採用やユーザー実行速度の結論ではない。現行アプリと別に起動したprobeである。

## 推奨検索構成

1. Filterを明示型にし、現在のYear/Custom/calendar/kindの意味をcompatibility testで固定する。Allは「全DB範囲」か、範囲を選ばせるかをユーザー仕様として決める。1900-2100はUIにも表示。
2. DBは期間/visible calendar/todo flagで候補を先に絞り、必要なrecurrence mastersとexceptionsだけを取得する。seriesを表示対象期間で展開した後、candidate IDsに対して検索用textを照合する。regular occurrencesをDBへ大量保存しない。
3. `CancellationToken`をUI debounce/search coordinator -> Repository query -> recurrence iterator -> sorting/result publicationに伝播し、generation guardを維持する。generation mismatch後も仕事継続という重複をなくす。
4. 日本語正規化は原文を変更せず検索専用field/indexで行う。NFKC、case fold、ASCII/fullwidth、ひらがな/カタカナ、Unicode mark、word/token semanticsを仕様化し、誤一致とsubstringを分けてテスト。
5. FTS5案: event ID/contentを同期するexternal-content FTS table、insert/update/delete triggersまたは同一write transactionのupdater、migration rebuild/integrity check/backup restoreを検討。`unicode61`はtoken search用候補、`trigram`はsubstring候補だが短語やUnicode segmentationのcompatibilityをprovider上で試験する。1-2文字語はbounded LIKE/Contains fallback、FTS syntaxはparameterization/escapingを必須とする。採用前に100k fixtureでwrite cost/storage/index consistencyを測る。
6. Search resultはlimit/page + total count、WPF container virtualizationとdata paging両方、selection retentionと日付遷移を設計。debounceはIME composition終了後。SortはDBまたは段階結果でメモリ上全件sortを避ける。
7. Prefetch/month cacheを検索結果へ流用せず、memory capとcancellationで設計。Search telemetryはPII本文を記録せず件数/時間のみ。

## 再現/受入れ計画

- Repoの既存SDK設定を使いWindows/Linux CI候補用のCore projectへprovider query/recur fixtureを移すのは後続実装Phaseで検討。本Phaseではproduction/test sourceを変更していない。
- benchmark fixture: 1k/10k/100k/1M、自然文日本語/英数字/記号/同語率、event/description/location、recurrence density・exceptions、delete/update頻度を固定。Warmup 3回+10回median/p95、process allocation/peak RSS、SQLite query plan、DB/FTS sizeを記録。
- Functional compatibility: partial substring、multiword ordering/AND、case/width/kana、accent, emoji, SQL special chars, 1-2 chars, all-day/date boundaries, deleted/moved recurrence exceptions, hidden calendars, 1900/2100 edges, cancellation/stale result, pagination/selection.
- 暫定目標案: 10万通常event/年検索で1秒以内median、取消応答200ms以内、検索更新後のpeak memory増分100MB以内。これはCloudの単純probeから出た実測値ではなく、仮の製品受入れ目標。Windows基準機とデータ分布合意後に改訂する。

## 資料と外部比較

確認日2026-12-01。
- [SQLite FTS5](https://www.sqlite.org/fts5.html): query syntax、unicode61/trigram tokenizer、external content/update/delete pitfalls、rebuild/integrityを確認。
- [SQLite Online Backup](https://www.sqlite.org/backup.html): snapshot手法、オンラインcopyの対象。
- [SQLite WAL](https://www.sqlite.org/wal.html): concurrencyとsame-host制約。
- [WPF controls performance](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/optimizing-performance-controls): UI virtualizationとdata virtualizationの違い、bound ListBox/ListView defaults。
- [WPF UI Automation](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/controls/ui-automation-of-a-wpf-custom-control): automation peerの役割。
- OSS候補のREADME/license比較は`UI_UX_AUDIT.md`。KOrganizerのcalendar/ToDo統合、WPF UIのtheme/navigation/control feature descriptionを比較。実装コードのレビュー・移植はしていない。

## Phase 0F判定

現行検索意味、1900–2100境界、展開後メモリ検索、generation guardとcancel不足、virtualization/data pagingの差を確認した。providerのFTS5機能と小規模synthetic SQL probeを確認したが、アプリ性能は未測定。検索監査成果は完了、実測ベースライン・最適化実装・Windows UX性能検証は未完了。

## Phase 4A–4B実装・合成ベンチ結果（2026-12-02）

対象は開発開始SHA `52fb484ea24de4c859ff77da13c72373362b3c19`、指示書SHA `9e00616e3e75f91f920f4632d0fb4e0d0148eef0`。`CalendarEventSearchService`を`FavGCalSchedulerClone.Core`へ抽出し、WPF Appは同じ本番サービスを使用する。検索契約（`SearchText`連続部分文字列・CurrentCultureIgnoreCase、calendar/kind/directive、期間、日付/件名順）を維持する動作テストを追加した。

検索候補はSQLiteからcalendarと時間範囲で先に絞る。SQLiteに4つの非破壊`IF NOT EXISTS` indexを追加。通常のDay/Month/Year/Customは時間重複候補を取得し、検索後に繰り返しを展開する。Allでは単発イベントを保存期間全体から読み込み、繰り返しだけ1900-01-01〜2099-12-31の範囲へ制限し、展開は合計50,000 occurrence budgetで止める。結果に展開範囲/上限到達を保持し、UIに説明する。範囲外の単発予定を含める動作は合成テストで確認。Allで繰り返し予定が完全な全期間検索になるわけではない。

ViewModel、Dialog、Repository、recurrence iteratorにCancellationTokenを伝播し、検索置換/消去/終了時に旧要求をキャンセルする。generation guardも維持する。Ical.Net列挙はライブラリ呼出しの最中まで強制中断できる保証はなく、Windows UI実時間の応答は未確認。

### 合成SQLiteベンチ

`scripts/search-benchmark.sh`が一時DBへ合成eventをseedし、同じ本番`CalendarEventSearchService`を使って全件candidate経路とcalendar前絞り経路を比較する。1回warm-up後4回を計測し、median、p95（4サンプル中の最大）、managed allocation、query plan、追加index build時間/サイズを記録する。runtime .NET 10.0.15、Debian 13、SQLite 3.53.4。各規模で結果ID一致をassertした。

|合成件数|選択calendar内検索結果|全候補 median / p95|calendar前絞り median / p95|割当量 全候補 / 前絞り|
|---:|---:|---:|---:|---:|
|1,000|1|11.724 / 46.660 ms|4.146 / 4.222 ms|1,700,976 / 868,904 bytes|
|10,000|10|179.185 / 247.271 ms|55.330 / 78.811 ms|17,085,848 / 8,694,208 bytes|
|100,000|100|705.629 / 726.368 ms|322.626 / 323.919 ms|169,050,572 / 86,024,944 bytes|

100kで追加index build 83.944 ms、index増分8,032,256 bytes、全DB 50,126,848 bytes。All範囲の実際のcalendar query planは`ix_events_calendar_utc_all`を使用する。日付範囲検索用のrecurrence/exception indexは作成されるが、このAll-only性能比較では使われない。これは半数が選択calendarという単純合成分布の測定で、実データ・実ユーザーの性能保証ではない。4測定のみでp95推定は粗く、1k基準経路のp95には約47msの外れ値がある。実検索文字列は引き続き全取得候補のメモリ上で`Contains`し全件をsortする。

FTS5/trigramは不採用。現在のCurrentCultureIgnoreCase連続部分文字列、日本語、1〜2文字検索との同値性と誤落としなしが確認できず、DB候補の追加最適化に用いると既存契約を壊す懸念がある。Paging/data virtualization、text index、1M・再帰密度別ベンチ、Windows UX応答計測は未完了。検索速度改善は候補取得とcalendar前絞りまでで、全件文字列処理と結果配列のメモリ使用を残す。

## Phase 4A–4B判定

Core検索サービス移設、キャンセル伝播、Allの単発データ範囲補正/recurrence上限、SQLite calendar候補絞りと合成benchmarkは実装・Cloud検証済み。Paging/FTS、Windows体感測定、検索契約の日本語正規化刷新は行っていないため、検索刷新・高速化を全面完了とは扱わない。


## Phase 3B final handoff check (2026-12-02)

`MainViewModel.Search.RunSearchForYearAsync` calls `MainViewModel.CalendarNavigation.SearchYearEventsAsync` → `SearchEventsAsync`: repository range load, full in-memory recurrence expansion, visibility/kind filtering, then `SearchText.Contains(CurrentCultureIgnoreCase)` and in-memory sort. Generation guards discard stale results, but this path still passes no `CancellationToken`; long work continues after supersession. No search implementation changed in this phase. Search restart boundary: extract a platform-independent range/query/recurrence coordinator with cancellation propagated through repository and expansion; then compare FTS5 trigram/substring (short-word fallback) against current Japanese substring semantics using existing contract tests.

## Phase 4C実装差分 (2026-12-02)

`CalendarEventSearchService.SearchAsync`はAllだけでなくDay/Month/Year/Customのrecurrence展開にも50,000作業候補上限を渡すよう変更した。`RecurrenceSetExpander`はRRULE/RDATE/EXRULE/EXDATE候補を作業budgetへ数え、EXRULEの高頻度列挙と巨大な明示日付列の無制限処理を制限する。展開上限超過時は従来どおり系列マスター/例外を確認用に返し、`WasRecurrenceExpansionTruncated`をtrueにする。カレンダー画面側の通常展開にはこの検索上限を適用しない。DateTimeOffset subtractionのunderflow時は最小値へ飽和する。

追加動作テスト: `CustomRange_BoundsRecurrenceExpansionAndReportsPartialResults`、`RecurrenceExpansion_BoundsExclusionRuleWorkToo`。検索ViewModelは実行中状態と明示キャンセルcommandを提供し、世代が古くなった検索例外を画面へ出さない。詳細検索一覧も中止ボタンを追加した。

未完了: 結果全件のメモリsort/materializeとdata pagingは残る。DataGridのUI virtualizationは共通Themeで明示したが、これはdata virtualizationではない。ページ移動/結果件数の契約や同一検索snapshotの継続表示は今回未実装。100k/日本語/recurrence densityを含む同一production benchmark 10 trialは未実行。Ical.Net iterator内部の非協調処理はCancellationTokenで強制停止できない。

## Phase 5C 検索結果paging follow-up (2026-12-02)

EventListDialogは安定順序 (Start, Title, Id) の検索結果を200件ごとにページ移動でき、表示範囲・総数・ページ番号・現在ページの選択数を表示する。ページを移動すると選択を解除し、一括変更/削除は現ページ内の明示選択だけを対象とする。paging stateのCore testsは0/1/400/401件、次ページとresetを検証。

これはUI pagingである。SearchAsyncの全件materialize/sort/結果保持は残り、DBからのchunk取得、snapshot continuation、bounded first-pageは実装していない。従って検索ピークメモリや初回表示時間の改善を主張しない。Core.Testsは325/325 pass。WPF操作実機未実施。

### Synthetic benchmark rerun (2026-12-02)

`TZ=Asia/Tokyo DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH ./scripts/search-benchmark.sh` succeeded on Debian 13, .NET runtime 10.0.15, SQLite 3.53.4, one warmup and four measured runs per variant. At 100k synthetic events (100 selected-calendar candidates), reference median/p95 was 678.6/698.2 ms with 169.1 MB median allocation; calendar-prefilter median/p95 was 331.8/345.5 ms with 86.0 MB. This repeats the existing repository-level prefilter comparison; the new UI paging does not change those measurements or reduce full-result materialization. Corpus is synthetic and does not model recurring density/Japanese query distribution.


## Phase 7C・8A 検索実装と計測（2026-12-02）

`CalendarRepository.SearchEventsPageAsync`は単一SQLite deferred read transaction内で候補抽出、COUNT、SHA-256結果fingerprint、LIMIT/OFFSETによるpage fetchを行う。検索の既存.NET semanticsはSQLite connection-local UDFで適用し、結果順は`start_utc_ticks`, `CurrentCultureIgnoreCase title`, `Ordinal ID`。ページ毎にcountとfingerprintのためmatched rowsを全走査する。DB編集を検出したら先頭へ戻す。

繰り返し/例外が候補にあるrangeは既存`SearchAsync`へfallbackし、recurrence expansion正確性を維持する。通常予定はSQL LIMIT/OFFSETを使う。検索語と日セルdirectiveはSQLite connection内のC# UDFとしてfilterし、FTS/SQL native search indexは未導入。Windows実利用体感、1M件、密なrecurrenceは未計測。

合成SQLite benchmark (`scripts/search-benchmark.sh`, .NET 10.0.15, Debian 13, SQLite 3.53.4, warmup 1・測定4回)で、All範囲・表示work calendar全件（50/500/5,000/50,000件）の先頭200件IDを既存全件検索と照合。fresh runの中央値/p95/managed allocationを以下に記録する。p95は旧全件検索で7.27 / 214.09 / 701.05 ms、SQL pageで34.17 / 85.21 / 182.33 ms。1k page p95は4-run中の外れ値を反映する。

| DB rows | 旧全件検索(中央値 ms / allocation) | SQL page(中央値 ms / allocation) | 照合 |
|---:|---:|---:|---|
| 1,000 | 6.96 ms / 1,702,048 B | 3.28 ms / 745,528 B | 先頭200 ID一致 |
| 10,000 | 164.85 ms / 17,087,048 B | 49.17 ms / 5,461,960 B | 先頭200 ID一致 |
| 100,000 | 643.45 ms / 169,052,304 B | 177.34 ms / 52,626,080 B | 先頭200 ID一致 |

性能値はCloud synthetic datasetに限り、本番データやWindows PC性能を代表しない。COUNT/fingerprintが候補/一致rowをscanするためmanaged allocationは全row数に比例しうる。SQL pageからmaterializeする結果は200件以下。

## Phase 8K one-pass snapshot benchmark (2026-12-02)

`CalendarRepository.SearchEventsPageAsync` now increments result count while computing the ordered fingerprint in the existing matched-row scan; the separate `COUNT(*)` query is removed. Results are from the production query path on synthetic SQLite, Debian 13, SQLite 3.53.4, .NET 10.0.15, 1 warmup + 4 measured runs. All tested result IDs/order matched. At 100k total / 50k selected-calendar rows, first-page median was 160.47ms / 52,431,372 allocated bytes before vs 152.05ms / 32,624,208 after (~5.2% faster, ~37.8% fewer managed allocations). Next page was 151.88ms vs 156.19ms (~2.8% slower) with ~37.8% fewer allocations. At 1k, the new route was slower; at 10k first-page time was also slightly slower. These synthetic results support the allocation reduction but do not establish consistent latency improvement. Search culture/Japanese corpus, recurrence density, cancellation under load, Windows UI, and larger datasets were not covered. Existing full recurrence fallback remains.

## Phase 8Q C3: 再帰検索の本番経路測定（2026-12-02）

`/tmp/phase8qr-bench` の一時.NET 10 console probeを用い、アプリと同じ`FavGCalSchedulerClone.Infrastructure.CalendarRepository`、`CalendarEventSearchService.SearchPageAsync`、再帰展開器を合成SQLite DB上で実行した。100件の日本語日次RRULE series（各COUNT=365）、10件の移動例外、各seriesのRDATE/EXDATE/EXRULEを投入。`Year=2026`, calendar `work`, query `日本語`でfirst pageとsnapshot token付きnext pageを連続照会し、warm-up 1回後5回計測した。各first/next pageのfull recurrence snapshotは一致、35,788件、truncated=false。SQLite fileは終了時に削除した。

| 経路 | median | p95 (5回の最大) | 平均managed allocation |
|---|---:|---:|---:|
| first page | 190.79 ms | 522.15 ms | 246,937,633 bytes |
| next page | 183.19 ms | 289.14 ms | 246,931,795 bytes |

この測定はLinux Debian 13 / .NET runtime 10.0.15、合成データだけの単一環境であり、ユーザーDBの性能保証ではない。大きなallocationと一部遅延が見られるため、再帰検索は実用性能の改善対象とする。ただし検索間の安全なcache invalidation epochが全CRUD/sync/import/bulk/restore writerに存在することは確認できない。古い結果を返す危険のあるcacheは導入せず、50,000 work budget、結果の正確な再展開、cancellation、snapshot比較を維持する。次の最適化は、同一read snapshotの中でexpanded resultsを再利用できる境界を設計し、ID順/例外/TZ/culture一致の測定で検証する必要がある。


## Phase 9A: recurring search allocation and dense calendar display (2026-12-02)

`FavGCalSchedulerClone.SearchBenchmarks` now has a reproducible `--recurrence` mode, invoked by `TZ=Asia/Tokyo DOTNET_ROOT=/workspace/.dotnet PATH=/workspace/.dotnet:$PATH ./scripts/search-benchmark.sh --recurrence`. It uses a temporary SQLite DB and the production `CalendarRepository`, `CalendarEventSearchService`, recurrence expander and page snapshot path. Setup/IO is outside timed calls. Fixture: 100 work-calendar daily `COUNT=365` Japanese series, every tenth with RDATE/EXDATE/EXRULE and a moved exception, reminder lists and Asia/Tokyo metadata, one selectively matching title. One warmup and five measured calls per mode; forced full GC before each sample; elapsed time and `GC.GetTotalAllocatedBytes` (cumulative managed allocation, not peak RSS) were measured. Runtime .NET 10.0.15, Debian 13, SQLite 3.53.4, `TZ=Asia/Tokyo`, invariant culture (`CultureInfo.Name` empty). Legacy and changed results were compared by count, ordered IDs, timestamps, recurrence identity, flags, reminders and page snapshot token; truncation remained false. All-result SHA-256 was stable per query.

The optimized search evaluates calendar/kind/directive/text matching on a recurrence master once before cloning its generated occurrences, while testing each stored exception against its own fields. It still expands all series and retains the same shared 50,000 work budget/cancellation behavior; this does not cache results or reduce recurrence iterator work. `EventSearchRange.All` retains expand-then-filter and pre-filter distinct ordering to avoid changing its outside-horizon de-duplication behavior. `SearchAsync` range search results matched the legacy path exactly.

| Query | Legacy full search median / mean allocation | Filtered expansion median / mean allocation | Legacy first page | Current first page | Legacy next page | Current next page | Result count |
|---|---:|---:|---:|---:|---:|---:|---:|
| `日本語` (all 100 series match) | 212.81 ms / 230,414,320 B | 191.36 ms / 228,359,419 B | 152.65 ms / 240,912,515 B | 134.41 ms / 238,890,518 B | 153.77 ms / 240,912,464 B | 127.08 ms / 238,890,221 B | 36,510 |
| `日本語 対象` (one series matches) | 145.70 ms / 228,515,632 B | 62.14 ms / 179,316,424 B | 147.24 ms / 228,625,331 B | 62.23 ms / 179,438,496 B | 158.87 ms / 228,627,778 B | 62.52 ms / 179,438,216 B | 365 |

For the selective Japanese query, measured allocation fell about 21.5% and the median duration fell about 57% in this synthetic fixture. When every series matched, allocation fell under 1%; first-page median time was slower in this run, while full-search and next-page medians improved. Five runs have substantial timing noise (including several p95 outliers); these are comparative Cloud measurements, not Windows/user-data performance claims. Both first/next-page counts, IDs/order, and snapshot tokens matched.

A second measurement used the production display expander over a 42-day month grid with one `FREQ=MINUTELY;COUNT=50000` series. Before, unlimited expansion returned 50,000 occurrences at 56.90 ms median / 119,948,320 B mean allocation. The new display cap (10,000 work items) stopped that series at 5.84 ms / 16,890,776 B and retained the series master as a visible partial indicator; the result reports `WasTruncated=true`. Calendar UI now surfaces a Japanese status message explaining that only the series-level item is displayed and some occurrences are absent. This intentionally trades complete rendering of pathological dense series for bounded work and explicit notice; Windows UI behavior and an appropriate user-configurable threshold remain unverified.

No recurrence cache was added. No recurrence library, recurrence semantics, generated event fields, budget, or cancellation rule was relaxed. `scripts/search-benchmark.sh` forwards CLI arguments so the benchmark mode is repeatable.
