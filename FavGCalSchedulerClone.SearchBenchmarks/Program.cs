using System.Diagnostics;
using System.Text;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

if (args.Contains("--recurrence", StringComparer.Ordinal))
{
    await RunRecurrenceBenchmarkAsync();
    return;
}

if (args.Contains("--persistence", StringComparer.Ordinal))
{
    await RunPersistenceBenchmarkAsync();
    return;
}

var report = new List<object>();
string? sqliteVersion = null;
foreach (var eventCount in new[] { 1_000, 10_000, 100_000 })
{
    var path = Path.Combine(Path.GetTempPath(), $"calendar-search-benchmark-{Guid.NewGuid():N}.db");
    try
    {
        var repository = new CalendarRepository(path);
        await repository.InitializeAsync();
        sqliteVersion ??= await GetSqliteVersionAsync(path);
        await SeedAsync(path, eventCount);
        await DropSearchCandidateIndexesAsync(path);
        var databaseBytesWithoutSearchIndexes = await GetCheckpointedDatabaseSizeAsync(path);
        var indexBuildTimer = Stopwatch.StartNew();
        await repository.InitializeAsync();
        indexBuildTimer.Stop();
        var databaseBytesWithSearchIndexes = await GetCheckpointedDatabaseSizeAsync(path);
        var visibleCalendars = new HashSet<string>(["work"], StringComparer.Ordinal);
        var filter = new EventListFilter(
            "meeting", EventKindFilter.All, EventSearchRange.All, new DateTime(2026, 1, 1));
        var reference = new CalendarEventSearchService(repository, filterCalendarCandidatesInRepository: false);
        var optimized = new CalendarEventSearchService(repository, filterCalendarCandidatesInRepository: true);
        var pageFilter = new EventListFilter("", EventKindFilter.All, EventSearchRange.All, new DateTime(2026, 1, 1));
        var pageExpectedIds = (await optimized.SearchAsync(pageFilter, visibleCalendars, _ => false)).Events
            .Select(item => item.Id).ToArray();
        var referenceTimes = new List<double>();
        var optimizedTimes = new List<double>();
        var referenceAllocations = new List<long>();
        var optimizedAllocations = new List<long>();
        var databasePageTimes = new List<double>();
        var databasePageAllocations = new List<long>();
        var oldPageTimes = new List<double>();
        var oldPageAllocations = new List<long>();
        var newPageTimes = new List<double>();
        var newPageAllocations = new List<long>();
        var oldNextPageTimes = new List<double>();
        var oldNextPageAllocations = new List<long>();
        var newNextPageTimes = new List<double>();
        var newNextPageAllocations = new List<long>();
        var oldAllPageTimes = new List<double>();
        var oldAllPageAllocations = new List<long>();
        var newAllPageTimes = new List<double>();
        var newAllPageAllocations = new List<long>();
        string[]? expectedIds = null;

        foreach (var (service, times, allocations) in new[]
                 {
                     (reference, referenceTimes, referenceAllocations),
                     (optimized, optimizedTimes, optimizedAllocations)
                 })
        {
            for (var run = -1; run < 4; run++)
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
                var timer = Stopwatch.StartNew();
                var result = await service.SearchAsync(filter, visibleCalendars, _ => false);
                timer.Stop();
                var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
                var ids = result.Events.Select(item => item.Id).ToArray();
                expectedIds ??= ids;
                if (!expectedIds.SequenceEqual(ids, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException($"Candidate filtering changed search results at {eventCount} events.");
                }

                if (run < 0) continue;
                times.Add(timer.Elapsed.TotalMilliseconds);
                allocations.Add(allocated);
            }
        }

        for (var run = -1; run < 4; run++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var timer = Stopwatch.StartNew();
            var page = await optimized.SearchPageAsync(pageFilter, visibleCalendars, _ => false, pageIndex: 0);
            timer.Stop();
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
            var pageIds = page.Events.Select(item => item.Id).ToArray();
            if (!page.IsDatabasePaged || page.TotalCount != pageExpectedIds.Length
                || !pageExpectedIds.Take(200).SequenceEqual(pageIds, StringComparer.Ordinal))
            {
                throw new InvalidOperationException($"Database page changed the first-page search contract at {eventCount} events.");
            }
            if (run >= 0)
            {
                databasePageTimes.Add(timer.Elapsed.TotalMilliseconds);
                databasePageAllocations.Add(allocated);
            }
        }

        var nextExpectedIds = pageExpectedIds.Skip(200).Take(200).ToArray();
        foreach (var run in Enumerable.Range(-1, 5))
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var timer = Stopwatch.StartNew();
            var oldFirst = await LegacySearchPageAsync(path, "work", 0, 200);
            timer.Stop();
            var oldFirstAllocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
            if (oldFirst.TotalCount != pageExpectedIds.Length
                || !pageExpectedIds.Take(200).SequenceEqual(oldFirst.EventIds, StringComparer.Ordinal))
                throw new InvalidOperationException($"Legacy first-page results differ at {eventCount} events.");

            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var newFirstAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var newFirstTimer = Stopwatch.StartNew();
            var newFirst = await optimized.SearchPageAsync(pageFilter, visibleCalendars, _ => false, pageIndex: 0);
            newFirstTimer.Stop();
            var newFirstAllocated = GC.GetTotalAllocatedBytes(precise: true) - newFirstAllocatedBefore;
            if (newFirst.TotalCount != pageExpectedIds.Length
                || !pageExpectedIds.Take(200).SequenceEqual(newFirst.Events.Select(item => item.Id), StringComparer.Ordinal))
                throw new InvalidOperationException($"New first-page results differ at {eventCount} events.");

            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var nextAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var nextTimer = Stopwatch.StartNew();
            var oldNext = await LegacySearchPageAsync(path, "work", 1, 200);
            nextTimer.Stop();
            var oldNextAllocated = GC.GetTotalAllocatedBytes(precise: true) - nextAllocatedBefore;
            if (!nextExpectedIds.SequenceEqual(oldNext.EventIds, StringComparer.Ordinal))
                throw new InvalidOperationException($"Legacy next-page results differ at {eventCount} events.");

            var newNextAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var newNextTimer = Stopwatch.StartNew();
            var newNext = await optimized.SearchPageAsync(pageFilter, visibleCalendars, _ => false, pageIndex: 1,
                expectedSnapshot: newFirst.SnapshotToken);
            newNextTimer.Stop();
            var newNextAllocated = GC.GetTotalAllocatedBytes(precise: true) - newNextAllocatedBefore;
            if (!nextExpectedIds.SequenceEqual(newNext.Events.Select(item => item.Id), StringComparer.Ordinal))
                throw new InvalidOperationException($"New next-page results differ at {eventCount} events.");

            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var oldAllAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var oldAllTimer = Stopwatch.StartNew();
            var oldAll = await LegacySearchPageAsync(path, "work", 0, Math.Max(1, pageExpectedIds.Length));
            oldAllTimer.Stop();
            var oldAllAllocated = GC.GetTotalAllocatedBytes(precise: true) - oldAllAllocatedBefore;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var newAllAllocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var newAllTimer = Stopwatch.StartNew();
            var newAll = await optimized.SearchAsync(pageFilter, visibleCalendars, _ => false);
            newAllTimer.Stop();
            var newAllAllocated = GC.GetTotalAllocatedBytes(precise: true) - newAllAllocatedBefore;
            if (!pageExpectedIds.SequenceEqual(oldAll.EventIds, StringComparer.Ordinal)
                || !pageExpectedIds.SequenceEqual(newAll.Events.Select(item => item.Id), StringComparer.Ordinal))
                throw new InvalidOperationException($"All-results search changed ordering/results at {eventCount} events.");

            if (run >= 0)
            {
                oldPageTimes.Add(timer.Elapsed.TotalMilliseconds);
                oldPageAllocations.Add(oldFirstAllocated);
                newPageTimes.Add(newFirstTimer.Elapsed.TotalMilliseconds);
                newPageAllocations.Add(newFirstAllocated);
                oldNextPageTimes.Add(nextTimer.Elapsed.TotalMilliseconds);
                oldNextPageAllocations.Add(oldNextAllocated);
                newNextPageTimes.Add(newNextTimer.Elapsed.TotalMilliseconds);
                newNextPageAllocations.Add(newNextAllocated);
                oldAllPageTimes.Add(oldAllTimer.Elapsed.TotalMilliseconds);
                oldAllPageAllocations.Add(oldAllAllocated);
                newAllPageTimes.Add(newAllTimer.Elapsed.TotalMilliseconds);
                newAllPageAllocations.Add(newAllAllocated);
            }
        }

        SqliteConnection.ClearAllPools();
        var candidateQueryPlan = await GetCandidateQueryPlanAsync(path);
        report.Add(new
        {
            events = eventCount,
            matchingSelectedCalendar = expectedIds?.Length ?? 0,
            databaseBytes = new FileInfo(path).Length,
            searchIndexBuildMilliseconds = indexBuildTimer.Elapsed.TotalMilliseconds,
            addedSearchIndexBytes = databaseBytesWithSearchIndexes - databaseBytesWithoutSearchIndexes,
            candidateQueryPlan,
            reference = new { medianMs = Median(referenceTimes), p95Ms = Percentile95(referenceTimes), medianAllocatedBytes = MedianLong(referenceAllocations) },
            calendarPrefilter = new { medianMs = Median(optimizedTimes), p95Ms = Percentile95(optimizedTimes), medianAllocatedBytes = MedianLong(optimizedAllocations) },
            streamedFirstPage = new { medianMs = Median(databasePageTimes), p95Ms = Percentile95(databasePageTimes), medianAllocatedBytes = MedianLong(databasePageAllocations), pageSize = 200 },
            oldCountAndFingerprintPage = new { medianMs = Median(oldPageTimes), medianAllocatedBytes = MedianLong(oldPageAllocations) },
            onePassFingerprintPage = new { medianMs = Median(newPageTimes), medianAllocatedBytes = MedianLong(newPageAllocations) },
            firstNextPage = new { oldMedianMs = Median(oldNextPageTimes), oldMedianAllocatedBytes = MedianLong(oldNextPageAllocations), onePassMedianMs = Median(newNextPageTimes), onePassMedianAllocatedBytes = MedianLong(newNextPageAllocations) },
            allResults = new { oldSqlPageMedianMs = Median(oldAllPageTimes), oldSqlMedianAllocatedBytes = MedianLong(oldAllPageAllocations), fullSearchMedianMs = Median(newAllPageTimes), fullSearchMedianAllocatedBytes = MedianLong(newAllPageAllocations), matches = pageExpectedIds.Length }
        });
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, $"{path}-shm", $"{path}-wal" })
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }
}

Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
{
    runtime = Environment.Version.ToString(),
    os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
    sqlite = sqliteVersion,
    warmupsPerVariant = 1,
    measuredRunsPerVariant = 4,
    query = "CurrentCultureIgnoreCase substring comparison over All range; synthetic events alternate work/personal calendars; every 1000th has meeting marker; streamed unfiltered first-page is compared to the existing full-search first 200 IDs",
    comparisons = report
}, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

