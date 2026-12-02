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


## Phase 3B final handoff check (2026-12-02)

`MainViewModel.Search.RunSearchForYearAsync` calls `MainViewModel.CalendarNavigation.SearchYearEventsAsync` → `SearchEventsAsync`: repository range load, full in-memory recurrence expansion, visibility/kind filtering, then `SearchText.Contains(CurrentCultureIgnoreCase)` and in-memory sort. Generation guards discard stale results, but this path still passes no `CancellationToken`; long work continues after supersession. No search implementation changed in this phase. Search restart boundary: extract a platform-independent range/query/recurrence coordinator with cancellation propagated through repository and expansion; then compare FTS5 trigram/substring (short-word fallback) against current Japanese substring semantics using existing contract tests.
