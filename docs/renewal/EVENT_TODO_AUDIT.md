# Phase 0D: 日時・繰り返し予定・ToDo監査

監査日: 2026-12-01
対象: `renewal/develop`、開始HEAD `8005293ec0cde846551fb89da83c43996fed4f4e`。静的コードと選択した既存テストを確認。Google実データ/Windows実機は使用していない。

## 日時の契約

`CalendarEvent.Start/End`は`DateTimeOffset`。Google由来の開始/終了timezone idは`GoogleReminderMetadata` JSON内に保持され、`StartTimeZoneId`/`EndTimeZoneId`がその互換propertyを通じて読書きされる (`Models/CalendarEvent.cs:7-59`)。Repository round-tripとGoogle mapperの既存テストはtime zone ID維持を検証する。タイムzone IDの列分離は現状なく、metadata JSONのdeserialize/migration異常時にどう扱うかはRepository resilience tests範囲を再確認する。

終日予定はGoogle mapper/editorで日付範囲を扱い、UI表示は排他的Endから1日を引く。終日の日付を時刻付きinstantに誤変換しない契約を守る必要がある。時刻付き予定はUTC instantと元のwall clock timezoneの双方を保持する。時刻編集は`GoogleCalendarTimeZone.TryCreateDateTimeOffset`で指定zoneを解決し、DST gap（存在しないローカル時刻）を拒否する。DST overlap（曖昧時刻）は既存offsetが候補なら保持、それ以外は`GetUtcOffset`既定結果を採る (`GoogleCalendarTimeZone.cs:32-62`)。新規予定で曖昧時刻を選んだ際にどちらのoffsetを採るか、UIが説明する仕組みは確認できない。timezone未解決時にLocalへfallbackする一部経路や、Windows/IANA変換のOS差はWindows/Linux双方でテストすべき。

|境界|既存の扱い/テスト証拠|残る確認|
|---|---|---|
|終日開始/排他的終了|model display/editor/Google mapper|UTC offset切替・終日複数日・CSV往復・series exception|
|DST gap|`TimeZoneEditorRegressionTests`, `GoogleTimeZoneRoundTripTests`|実Windows timezone database/各zone|
|DST overlap|preferred offsetがあれば保持|新規日時の選択基準と表示/確認|
|IANA/Windows ID|相互変換を試し、Japan前提でTokyo fallback|ID消失・不正IDでのwarningとroundtrip|
|UTC/日付変更線|offset/ticksを保持する設計|跨日境界、極端offset、all-dayを含むmatrix|

## 繰り返し

`RecurrenceSetExpander`はIcal.Net 5.2.3のVEVENT/RecurrenceRuleを使い、RRULE複数・RDATE・EXRULE・EXDATEを評価範囲で展開し、duration分だけ前から候補を要求する (`RecurrenceSetExpander.cs:11-47,55-87`)。`RecurrenceExpansionService`は例外をOriginalStartと照合し、移動例外を範囲内に残し、削除例外は元出現を抑止する。復元不能なruleを黙って消さずmaster/例外を表示する保護がある (`RecurrenceExpansionService.cs:25-98,106-118`)。

`RecurrenceRuleHelper`にもRRULEの頻度/interval/count/until/BYDAY/BYMONTHDAY parsingとUI編集用の独自解釈がある。Ical.Net展開との二重ルール解釈があるため、編集時のunsupported part保持、COUNT/UNTIL境界、ordinals/複数ruleの一貫性をRFC 5545準拠fixtureで検証する。繰り返し出現は評価終端まで列挙し、結果を配列化する。通常の月/年範囲は有限だが、200年検索のような広範囲・高頻度系列では計算量とメモリを抑える上限/CancellationTokenが必要。