static async Task SeedAsync(string path, int eventCount)
{
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Pooling = false
    }.ToString());
    await connection.OpenAsync();
    await using var transaction = connection.BeginTransaction();
    await using var command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = """
        INSERT INTO events(
            id, calendar_id, title, description, location, start, end, start_utc_ticks, end_utc_ticks,
            is_all_day, is_deleted, updated_at, updated_at_utc_ticks, is_dirty, is_todo_like)
        VALUES($id, $calendar, $title, $description, $location, $start, $end, $startTicks, $endTicks,
            0, 0, $updated, $updatedTicks, 0, 0)
        """;
    var id = command.Parameters.Add("$id", SqliteType.Text);
    var calendar = command.Parameters.Add("$calendar", SqliteType.Text);
    var title = command.Parameters.Add("$title", SqliteType.Text);
    var description = command.Parameters.Add("$description", SqliteType.Text);
    var location = command.Parameters.Add("$location", SqliteType.Text);
    var start = command.Parameters.Add("$start", SqliteType.Text);
    var end = command.Parameters.Add("$end", SqliteType.Text);
    var startTicks = command.Parameters.Add("$startTicks", SqliteType.Integer);
    var endTicks = command.Parameters.Add("$endTicks", SqliteType.Integer);
    var updated = command.Parameters.Add("$updated", SqliteType.Text);
    var updatedTicks = command.Parameters.Add("$updatedTicks", SqliteType.Integer);
    var timestamp = DateTimeOffset.UtcNow;
    updated.Value = timestamp.ToString("O");
    updatedTicks.Value = timestamp.UtcTicks;
    for (var index = 0; index < eventCount; index++)
    {
        var startAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(index % (365 * 24 * 60));
        var endAt = startAt.AddMinutes(30);
        id.Value = $"event-{index:D6}";
        calendar.Value = index % 2 == 0 ? "work" : "personal";
        title.Value = $"日本語予定 {index:D6}";
        description.Value = index % 1000 == 0 ? "meeting reference" : "議題と作業メモ";
        location.Value = "東京";
        start.Value = startAt.ToString("O");
        end.Value = endAt.ToString("O");
        startTicks.Value = startAt.UtcTicks;
        endTicks.Value = endAt.UtcTicks;
        await command.ExecuteNonQueryAsync();
    }
    await transaction.CommitAsync();
}

