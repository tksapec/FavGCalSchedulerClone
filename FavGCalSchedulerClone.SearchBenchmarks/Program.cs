using System.Diagnostics;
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
            streamedFirstPage = new { medianMs = Median(databasePageTimes), p95Ms = Percentile95(databasePageTimes), medianAllocatedBytes = MedianLong(databasePageAllocations), pageSize = 200 }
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