|RFC/Google概念|現行実装|監査評価|
|---|---|---|
|RRULE/RDATE/EXDATE|Ical.Net + `RecurrenceSetExpander`|基本的に範囲展開あり。形式全域の互換性は未保証|
|EXRULE|明示的に読込み/展開|古いiCalendar互換の挙動、Google export適合を個別確認|
|RECURRENCE-ID/OriginalStart|Local `OriginalStart`でmatch|時刻zone/offsetと終日matchの境界fixtureを追加|
|moved/deleted exception|移動を独立表示、deletedはmatch後抑止|孤児/親削除/異なるcalendarの不整合をDB側で診断|
|series split / scope edit|MainViewModel recurrence経路、regressionあり|分割前後のtoken/dirty/undo/例外IDを障害注入|
|unsupported/invalid rule|展開失敗時にmasterを表示|警告/修復導線は現行UIで別監査|

README.md:77-81と`docs/TESTING.md:98-102`は繰り返し予定の作成・詳細編集を正式サポート外と明記する。一方、内部実装はGoogle側既存seriesを表示/同期するためRRULE/EXDATE/exceptionの保護経路を持つ。したがって、内部互換動作を新規編集機能の正式サポートと混同しない。

既存テストで確認したカテゴリ: `RecurrenceExpansionServiceTests`, `RecurrenceRuleRegressionTests`, `RecurrenceSetRegressionTests`, `RecurrenceExceptionRecoveryRegressionTests`, `RecurrenceSplitRegressionTests`, `RecurrenceScopeTimeZoneRegressionTests`, `RecurrenceExDateTimeZoneRegressionTests`, `RecurrenceResilienceTests`, `GoogleTimeZoneRoundTripTests`, `TimeZoneDayShiftRegressionTests`。このPhaseでは実行していない。

## ToDo/タグ契約

ToDoはGoogle Tasks APIの別resourceではなく通常のCalendarEventに`#todo[優先度][進捗]%`markerを件名または説明内に保存する方式。priorityはA-Fまたは空、進捗は0-100にclamp、100%を完了と判定する (`TagService.cs:67-96,99-122,230-231`)。編集は既存markerを置換し、本文を保持する。互換性のためmarker形式、既存件名/説明、CSVでのTodoPriority/TodoProgress、同期時の通常CalendarEvent扱い、Undoを維持する必要がある。優先度なし・deadlineなし・通常予定との区別、複数markerなどの正式仕様はユーザー向け文書と照合する。

Todoは期限日をeventのStart/Endとして扱う箇所がある。完了後の期限変更、再開、削除、繰り返しToDo、通知clean-upとtimezone維持は別々に試験する。`TodoReminderCleanupTimeZoneRegressionTests`がreminder削除時にもtimezoneを保持することを確認している。優先度・進捗・タグを独立DB列にする案はmigration互換性とGoogle Calendar event payload保持方針を決めた後に検討する。

## 再設計/検証計画

- `LocalDate`相当の終日日付とinstant/zoneを分離する型をDomainに置き、表示timezone変換をUI境界へ閉じる。
- RRULEを生テキストで保持し、未対応要素を失わない。編集UIは変更可能範囲を明確にし、未対応要素があるruleは警告して安全な編集方法を提示する。
- recurrence evaluatorをWPFから独立させ、RFC fixtureでdate-only、TZID、UTC/Z suffix、DST、COUNT/UNTIL、RDATE/EXDATE、moved/deleted exceptions、series split、広範囲上限を検証する。
- ToDoのmarker decoder/encoderをcompatibility adapterとしてテストし、将来の内部型移行でも既存CalendarEvent/CSV/Google同期形式をround-tripする。
- 展開APIはrange、max occurrences、CancellationTokenを受け取り、計算中止・安全上限・継続表示の挙動を明示する。

## 参考資料

確認日: 2026-12-01。[RFC 5545](https://www.rfc-editor.org/rfc/rfc5545.html)はiCalendar形式のevents/todos、DATE/DATE-TIME、RRULE、RDATE、EXDATE、RECURRENCE-IDの仕様を確認。現行アプリの完全準拠を意味しない。Ical.Netは現行依存5.2.3 (`FavGCalSchedulerClone.App.csproj:17`)。

## Phase 0D判定

日時・繰り返し・ToDoの主要実装境界と代表テストを調査し、設計案・境界テスト計画を記録した。ローカルテストは実行していない。幅広いRFC/Google互換性、Windows timezone data、全操作scopeの検証は未完了。Phase 0Dの調査成果は完了、全面監査は未完了。