static async Task<(int TotalCount, string[] EventIds)> LegacySearchPageAsync(
    string path,
    string calendarId,
    int pageIndex,
    int pageSize)
{
    var culture = System.Globalization.CultureInfo.CurrentCulture;
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
    await connection.OpenAsync();
    connection.CreateCollation("CURRENT_CULTURE_IGNORE_CASE", (left, right) =>
        culture.CompareInfo.Compare(left, right, System.Globalization.CompareOptions.IgnoreCase));
    connection.CreateCollation("ORDINAL", (left, right) => string.Compare(left, right, StringComparison.Ordinal));
    connection.CreateFunction<string?, int>("is_day_cell_directive", _ => 0);
    await using var transaction = connection.BeginTransaction(deferred: true);
    const string candidate = "SELECT id FROM events WHERE calendar_id = $calendar";
    const string predicate = "events.is_deleted = 0 AND is_day_cell_directive(events.description) = 0";

    int count;
    await using (var command = connection.CreateCommand())
    {
        command.Transaction = transaction;
        command.CommandText = $"WITH candidate_ids(id) AS ({candidate}) SELECT COUNT(*) FROM events JOIN candidate_ids ON candidate_ids.id=events.id WHERE {predicate}";
        command.Parameters.AddWithValue("$calendar", calendarId);
        count = checked(Convert.ToInt32(await command.ExecuteScalarAsync()));
    }

    using var fingerprint = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
    await using (var command = connection.CreateCommand())
    {
        command.Transaction = transaction;
        command.CommandText = $"WITH candidate_ids(id) AS ({candidate}) SELECT events.id, events.updated_at_utc_ticks, events.start_utc_ticks, events.title FROM events JOIN candidate_ids ON candidate_ids.id=events.id WHERE {predicate} ORDER BY events.start_utc_ticks, events.title COLLATE CURRENT_CULTURE_IGNORE_CASE, events.id COLLATE ORDINAL";
        command.Parameters.AddWithValue("$calendar", calendarId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = $"{reader.GetString(0)}\0{reader.GetInt64(1)}\0{reader.GetInt64(2)}\0{reader.GetString(3)}\n";
            fingerprint.AppendData(Encoding.UTF8.GetBytes(row));
        }
    }
    _ = fingerprint.GetHashAndReset();

    var ids = new List<string>();
    await using (var command = connection.CreateCommand())
    {
        command.Transaction = transaction;
        command.CommandText = $"WITH candidate_ids(id) AS ({candidate}) SELECT events.id FROM events JOIN candidate_ids ON candidate_ids.id=events.id WHERE {predicate} ORDER BY events.start_utc_ticks, events.title COLLATE CURRENT_CULTURE_IGNORE_CASE, events.id COLLATE ORDINAL LIMIT $size OFFSET $offset";
        command.Parameters.AddWithValue("$calendar", calendarId);
        command.Parameters.AddWithValue("$size", pageSize);
        command.Parameters.AddWithValue("$offset", checked(pageIndex * pageSize));
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) ids.Add(reader.GetString(0));
    }
    await transaction.CommitAsync();
    return (count, ids.ToArray());
}

