using System.Diagnostics;
using System.Text;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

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