static async Task<string> GetSqliteVersionAsync(string path)
{
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT sqlite_version()";
    return (string)(await command.ExecuteScalarAsync())!;
}

static async Task<IReadOnlyList<string>> GetCandidateQueryPlanAsync(string path)
{
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = """
        EXPLAIN QUERY PLAN
        SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start,
               is_recurrence_exception, calendar_id, title, description, location, start, end,
               is_all_day, color_id, reminder_minutes_before_start, app_reminder_enabled,
               google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at,
               is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json,
               app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
        FROM events
        WHERE 1 = 1 AND calendar_id IN ('work')
        ORDER BY start_utc_ticks, title
        """;
    await using var reader = await command.ExecuteReaderAsync();
    var steps = new List<string>();
    while (await reader.ReadAsync()) steps.Add(reader.GetString(3));
    return steps;
}

static async Task DropSearchCandidateIndexesAsync(string path)
{
    await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = """
        DROP INDEX IF EXISTS ix_events_calendar_utc_dates;
        DROP INDEX IF EXISTS ix_events_calendar_utc_all;
        DROP INDEX IF EXISTS ix_events_calendar_utc_recurrence;
        DROP INDEX IF EXISTS ix_events_calendar_utc_exception_original;
        VACUUM;
        """;
    await command.ExecuteNonQueryAsync();
}

static async Task<long> GetCheckpointedDatabaseSizeAsync(string path)
{
    await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString()))
    {
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        await command.ExecuteNonQueryAsync();
    }
    SqliteConnection.ClearAllPools();
    return new FileInfo(path).Length;
}

static double Median(IReadOnlyCollection<double> values)
{
    var sorted = values.Order().ToArray();
    return sorted.Length % 2 == 0
        ? (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2
        : sorted[sorted.Length / 2];
}

static long MedianLong(IReadOnlyCollection<long> values)
{
    var sorted = values.Order().ToArray();
    return sorted.Length % 2 == 0
        ? (sorted[(sorted.Length / 2) - 1] / 2) + (sorted[sorted.Length / 2] / 2)
        : sorted[sorted.Length / 2];
}

static double Percentile95(IReadOnlyCollection<double> values)
{
    var sorted = values.Order().ToArray();
    return sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];
}

static async Task RunRecurrenceBenchmarkAsync()
{
    var path = Path.Combine(Path.GetTempPath(), $"calendar-recurrence-benchmark-{Guid.NewGuid():N}.db");
    try
    {
        var repository = new CalendarRepository(path);
        await repository.InitializeAsync();
        for (var index = 0; index < 100; index++)
        {
            var start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero).AddMinutes(index);
            var lines = new List<string> { "RRULE:FREQ=DAILY;COUNT=365" };
            if (index % 10 == 0)
            {
                lines.Add("RDATE:20261231T090000Z");
                lines.Add("EXDATE:20260102T090000Z");
                lines.Add("EXRULE:FREQ=YEARLY;COUNT=1");
            }
            var master = new CalendarEvent
            {
                Id = $"series-{index:D3}", GoogleEventId = $"remote-series-{index:D3}",
                CalendarId = "work", Title = index == 42 ? "日本語 対象" : "日本語 定例",
                Description = "議題と作業メモ", Location = "東京", Start = start,
                End = start.AddMinutes(30), RecurrenceJson = System.Text.Json.JsonSerializer.Serialize(lines),
                AppReminderMinutesBeforeStart = [5, 15], GoogleEmailReminderMinutesBeforeStart = [10],
                GoogleReminderMetadata = new GoogleReminderMetadata { StartTimeZoneId = "Asia/Tokyo" },
                IsDirty = false
            };
            await repository.SaveEventAsync(master);
            if (index % 10 == 0)
            {
                await repository.SaveEventAsync(new CalendarEvent
                {
                    Id = $"exception-{index:D3}", CalendarId = "work", GoogleEventId = $"remote-exception-{index:D3}",
                    RecurringParentId = master.Id, RecurringEventId = master.GoogleEventId,
                    OriginalStart = start.AddDays(10), IsRecurrenceException = true,
                    Title = "移動した日本語例外", Description = "例外説明", Location = "東京",
                    Start = start.AddDays(11).AddHours(2), End = start.AddDays(11).AddHours(2).AddMinutes(30),
                    IsDirty = false
                });
            }
        }

        var service = new CalendarEventSearchService(repository);
        var visibleCalendars = new HashSet<string>(["work"], StringComparer.Ordinal);
        var referenceDate = new DateTime(2026, 1, 1);
        var report = new List<object>();
        foreach (var query in new[] { "日本語", "日本語 対象" })
        {
            var filter = new EventListFilter(query, EventKindFilter.All, EventSearchRange.Year, referenceDate, CalendarId: "work");
            var expected = await LegacyRecurrenceSearchAsync(repository, filter, visibleCalendars);
            var actual = await service.SearchAsync(filter, visibleCalendars, _ => false);
            AssertSameResults(expected, actual.Events, "optimized SearchAsync", query);

            var expectedIds = expected.Select(item => item.Id).ToArray();
            var expectedHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(string.Join("\n", expectedIds))));
            var expectedSnapshot = LegacyRecurrenceSnapshot(expected);
            var firstPage = await service.SearchPageAsync(filter, visibleCalendars, _ => false, 0);
            var nextPage = await service.SearchPageAsync(filter, visibleCalendars, _ => false, 1, firstPage.SnapshotToken);
            if (firstPage.TotalCount != expected.Count || nextPage.TotalCount != expected.Count
                || firstPage.SnapshotToken != expectedSnapshot || nextPage.SnapshotToken != expectedSnapshot
                || !firstPage.Events.Select(item => item.Id).SequenceEqual(expectedIds.Take(200), StringComparer.Ordinal)
                || !nextPage.Events.Select(item => item.Id).SequenceEqual(expectedIds.Skip(200).Take(200), StringComparer.Ordinal))
                throw new InvalidOperationException($"Recurrence page IDs/count differ from legacy search for '{query}'.");

            var legacyMeasurements = await MeasureAsync("legacy expand-then-filter", () => LegacyRecurrenceSearchAsync(repository, filter, visibleCalendars));
            var optimizedMeasurements = await MeasureAsync("query-filtered expansion", async () =>
                (await service.SearchAsync(filter, visibleCalendars, _ => false)).Events);
            foreach (var measured in legacyMeasurements.Concat(optimizedMeasurements))
                AssertSameResults(expected, measured.Events, measured.Variant, query);
            var legacyPageFirst = await MeasurePageAsync(service, repository, filter, visibleCalendars, expectedIds, 0, useLegacy: true);
            var optimizedPageFirst = await MeasurePageAsync(service, repository, filter, visibleCalendars, expectedIds, 0, useLegacy: false);
            var legacyPageNext = await MeasurePageAsync(service, repository, filter, visibleCalendars, expectedIds, 1, useLegacy: true);
            var optimizedPageNext = await MeasurePageAsync(service, repository, filter, visibleCalendars, expectedIds, 1, useLegacy: false);
            report.Add(new
            {
                query,
                matchingEvents = expected.Count,
                orderedIdSha256 = expectedHash,
                truncated = false,
                legacyFullSearch = Summarize(legacyMeasurements),
                optimizedFullSearch = Summarize(optimizedMeasurements),
                pageSize = 200,
                legacyFirstPage = Summarize(legacyPageFirst),
                optimizedFirstPage = Summarize(optimizedPageFirst),
                legacyNextPage = Summarize(legacyPageNext),
                optimizedNextPage = Summarize(optimizedPageNext)
            });
        }

        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            runtime = Environment.Version.ToString(),
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            sqlite = await GetSqliteVersionAsync(path),
            culture = System.Globalization.CultureInfo.CurrentCulture.Name,
            timeZone = TimeZoneInfo.Local.Id,
            seed = "100 work masters with daily COUNT=365; every 10th includes RDATE/EXDATE/EXRULE and a moved exception; one title is selective-match; reminder and zone metadata populated",
            warmups = 1,
            measuredRuns = 5,
            reports = report,
            denseCalendarDisplay = await MeasureDenseCalendarDisplayAsync()
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        async Task<IReadOnlyList<(string Variant, IReadOnlyList<CalendarEvent> Events, double Ms, long AllocatedBytes)>> MeasureAsync(
            string variant, Func<Task<IReadOnlyList<CalendarEvent>>> action)
        {
            var measurements = new List<(string, IReadOnlyList<CalendarEvent>, double, long)>();
            for (var run = -1; run < 5; run++)
            {
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                var before = GC.GetTotalAllocatedBytes(precise: true);
                var timer = Stopwatch.StartNew();
                var events = await action();
                timer.Stop();
                var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
                if (run >= 0)
                {
                    measurements.Add((variant, events, timer.Elapsed.TotalMilliseconds, allocated));
                }
            }
            return measurements;
        }

        async Task<IReadOnlyList<(string Variant, IReadOnlyList<CalendarEvent> Events, double Ms, long AllocatedBytes)>> MeasurePageAsync(
            CalendarEventSearchService targetService, CalendarRepository targetRepository, EventListFilter targetFilter,
            IReadOnlySet<string> calendars, string[] ids, int pageIndex, bool useLegacy)
        {
            var measurements = new List<(string, IReadOnlyList<CalendarEvent>, double, long)>();
            for (var run = -1; run < 5; run++)
            {
                var expectedPageSnapshot = !useLegacy && pageIndex > 0
                    ? (await targetService.SearchPageAsync(targetFilter, calendars, _ => false, 0)).SnapshotToken
                    : null;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                var before = GC.GetTotalAllocatedBytes(precise: true);
                var timer = Stopwatch.StartNew();
                IReadOnlyList<CalendarEvent> events;
                int totalCount;
                var snapshot = "";
                if (useLegacy)
                {
                    var full = await LegacyRecurrenceSearchAsync(targetRepository, targetFilter, calendars);
                    totalCount = full.Count;
                    snapshot = LegacyRecurrenceSnapshot(full);
                    events = full.Skip(pageIndex * 200).Take(200).ToArray();
                }
                else
                {
                    var page = await targetService.SearchPageAsync(targetFilter, calendars, _ => false, pageIndex, expectedPageSnapshot);
                    events = page.Events;
                    totalCount = page.TotalCount;
                    snapshot = page.SnapshotToken;
                    if (page.WasRecurrenceExpansionTruncated)
                        throw new InvalidOperationException($"Page {pageIndex} unexpectedly truncated for '{targetFilter.Query}'.");
                }
                timer.Stop();
                var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
                var wanted = ids.Skip(pageIndex * 200).Take(200).Select(item => item).ToArray();
                if (!events.Select(item => item.Id).SequenceEqual(wanted, StringComparer.Ordinal)
                    || totalCount != ids.Length || string.IsNullOrEmpty(snapshot))
                    throw new InvalidOperationException($"Page {pageIndex} differs from reference for '{targetFilter.Query}'.");
                if (run >= 0) measurements.Add((useLegacy ? "legacy full search + fingerprint + page" : "optimized SearchPageAsync", events, timer.Elapsed.TotalMilliseconds, allocated));
            }
            return measurements;
        }
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, $"{path}-shm", $"{path}-wal" })
            if (File.Exists(file)) File.Delete(file);
    }
}

static async Task RunPersistenceBenchmarkAsync()
{
    var root = Path.Combine(Path.GetTempPath(), $"calendar-persistence-benchmark-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var openPath = Path.Combine(root, "open.db");
        var openRepository = new CalendarRepository(openPath);
        await openRepository.InitializeAsync();
        var openSamples = new List<double>();
        var openAllocations = new List<long>();
        for (var run = -2; run < 10; run++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var allocationStart = GC.GetTotalAllocatedBytes(precise: true);
            var timer = Stopwatch.StartNew();
            using (openRepository.OpenConnection()) { }
            timer.Stop();
            if (run >= 0)
            {
                openSamples.Add(timer.Elapsed.TotalMilliseconds);
                openAllocations.Add(GC.GetTotalAllocatedBytes(precise: true) - allocationStart);
            }
        }

        var writerReports = new List<object>();
        foreach (var eventCount in new[] { 1_000, 10_000, 25_000 })
        {
            var saveTimes = new List<double>();
            var saveAllocations = new List<long>();
            var generationTimes = new List<double>();
            long databaseBytes = 0;
            for (var run = -2; run < 5; run++)
            {
                var path = Path.Combine(root, $"writer-{eventCount}-{run}.db");
                var repository = new CalendarRepository(path);
                await repository.InitializeAsync();
                var generate = Stopwatch.StartNew();
                var createdAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                var events = new CalendarEvent[eventCount];
                var operations = new SyncCreateOperation[eventCount];
                var ids = new string[eventCount];
                for (var index = 0; index < eventCount; index++)
                {
                    var eventId = $"writer-{eventCount}-run-{run}-event-{index:D6}";
                    var start = createdAt.AddMinutes(index);
                    var item = new CalendarEvent
                    {
                        Id = eventId,
                        CalendarId = "primary",
                        Title = $"Synthetic atomic event {index:D6}",
                        Start = start,
                        End = start.AddMinutes(30),
                        IsDirty = true,
                        UpdatedAt = createdAt
                    };
                    var operation = new SyncCreateOperation(
                        DeterministicGuid($"operation:{run}:{index}"),
                        DeterministicGuid($"marker:{run}:{index}"),
                        null, null, item.Id, item.UpdatedAt.UtcTicks, null,
                        SyncCreateOperationState.PendingBinding,
                        System.Text.Json.JsonSerializer.Serialize(new { summary = item.Title, start = item.Start }),
                        null, createdAt.UtcTicks, createdAt.UtcTicks)
                    {
                        LocalCalendarId = item.CalendarId
                    };
                    events[index] = item;
                    operations[index] = operation;
                    ids[index] = item.Id;
                }

                generate.Stop();
                if (run >= 0) generationTimes.Add(generate.Elapsed.TotalMilliseconds);
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                var allocationStart = GC.GetTotalAllocatedBytes(precise: true);
                var saveTimer = Stopwatch.StartNew();
                await CalendarRepositoryAtomicWriter.SaveEventsAsync(
                    repository, events, createOperations: operations, expectedNewIds: ids);
                saveTimer.Stop();
                var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocationStart;
                var storedEvents = await repository.LoadAllEventsAsync(includeDeleted: true);
                var storedOperations = await repository.LoadSyncCreateOperationsAsync();
                var expectedOperationByEventId = operations.ToDictionary(
                    operation => operation.LocalEventId,
                    operation => operation.OperationId,
                    StringComparer.Ordinal);
                var actualOperationByEventId = storedOperations.ToDictionary(
                    operation => operation.LocalEventId,
                    operation => operation.OperationId,
                    StringComparer.Ordinal);
                if (storedEvents.Count != eventCount || storedOperations.Count != eventCount
                    || !storedEvents.Select(item => item.Id).ToHashSet(StringComparer.Ordinal).SetEquals(ids)
                    || expectedOperationByEventId.Count != eventCount
                    || actualOperationByEventId.Count != eventCount
                    || expectedOperationByEventId.Any(expected =>
                        !actualOperationByEventId.TryGetValue(expected.Key, out var actualOperationId)
                        || !string.Equals(actualOperationId, expected.Value, StringComparison.Ordinal))
                    || storedOperations.Any(operation => operation.State != SyncCreateOperationState.PendingBinding
                        || operation.AccountBindingId is not null
                        || operation.CalendarId is not null
                        || operation.RemoteEventId is not null))
                {
                    throw new InvalidOperationException($"Atomic writer persisted an unexpected event/intent mapping for {eventCount} rows.");
                }

                if (run >= 0)
                {
                    saveTimes.Add(saveTimer.Elapsed.TotalMilliseconds);
                    saveAllocations.Add(allocated);
                }

                SqliteConnection.ClearAllPools();
                databaseBytes = new FileInfo(path).Length;
                File.Delete(path);
            }

            writerReports.Add(new
            {
                rowsAndPendingIntents = eventCount,
                warmups = 2,
                measuredRuns = 5,
                dataGenerationMsMinMedianMax = SummarizeValues(generationTimes),
                productionAtomicSaveMsMinMedianMax = SummarizeValues(saveTimes),
                productionAtomicSaveMedianAllocatedBytes = MedianLong(saveAllocations),
                databaseBytes
            });
        }

        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
        {
            runtime = Environment.Version.ToString(),
            os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            sqlite = await GetSqliteVersionAsync(openPath),
            databaseOpen = new
            {
                operation = "CalendarRepository.OpenConnection + SqliteConnection.Dispose (Pooling=false; process-shared lease and collation setup included)",
                warmups = 2,
                measuredRuns = 10,
                elapsedMsMinMedianMax = SummarizeValues(openSamples),
                medianAllocatedBytes = MedianLong(openAllocations)
            },
            atomicWriter = writerReports
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}

static string DeterministicGuid(string value) =>
    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..32].ToLowerInvariant();

static object SummarizeValues(IReadOnlyCollection<double> values)
{
    var sorted = values.Order().ToArray();
    return new { min = sorted[0], median = Median(sorted), max = sorted[^1] };
}

static async Task<object> MeasureDenseCalendarDisplayAsync()
{
    var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
    var stored = new[]
    {
        new CalendarEvent
        {
            Id = "dense-month-grid", CalendarId = "work", Title = "dense synthetic series",
            Start = start, End = start.AddMinutes(1), RecurrenceJson = "[\"RRULE:FREQ=MINUTELY;COUNT=50000\"]"
        }
    };
    var rangeStart = new DateTimeOffset(2026, 4, 26, 0, 0, 0, TimeSpan.Zero);
    var rangeEnd = new DateTimeOffset(2026, 6, 7, 0, 0, 0, TimeSpan.Zero);
    var baseline = new List<(double Ms, long Bytes, int Count)>();
    var bounded = new List<(double Ms, long Bytes, int Count)>();
    var truncated = false;
    for (var run = -1; run < 5; run++)
    {
        foreach (var (budget, samples) in new[]
                 {
                     (int.MaxValue, baseline),
                     (RecurrenceExpansionService.CalendarDisplayOccurrenceBudget, bounded)
                 })
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
            var timer = Stopwatch.StartNew();
            var result = RecurrenceExpansionService.ExpandForRangeDetailed(stored, rangeStart, rangeEnd, budget);
            timer.Stop();
            var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
            if (budget != int.MaxValue) truncated = result.WasTruncated;
            if (run >= 0) samples.Add((timer.Elapsed.TotalMilliseconds, allocated, result.Events.Count));
        }
    }
    if (!truncated) throw new InvalidOperationException("Dense calendar display fixture did not hit its configured budget.");
    static object Summary(List<(double Ms, long Bytes, int Count)> values) => new
    {
        medianMs = Median(values.Select(item => item.Ms).ToArray()),
        p95Ms = Percentile95(values.Select(item => item.Ms).ToArray()),
        meanAllocatedBytes = values.Average(item => item.Bytes),
        representativeVisibleItems = values[0].Count,
        runs = values.Count
    };
    return new
    {
        displayRange = "2026-04-26 through 2026-06-06 (42 calendar grid days)",
        rule = "RRULE:FREQ=MINUTELY;COUNT=50000",
        baselineUnlimited = Summary(baseline),
        boundedDisplay = Summary(bounded),
        configuredBudget = RecurrenceExpansionService.CalendarDisplayOccurrenceBudget,
        wasTruncated = truncated,
            userVisiblePartialStatus = "予定数が上限を超えたため、繰り返し予定をシリーズ単位で表示しています。一部の発生予定は表示されていません。"
    };
}

static async Task<IReadOnlyList<CalendarEvent>> LegacyRecurrenceSearchAsync(
    CalendarRepository repository,
    EventListFilter filter,
    IReadOnlySet<string> visibleCalendars)
{
    var (start, end) = CalendarEventSearchService.ResolveRange(filter);
    var stored = await repository.LoadEventsAsync(start, end, includeDeleted: true);
    var expanded = RecurrenceExpansionService.ExpandForRangeDetailed(
        stored, start, end, CalendarEventSearchService.AllRangeRecurrenceExpansionBudget);
    var query = filter.Query.Trim();
    return expanded.Events.Where(item => visibleCalendars.Contains(item.CalendarId)
            && (string.IsNullOrWhiteSpace(query) || item.SearchText.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
        .OrderBy(item => item.Start)
        .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
        .ThenBy(item => item.Id, StringComparer.Ordinal)
        .ToArray();
}

static string LegacyRecurrenceSnapshot(IEnumerable<CalendarEvent> events)
{
    using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
    foreach (var item in events)
    {
        var value = $"{item.Id}\0{item.UpdatedAt.UtcTicks}\0{item.Start.UtcTicks}\0{item.Title}\n";
        hash.AppendData(Encoding.UTF8.GetBytes(value));
    }
    return Convert.ToHexString(hash.GetHashAndReset());
}

static void AssertSameResults(IReadOnlyList<CalendarEvent> expected, IReadOnlyList<CalendarEvent> actual, string variant, string query)
{
    if (expected.Count != actual.Count)
        throw new InvalidOperationException($"{variant} count differs for '{query}': {expected.Count} != {actual.Count}.");
    for (var index = 0; index < expected.Count; index++)
    {
        var left = expected[index];
        var right = actual[index];
        if (left.Id != right.Id || left.Start != right.Start || left.End != right.End || left.Title != right.Title
            || left.IsGeneratedOccurrence != right.IsGeneratedOccurrence || left.OriginalStart != right.OriginalStart
            || left.RecurringParentId != right.RecurringParentId || left.IsTodoLike != right.IsTodoLike
            || left.AppReminderMinutesBeforeStart.SequenceEqual(right.AppReminderMinutesBeforeStart) is false
            || left.GoogleEmailReminderMinutesBeforeStart.SequenceEqual(right.GoogleEmailReminderMinutesBeforeStart) is false)
            throw new InvalidOperationException($"{variant} item {index} differs for '{query}'.");
    }
}

static object Summarize(IReadOnlyList<(string Variant, IReadOnlyList<CalendarEvent> Events, double Ms, long AllocatedBytes)> values)
{
    var times = values.Select(item => item.Ms).ToArray();
    var allocations = values.Select(item => item.AllocatedBytes).ToArray();
    return new { medianMs = Median(times), p95Ms = Percentile95(times), meanAllocatedBytes = allocations.Average(), sampleCount = values.Count };
}
