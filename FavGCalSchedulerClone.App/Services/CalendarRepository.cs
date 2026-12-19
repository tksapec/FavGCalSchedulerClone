using System.Data;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.Application.Services;
using FavGCalSchedulerClone.Core.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.App.Services;

public sealed class CalendarRepository : IEventRepository, ISettingsRepository, ITagRepository, ISyncStateRepository, ICalendarSyncRepository, IReminderRepository
{
    private const int CurrentSchemaVersion = 3;
    private readonly string _databasePath;
    private readonly bool _usesDefaultDatabasePath;
    private readonly object _maintenanceLock = new();
    private readonly AsyncLocal<MaintenanceAccessToken?> _maintenanceAccess = new();
    private readonly SemaphoreSlim _eventMutationGate = new(1, 1);
    internal Action? EventMutationWaitQueuedForTest { get; set; }
    internal Action? ConnectionOpenedForTest { get; set; }
    internal Action? ConnectionClosedForTest { get; set; }
    private bool _databaseMaintenanceRequested;
    private int _activeConnectionCount;
    private TaskCompletionSource<bool>? _connectionsDrained;

    public CalendarRepository(string? databasePath = null)
    {
        _usesDefaultDatabasePath = databasePath is null;
        _databasePath = databasePath ?? AppPaths.DatabasePath;
    }

    public string DatabasePath => _databasePath;

    internal Task EnterEventMutationAsync(CancellationToken cancellationToken = default)
    {
        var wait = _eventMutationGate.WaitAsync(cancellationToken);
        if (!wait.IsCompleted)
        {
            EventMutationWaitQueuedForTest?.Invoke();
        }
        return wait;
    }

    internal void ExitEventMutation() => _eventMutationGate.Release();

    internal async Task BeginMaintenanceAsync(CancellationToken cancellationToken = default)
    {
        Task? waitTask = null;
        lock (_maintenanceLock)
        {
            if (_databaseMaintenanceRequested)
            {
                throw new InvalidOperationException("Database maintenance is in progress.");
            }

            _databaseMaintenanceRequested = true;
            if (_activeConnectionCount > 0)
            {
                _connectionsDrained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                waitTask = _connectionsDrained.Task;
            }
        }

        if (waitTask is null)
        {
            return;
        }

        try
        {
            await waitTask.WaitAsync(cancellationToken);
        }
        catch
        {
            EndMaintenance();
            throw;
        }
    }

    internal void EndMaintenance()
    {
        lock (_maintenanceLock)
        {
            _databaseMaintenanceRequested = false;
            _connectionsDrained = null;
        }
    }

    internal async Task RunWithMaintenanceAccessAsync(Func<Task> action)
    {
        var previousAccess = _maintenanceAccess.Value;
        var access = new MaintenanceAccessToken();
        _maintenanceAccess.Value = access;
        try
        {
            await action();
        }
        finally
        {
            access.Deactivate();
            _maintenanceAccess.Value = previousAccess;
        }
    }

    internal async Task<T> RunWithMaintenanceAccessAsync<T>(Func<Task<T>> action)
    {
        var previousAccess = _maintenanceAccess.Value;
        var access = new MaintenanceAccessToken();
        _maintenanceAccess.Value = access;
        try
        {
            return await action();
        }
        finally
        {
            access.Deactivate();
            _maintenanceAccess.Value = previousAccess;
        }
    }

    public async Task InitializeAsync()
    {
        // Check before Ensure/OpenConnection/migrations: an interrupted restore must never
        // turn a missing live DB into a new empty database or start sync from it.
        DatabaseRestoreRecoveryJournal.ThrowIfPending(_databasePath);
        if (_usesDefaultDatabasePath)
        {
            AppPaths.Ensure();
        }
        await using var connection = OpenConnection();
        var schemaVersion = await ReadSchemaVersionAsync(connection);
        if (schemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException($"Database schema version {schemaVersion} is newer than the supported version {CurrentSchemaVersion}. The database was left unchanged.");
        }

        await ExecuteAsync(connection, "PRAGMA journal_mode=WAL;");
        await using (var transaction = connection.BeginTransaction())
        {
            try
            {
                await ExecuteAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS events (
                id TEXT PRIMARY KEY,
                google_event_id TEXT,
                last_synced_google_etag TEXT,
                recurring_event_id TEXT,
                recurring_parent_id TEXT,
                original_start TEXT,
                original_start_utc_ticks INTEGER,
                is_recurrence_exception INTEGER NOT NULL DEFAULT 0,
                calendar_id TEXT NOT NULL,
                title TEXT NOT NULL,
                description TEXT,
                location TEXT,
                start TEXT NOT NULL,
                end TEXT NOT NULL,
                start_utc_ticks INTEGER,
                end_utc_ticks INTEGER,
                is_all_day INTEGER NOT NULL,
                color_id TEXT,
                reminder_minutes_before_start INTEGER,
                app_reminder_enabled INTEGER,
                google_email_reminder_enabled INTEGER,
                recurrence_json TEXT,
                is_deleted INTEGER NOT NULL,
                updated_at TEXT NOT NULL,
                last_synced_at TEXT,
                updated_at_utc_ticks INTEGER,
                last_synced_at_utc_ticks INTEGER,
                is_dirty INTEGER NOT NULL,
                is_todo_like INTEGER NOT NULL,
                dirty_fields TEXT,
                google_reminder_metadata_json TEXT,
                app_reminder_minutes_json TEXT,
                google_email_reminder_minutes_json TEXT
            );
            """);
                await EnsureEventColumnsAsync(connection, transaction);
                await BackfillUtcTicksAsync(connection, transaction);
                await CreateEventIndexesAsync(connection, transaction);
                await ExecuteAsync(connection, transaction, "CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
                await ExecuteAsync(connection, transaction, "CREATE TABLE IF NOT EXISTS tags (name TEXT PRIMARY KEY, color TEXT NOT NULL, is_visible INTEGER NOT NULL, priority INTEGER NOT NULL);");
                await CreateSyncOperationTablesAsync(connection, transaction);
                await EnsureSyncOperationColumnsAsync(connection, transaction);
                await ExecuteAsync(connection, transaction, "UPDATE sync_create_operations SET local_calendar_id = (SELECT calendar_id FROM events WHERE events.id = sync_create_operations.local_event_id) WHERE local_calendar_id IS NULL;");
                await ExecuteAsync(connection, transaction, $"PRAGMA user_version = {CurrentSchemaVersion};");
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
        await SeedTagsAsync(connection);
    }

    private static async Task<int> ReadSchemaVersionAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private static async Task CreateSyncOperationTablesAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        await ExecuteAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS sync_create_operations (
                operation_id TEXT PRIMARY KEY,
                marker TEXT NOT NULL UNIQUE,
                account_binding_id TEXT,
                calendar_id TEXT,
                local_calendar_id TEXT,
                local_event_id TEXT NOT NULL,
                local_revision_utc_ticks INTEGER NOT NULL,
                remote_event_id TEXT,
                operation_type TEXT NOT NULL CHECK(operation_type = 'Create'),
                state TEXT NOT NULL CHECK(state IN ('PendingBinding', 'Ready', 'InFlight', 'OutcomeUnknown', 'Confirmed', 'Held', 'Orphaned')),
                reason_code TEXT,
                payload_json TEXT NOT NULL,
                diagnostic TEXT,
                created_at_utc_ticks INTEGER NOT NULL,
                updated_at_utc_ticks INTEGER NOT NULL
            );
            """);
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_sync_create_operations_state_updated ON sync_create_operations(state, updated_at_utc_ticks);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_sync_create_operations_local_revision ON sync_create_operations(local_event_id, local_revision_utc_ticks);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_sync_create_operations_remote ON sync_create_operations(calendar_id, remote_event_id);");
        await ExecuteAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS sync_event_snapshots (
                local_event_id TEXT NOT NULL,
                account_binding_id TEXT NOT NULL,
                calendar_id TEXT NOT NULL,
                remote_event_id TEXT NOT NULL,
                etag TEXT NOT NULL,
                snapshot_schema_version INTEGER NOT NULL,
                fields_json TEXT NOT NULL,
                captured_at_utc_ticks INTEGER NOT NULL,
                PRIMARY KEY(local_event_id, account_binding_id, calendar_id, remote_event_id)
            );
            """);
    }

    private static async Task EnsureSyncOperationColumnsAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        var hasLocalCalendarId = false;
        var hasReasonCode = false;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "PRAGMA table_info(sync_create_operations);";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (string.Equals(reader.GetString(1), "local_calendar_id", StringComparison.OrdinalIgnoreCase))
                {
                    hasLocalCalendarId = true;
                }
                else if (string.Equals(reader.GetString(1), "reason_code", StringComparison.OrdinalIgnoreCase))
                {
                    hasReasonCode = true;
                }
            }
        }

        if (!hasLocalCalendarId)
        {
            await ExecuteAsync(connection, transaction, "ALTER TABLE sync_create_operations ADD COLUMN local_calendar_id TEXT;");
        }
        if (!hasReasonCode)
        {
            await ExecuteAsync(connection, transaction, "ALTER TABLE sync_create_operations ADD COLUMN reason_code TEXT;");
        }
        await ExecuteAsync(connection, transaction, "UPDATE sync_create_operations SET reason_code = 'CancelledBeforeRequest' WHERE reason_code IS NULL AND diagnostic = 'Cancelled before any Google request because the local event was deleted.';");
    }

    public async Task<AppSettings> LoadSettingsAsync()
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = 'app'";
        var value = await command.ExecuteScalarAsync() as string;
        return string.IsNullOrWhiteSpace(value)
            ? new AppSettings()
            : JsonSerializer.Deserialize<AppSettings>(value) ?? new AppSettings();
    }

    public async Task SaveSettingsAsync(AppSettings settings)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES('app', $value)";
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(settings));
        await command.ExecuteNonQueryAsync();
    }

    public async Task<string?> LoadSettingValueAsync(string key)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync() as string;
    }

    public async Task SaveSettingValueAsync(string key, string? value)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        if (string.IsNullOrWhiteSpace(value))
        {
            command.CommandText = "DELETE FROM settings WHERE key = $key";
            command.Parameters.AddWithValue("$key", key);
            await command.ExecuteNonQueryAsync();
            return;
        }

        command.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES($key, $value)";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task SaveSettingValuesAsync(IReadOnlyDictionary<string, string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0) return;

        await using var connection = OpenConnection();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var (key, value) in values)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            if (string.IsNullOrWhiteSpace(value))
            {
                command.CommandText = "DELETE FROM settings WHERE key = $key";
                command.Parameters.AddWithValue("$key", key);
            }
            else
            {
                command.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES($key, $value)";
                command.Parameters.AddWithValue("$key", key);
                command.Parameters.AddWithValue("$value", value);
            }
            await command.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    public async Task<IReadOnlyList<CalendarTag>> LoadTagsAsync()
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, color, is_visible, priority FROM tags ORDER BY priority DESC, name";
        var tags = new List<CalendarTag>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tags.Add(new CalendarTag
            {
                Name = reader.GetString(0),
                Color = reader.GetString(1),
                IsVisible = reader.GetInt32(2) != 0,
                Priority = reader.GetInt32(3)
            });
        }

        return tags;
    }

    public async Task SaveTagAsync(CalendarTag tag)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO tags(name, color, is_visible, priority)
            VALUES($name, $color, $visible, $priority)
            """;
        command.Parameters.AddWithValue("$name", tag.Name);
        command.Parameters.AddWithValue("$color", tag.Color);
        command.Parameters.AddWithValue("$visible", tag.IsVisible ? 1 : 0);
        command.Parameters.AddWithValue("$priority", tag.Priority);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(
        DateTimeOffset start,
        DateTimeOffset end,
        bool includeDeleted = false,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? calendarIds = null)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        var deletedPredicate = includeDeleted ? "" : " AND is_deleted = 0";
        var searchPredicate = AddSearchCandidateParameters(command, calendarIds);
        command.CommandText = $"""
            WITH candidate_ids(id) AS (
                SELECT id
                FROM events
                WHERE start_utc_ticks < $end_utc_ticks
                  AND end_utc_ticks > $start_utc_ticks{deletedPredicate}{searchPredicate}
                UNION
                SELECT id
                FROM events
                WHERE recurrence_json IS NOT NULL
                  AND is_recurrence_exception = 0
                  AND start_utc_ticks < $end_utc_ticks{deletedPredicate}{searchPredicate}
                UNION
                SELECT id
                FROM events
                WHERE is_recurrence_exception = 1
                  AND original_start_utc_ticks IS NOT NULL
                  AND original_start_utc_ticks >= $start_utc_ticks
                  AND original_start_utc_ticks < $end_utc_ticks{deletedPredicate}{searchPredicate}
            )
            SELECT events.id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            JOIN candidate_ids ON candidate_ids.id = events.id
            ORDER BY events.start_utc_ticks, events.title
            """;
        command.Parameters.AddWithValue("$start_utc_ticks", start.UtcTicks);
        command.Parameters.AddWithValue("$end_utc_ticks", end.UtcTicks);
        return await ReadEventsAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<CalendarEvent>> LoadAllEventsAsync(
        bool includeDeleted = false,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? calendarIds = null)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        var searchPredicate = AddSearchCandidateParameters(command, calendarIds);
        var deletedPredicate = includeDeleted ? "" : " AND is_deleted = 0";
        command.CommandText = $"""
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE 1 = 1{deletedPredicate}{searchPredicate}
            ORDER BY start_utc_ticks, title
            """;
        return await ReadEventsAsync(command, cancellationToken);
    }

    public async Task<EventRepositorySearchPage> SearchEventsPageAsync(
        DateTimeOffset? start,
        DateTimeOffset? end,
        int pageIndex,
        int pageSize,
        string query,
        EventKindFilter kindFilter,
        string? explicitCalendarId,
        IReadOnlySet<string>? visibleCalendarIds,
        Func<string?, bool> isDayCellDirectiveDescription,
        string? expectedSnapshot,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        if (pageSize <= 0 || pageSize > 1000) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (start.HasValue != end.HasValue) throw new ArgumentException("Both range boundaries must be supplied together.");
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(isDayCellDirectiveDescription);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyCollection<string>? calendarIds = explicitCalendarId is not null
            ? [explicitCalendarId]
            : visibleCalendarIds;
        var culture = CultureInfo.CurrentCulture;

        await using var connection = OpenConnection();
        connection.CreateCollation("CURRENT_CULTURE_IGNORE_CASE", (left, right) =>
            culture.CompareInfo.Compare(left, right, CompareOptions.IgnoreCase));
        connection.CreateFunction<string?, string?, string?, string?, int>(
            "search_text_contains",
            (title, description, location, search) => string.IsNullOrEmpty(search)
                || culture.CompareInfo.IndexOf($"{title} {description} {location}".Trim(), search, CompareOptions.IgnoreCase) >= 0 ? 1 : 0);
        connection.CreateFunction<string?, int>(
            "is_day_cell_directive",
            description => isDayCellDirectiveDescription(description) ? 1 : 0);

        await using var transaction = connection.BeginTransaction(deferred: true);
        var candidateCte = BuildSearchCandidateCte(start, end, calendarIds);
        var filterSql = BuildSearchFilterSql(query, kindFilter, restrictCalendar: explicitCalendarId is not null);

        await using (var recurrenceCommand = connection.CreateCommand())
        {
            recurrenceCommand.Transaction = transaction;
            recurrenceCommand.CommandText = $"""
                WITH candidate_ids(id) AS ({candidateCte})
                SELECT EXISTS(
                    SELECT 1 FROM events JOIN candidate_ids ON candidate_ids.id = events.id
                    WHERE recurrence_json IS NOT NULL OR is_recurrence_exception <> 0
                       OR NULLIF(TRIM(recurring_event_id), '') IS NOT NULL
                       OR NULLIF(TRIM(recurring_parent_id), '') IS NOT NULL)
                """;
            AddSearchRangeAndCalendarParameters(recurrenceCommand, start, end, calendarIds);
            if (Convert.ToInt64(await recurrenceCommand.ExecuteScalarAsync(cancellationToken)) != 0)
            {
                return new EventRepositorySearchPage([], 0, 0, pageSize, string.Empty, false, true);
            }
        }

        var totalCount = 0;
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var fingerprintCommand = connection.CreateCommand())
        {
            fingerprintCommand.Transaction = transaction;
            fingerprintCommand.CommandText = $"""
                WITH candidate_ids(id) AS ({candidateCte})
                SELECT events.id, events.updated_at_utc_ticks, events.start_utc_ticks, events.title
                FROM events JOIN candidate_ids ON candidate_ids.id = events.id
                WHERE {filterSql}
                ORDER BY events.start_utc_ticks, events.title COLLATE CURRENT_CULTURE_IGNORE_CASE, events.id COLLATE ORDINAL
                """;
            AddSearchRangeAndCalendarParameters(fingerprintCommand, start, end, calendarIds);
            AddSearchFilterParameters(fingerprintCommand, query, explicitCalendarId);
            await using var reader = await fingerprintCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                totalCount = checked(totalCount + 1);
                AppendFingerprintString(fingerprint, reader.GetString(0));
                AppendFingerprintInt64(fingerprint, reader.GetInt64(1));
                AppendFingerprintInt64(fingerprint, reader.GetInt64(2));
                AppendFingerprintString(fingerprint, reader.GetString(3));
            }
        }

        AppendFingerprintInt64(fingerprint, totalCount);
        var snapshot = Convert.ToHexString(fingerprint.GetHashAndReset());
        var invalidated = expectedSnapshot is not null && !string.Equals(expectedSnapshot, snapshot, StringComparison.Ordinal);
        var pageCount = Math.Max(1, (totalCount + pageSize - 1) / pageSize);
        var actualPageIndex = invalidated ? 0 : Math.Min(pageIndex, pageCount - 1);
        IReadOnlyList<CalendarEvent> events;
        await using (var pageCommand = connection.CreateCommand())
        {
            pageCommand.Transaction = transaction;
            pageCommand.CommandText = $"""
                WITH candidate_ids(id) AS ({candidateCte})
                SELECT events.id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                       calendar_id, title, description, location, start, end, is_all_day, color_id, reminder_minutes_before_start,
                       app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at,
                       is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json,
                       google_email_reminder_minutes_json, last_synced_google_etag
                FROM events JOIN candidate_ids ON candidate_ids.id = events.id
                WHERE {filterSql}
                ORDER BY events.start_utc_ticks, events.title COLLATE CURRENT_CULTURE_IGNORE_CASE, events.id COLLATE ORDINAL
                LIMIT $page_size OFFSET $page_offset
                """;
            AddSearchRangeAndCalendarParameters(pageCommand, start, end, calendarIds);
            AddSearchFilterParameters(pageCommand, query, explicitCalendarId);
            pageCommand.Parameters.AddWithValue("$page_size", pageSize);
            pageCommand.Parameters.AddWithValue("$page_offset", checked(actualPageIndex * pageSize));
            events = await ReadEventsAsync(pageCommand, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return new EventRepositorySearchPage(events, totalCount, actualPageIndex, pageSize, snapshot, invalidated, false);

        string BuildSearchCandidateCte(DateTimeOffset? rangeStart, DateTimeOffset? rangeEnd, IReadOnlyCollection<string>? selectedCalendars)
        {
            var distinctCalendarIds = selectedCalendars?.Distinct(StringComparer.Ordinal).ToArray();
            var predicate = distinctCalendarIds is null ? string.Empty : distinctCalendarIds.Length == 0
                ? " AND 1 = 0"
                : $" AND calendar_id IN ({string.Join(", ", distinctCalendarIds.Select((_, index) => $"$search_calendar_{index}"))})";
            if (rangeStart.HasValue && rangeEnd.HasValue)
            {
                return $"""
                    SELECT id FROM events WHERE start_utc_ticks < $end_utc_ticks AND end_utc_ticks > $start_utc_ticks{predicate}
                    UNION
                    SELECT id FROM events WHERE recurrence_json IS NOT NULL AND is_recurrence_exception = 0 AND start_utc_ticks < $end_utc_ticks{predicate}
                    UNION
                    SELECT id FROM events WHERE is_recurrence_exception = 1 AND original_start_utc_ticks IS NOT NULL
                        AND original_start_utc_ticks >= $start_utc_ticks AND original_start_utc_ticks < $end_utc_ticks{predicate}
                    """;
            }
            return $"SELECT id FROM events WHERE 1 = 1{predicate}";
        }

        string BuildSearchFilterSql(string searchText, EventKindFilter kind, bool restrictCalendar)
        {
            var predicates = new List<string> { "events.is_deleted = 0", "is_day_cell_directive(events.description) = 0" };
            if (!string.IsNullOrWhiteSpace(searchText)) predicates.Add("search_text_contains(title, description, location, $search_query) = 1");
            if (kind == EventKindFilter.Schedule) predicates.Add("is_todo_like = 0");
            else if (kind == EventKindFilter.Todo) predicates.Add("is_todo_like = 1");
            if (restrictCalendar) predicates.Add("calendar_id = $explicit_calendar_id");
            else if (visibleCalendarIds is not null && visibleCalendarIds.Count == 0) predicates.Add("1 = 0");
            return string.Join(" AND ", predicates);
        }

        void AddSearchRangeAndCalendarParameters(SqliteCommand command, DateTimeOffset? rangeStart, DateTimeOffset? rangeEnd, IReadOnlyCollection<string>? selectedCalendars)
        {
            _ = AddSearchCandidateParameters(command, selectedCalendars);
            if (rangeStart is { } rangeValue && rangeEnd is { } endValue)
            {
                command.Parameters.AddWithValue("$start_utc_ticks", rangeValue.UtcTicks);
                command.Parameters.AddWithValue("$end_utc_ticks", endValue.UtcTicks);
            }
        }

        void AddSearchFilterParameters(SqliteCommand command, string searchText, string? selectedCalendar)
        {
            if (!string.IsNullOrWhiteSpace(searchText)) command.Parameters.AddWithValue("$search_query", searchText);
            if (selectedCalendar is not null) command.Parameters.AddWithValue("$explicit_calendar_id", selectedCalendar);
        }
    }

    private static void AppendFingerprintString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static void AppendFingerprintInt64(IncrementalHash hash, long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
        hash.AppendData(bytes);
    }

    private static string AddSearchCandidateParameters(
        SqliteCommand command,
        IReadOnlyCollection<string>? calendarIds)
    {
        var predicates = new List<string>();
        if (calendarIds is not null)
        {
            var distinctIds = calendarIds.Distinct(StringComparer.Ordinal).ToArray();
            if (distinctIds.Length == 0)
            {
                predicates.Add("1 = 0");
            }
            else
            {
                var names = new string[distinctIds.Length];
                for (var index = 0; index < distinctIds.Length; index++)
                {
                    names[index] = $"$search_calendar_{index}";
                    command.Parameters.AddWithValue(names[index], distinctIds[index]);
                }
                predicates.Add($"calendar_id IN ({string.Join(", ", names)})");
            }
        }

        return predicates.Count == 0 ? "" : $" AND {string.Join(" AND ", predicates)}";
    }

    public async Task<IReadOnlyList<CalendarEvent>> LoadTodoEventsAsync()
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE is_todo_like = 1 AND is_deleted = 0
            ORDER BY start_utc_ticks, title
            """;
        return await ReadEventsAsync(command);
    }

    public async Task<IReadOnlyList<CalendarEvent>> LoadDirtyEventsAsync()
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE is_dirty = 1
            ORDER BY updated_at_utc_ticks
            """;
        return await ReadEventsAsync(command);
    }

    public async Task<CalendarEvent?> FindEventByGoogleEventIdAsync(string calendarId, string? googleEventId)
    {
        if (string.IsNullOrWhiteSpace(googleEventId))
        {
            return null;
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE calendar_id = $calendar_id AND google_event_id = $google_event_id
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$calendar_id", calendarId);
        command.Parameters.AddWithValue("$google_event_id", googleEventId);
        return (await ReadEventsAsync(command)).FirstOrDefault();
    }

    public async Task<bool> UpdateGoogleReminderMetadataAsync(
        string calendarId,
        string? googleEventId,
        int? reminderMinutesBeforeStart,
        IReadOnlyList<int> appReminderMinutes,
        IReadOnlyList<int> googleEmailReminderMinutes,
        GoogleReminderMetadata? metadata)
    {
        if (string.IsNullOrWhiteSpace(googleEventId))
        {
            return false;
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE events
            SET reminder_minutes_before_start = CASE WHEN is_dirty = 0 THEN $reminder_minutes_before_start ELSE reminder_minutes_before_start END,
                app_reminder_enabled = CASE WHEN is_dirty = 0 THEN $app_reminder_enabled ELSE app_reminder_enabled END,
                google_email_reminder_enabled = CASE WHEN is_dirty = 0 THEN $google_email_reminder_enabled ELSE google_email_reminder_enabled END,
                google_reminder_metadata_json = $google_reminder_metadata_json,
                app_reminder_minutes_json = CASE WHEN is_dirty = 0 THEN $app_reminder_minutes_json ELSE app_reminder_minutes_json END,
                google_email_reminder_minutes_json = CASE WHEN is_dirty = 0 THEN $google_email_reminder_minutes_json ELSE google_email_reminder_minutes_json END
            WHERE calendar_id = $calendar_id
              AND google_event_id = $google_event_id
              AND is_deleted = 0
            """;
        command.Parameters.AddWithValue("$calendar_id", calendarId);
        command.Parameters.AddWithValue("$google_event_id", googleEventId);
        command.Parameters.AddWithValue("$reminder_minutes_before_start", (object?)reminderMinutesBeforeStart ?? DBNull.Value);
        command.Parameters.AddWithValue("$app_reminder_enabled", appReminderMinutes.Count > 0 ? 1 : 0);
        command.Parameters.AddWithValue("$google_email_reminder_enabled", googleEmailReminderMinutes.Count > 0 ? 1 : 0);
        command.Parameters.AddWithValue("$google_reminder_metadata_json", metadata is null
            ? DBNull.Value
            : JsonSerializer.Serialize(metadata));
        command.Parameters.AddWithValue("$app_reminder_minutes_json", SerializeReminderMinutes(appReminderMinutes));
        command.Parameters.AddWithValue("$google_email_reminder_minutes_json", SerializeReminderMinutes(googleEmailReminderMinutes));
        return await command.ExecuteNonQueryAsync() > 0;
    }

    public async Task ApplyTodoReminderCleanupStateAsync(
        string localId,
        bool preserveDirtyState,
        string? cleanedGoogleEtag = null)
    {
        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = preserveDirtyState
                ? """
                  UPDATE events
                  SET reminder_minutes_before_start = NULL,
                      app_reminder_enabled = 0,
                      google_email_reminder_enabled = 0,
                      app_reminder_minutes_json = '[]',
                      google_email_reminder_minutes_json = '[]',
                      google_reminder_metadata_json = CASE
                          WHEN google_reminder_metadata_json IS NULL OR json_valid(google_reminder_metadata_json) = 0 THEN NULL
                          WHEN json_extract(google_reminder_metadata_json, '$.StartTimeZoneId') IS NULL
                           AND json_extract(google_reminder_metadata_json, '$.EndTimeZoneId') IS NULL THEN NULL
                          ELSE json_object(
                              'StartTimeZoneId', json_extract(google_reminder_metadata_json, '$.StartTimeZoneId'),
                              'EndTimeZoneId', json_extract(google_reminder_metadata_json, '$.EndTimeZoneId'))
                      END
                  WHERE id = $id
                    AND is_todo_like = 1
                  """
                : """
                  UPDATE events
                  SET reminder_minutes_before_start = NULL,
                      app_reminder_enabled = 0,
                      google_email_reminder_enabled = 0,
                      app_reminder_minutes_json = '[]',
                      google_email_reminder_minutes_json = '[]',
                      google_reminder_metadata_json = CASE
                          WHEN google_reminder_metadata_json IS NULL OR json_valid(google_reminder_metadata_json) = 0 THEN NULL
                          WHEN json_extract(google_reminder_metadata_json, '$.StartTimeZoneId') IS NULL
                           AND json_extract(google_reminder_metadata_json, '$.EndTimeZoneId') IS NULL THEN NULL
                          ELSE json_object(
                              'StartTimeZoneId', json_extract(google_reminder_metadata_json, '$.StartTimeZoneId'),
                              'EndTimeZoneId', json_extract(google_reminder_metadata_json, '$.EndTimeZoneId'))
                      END,
                      last_synced_google_etag = COALESCE($etag, last_synced_google_etag)
                  WHERE id = $id
                    AND is_todo_like = 1
                  """;
            command.Parameters.AddWithValue("$id", localId);
            if (!preserveDirtyState)
            {
                command.Parameters.AddWithValue("$etag", (object?)cleanedGoogleEtag ?? DBNull.Value);
            }
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task<CalendarEvent?> FindDuplicateEventAsync(CalendarEvent calendarEvent)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE calendar_id = $calendar_id
              AND title = $title
              AND start_utc_ticks = $start_utc_ticks
              AND end_utc_ticks = $end_utc_ticks
              AND COALESCE(location, '') = COALESCE($location, '')
              AND is_deleted = 0
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$calendar_id", calendarEvent.CalendarId);
        command.Parameters.AddWithValue("$title", calendarEvent.Title);
        command.Parameters.AddWithValue("$start_utc_ticks", calendarEvent.Start.UtcTicks);
        command.Parameters.AddWithValue("$end_utc_ticks", calendarEvent.End.UtcTicks);
        command.Parameters.AddWithValue("$location", (object?)calendarEvent.Location ?? DBNull.Value);
        return (await ReadEventsAsync(command)).FirstOrDefault();
    }

    public async Task<CalendarEvent?> FindMasterByIdAsync(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE id = $id
            LIMIT 1
            """;
        command.Parameters.AddWithValue("$id", id);
        return (await ReadEventsAsync(command)).FirstOrDefault();
    }

    public Task<CalendarEvent?> FindEventByIdAsync(string? id) => FindMasterByIdAsync(id);

    public async Task<IReadOnlyList<CalendarEvent>> LoadSeriesEventsAsync(string? recurringParentId, string? recurringEventId, string? calendarId = null)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, google_event_id, recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception,
                   calendar_id, title, description, location, start, end, is_all_day,
                   color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json, last_synced_google_etag
            FROM events
            WHERE (($recurring_parent_id IS NOT NULL AND recurring_parent_id = $recurring_parent_id)
               OR ($recurring_event_id IS NOT NULL AND recurring_event_id = $recurring_event_id))
              AND ($calendar_id IS NULL OR calendar_id = $calendar_id)
            ORDER BY original_start_utc_ticks, start_utc_ticks
            """;
        command.Parameters.AddWithValue("$recurring_parent_id", (object?)recurringParentId ?? DBNull.Value);
        command.Parameters.AddWithValue("$recurring_event_id", (object?)recurringEventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$calendar_id", (object?)calendarId ?? DBNull.Value);
        return await ReadEventsAsync(command);
    }

    public async Task SaveEventAsync(CalendarEvent calendarEvent)
    {
        await EnterEventMutationAsync();
        try
        {
            var existing = await FindMasterByIdAsync(calendarEvent.Id);
            PreserveExistingSyncState(calendarEvent, existing);
            calendarEvent.DirtyFields = EventDirtyFieldTracker.Merge(existing?.DirtyFields ?? calendarEvent.DirtyFields, existing, calendarEvent);
            calendarEvent.UpdatedAt = CreateNextUpdatedAt(existing?.UpdatedAt);
            calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
            await UpsertEventAsync(calendarEvent);
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task SaveNewEventWithCreateOperationAsync(CalendarEvent calendarEvent, SyncCreateOperation operation)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(operation);
        if (string.IsNullOrWhiteSpace(operation.OperationId)
            || string.IsNullOrWhiteSpace(operation.Marker)
            || !Guid.TryParseExact(operation.OperationId, "N", out _)
            || !Guid.TryParseExact(operation.Marker, "N", out _)
            || string.IsNullOrWhiteSpace(operation.PayloadJson)
            || !string.Equals(operation.LocalEventId, calendarEvent.Id, StringComparison.Ordinal)
            || operation.State != SyncCreateOperationState.PendingBinding
            || operation.AccountBindingId is not null
            || operation.CalendarId is not null
            || !string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId)
            || calendarEvent.IsDeleted)
        {
            throw new ArgumentException("A create intent must be stable, unbound, and belong to a new local event.", nameof(operation));
        }

        var originalUpdatedAt = calendarEvent.UpdatedAt;
        var originalDirtyFields = calendarEvent.DirtyFields;
        var originalIsDirty = calendarEvent.IsDirty;
        var originalIsTodoLike = calendarEvent.IsTodoLike;
        await EnterEventMutationAsync();
        try
        {
            calendarEvent.UpdatedAt = CreateNextUpdatedAt(null);
            calendarEvent.DirtyFields = EventDirtyFieldTracker.Merge(null, null, calendarEvent);
            calendarEvent.IsDirty = true;
            calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
            var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
            var persistedOperation = operation with
            {
                LocalRevisionUtcTicks = calendarEvent.UpdatedAt.UtcTicks,
                LocalCalendarId = calendarEvent.CalendarId,
                CreatedAtUtcTicks = operation.CreatedAtUtcTicks == 0 ? nowTicks : operation.CreatedAtUtcTicks,
                UpdatedAtUtcTicks = nowTicks
            };

            await using var connection = OpenConnection();
            await using var transaction = connection.BeginTransaction();
            try
            {
                await using (var exists = connection.CreateCommand())
                {
                    exists.Transaction = transaction;
                    exists.CommandText = "SELECT 1 FROM events WHERE id = $id LIMIT 1";
                    exists.Parameters.AddWithValue("$id", calendarEvent.Id);
                    if (await exists.ExecuteScalarAsync() is not null)
                    {
                        throw new InvalidOperationException("A create intent can only be saved with a new local event.");
                    }
                }

                await UpsertEventAsync(connection, transaction, calendarEvent, insertOnly: true);
                await InsertSyncCreateOperationAsync(connection, transaction, persistedOperation);
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                calendarEvent.UpdatedAt = originalUpdatedAt;
                calendarEvent.DirtyFields = originalDirtyFields;
                calendarEvent.IsDirty = originalIsDirty;
                calendarEvent.IsTodoLike = originalIsTodoLike;
                throw;
            }
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task SaveLegacyEventWithCreateOperationAsync(CalendarEvent calendarEvent, SyncCreateOperation operation)
    {
        ArgumentNullException.ThrowIfNull(calendarEvent);
        ArgumentNullException.ThrowIfNull(operation);
        if (string.IsNullOrWhiteSpace(operation.OperationId)
            || string.IsNullOrWhiteSpace(operation.Marker)
            || !Guid.TryParseExact(operation.OperationId, "N", out _)
            || !Guid.TryParseExact(operation.Marker, "N", out _)
            || string.IsNullOrWhiteSpace(operation.PayloadJson)
            || !string.Equals(operation.LocalEventId, calendarEvent.Id, StringComparison.Ordinal)
            || operation.State != SyncCreateOperationState.PendingBinding
            || operation.AccountBindingId is not null
            || operation.CalendarId is not null
            || operation.RemoteEventId is not null
            || !string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId)
            || !calendarEvent.IsDirty
            || calendarEvent.IsDeleted
            || calendarEvent.IsRecurrenceException)
        {
            throw new ArgumentException("Only an explicitly approved live dirty local event without a remote ID can be resolved as new.", nameof(operation));
        }

        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var transaction = connection.BeginTransaction();
            try
            {
                await using (var check = connection.CreateCommand())
                {
                    check.Transaction = transaction;
                    check.CommandText = """
                        SELECT updated_at_utc_ticks, google_event_id, is_dirty, is_deleted, is_recurrence_exception
                        FROM events WHERE id = $id AND calendar_id = $calendar_id
                        """;
                    check.Parameters.AddWithValue("$id", calendarEvent.Id);
                    check.Parameters.AddWithValue("$calendar_id", calendarEvent.CalendarId);
                    await using var reader = await check.ExecuteReaderAsync();
                    if (!await reader.ReadAsync()
                        || reader.GetInt64(0) != operation.LocalRevisionUtcTicks
                        || !reader.IsDBNull(1)
                        || reader.GetInt32(2) != 1
                        || reader.GetInt32(3) != 0
                        || reader.GetInt32(4) != 0)
                    {
                        throw new InvalidOperationException("旧予定が確認中に変更されたため、新規登録intentを作成しませんでした。");
                    }
                }

                await using (var exists = connection.CreateCommand())
                {
                    exists.Transaction = transaction;
                    exists.CommandText = "SELECT 1 FROM sync_create_operations WHERE local_event_id = $local_event_id LIMIT 1";
                    exists.Parameters.AddWithValue("$local_event_id", calendarEvent.Id);
                    if (await exists.ExecuteScalarAsync() is not null)
                    {
                        throw new InvalidOperationException("この予定には既に同期intentがあるため、新規登録intentを重ねて作成できません。");
                    }
                }

                var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
                await InsertSyncCreateOperationAsync(connection, transaction, operation with
                {
                    LocalRevisionUtcTicks = calendarEvent.UpdatedAt.UtcTicks,
                    LocalCalendarId = calendarEvent.CalendarId,
                    CreatedAtUtcTicks = operation.CreatedAtUtcTicks == 0 ? nowTicks : operation.CreatedAtUtcTicks,
                    UpdatedAtUtcTicks = nowTicks
                });
                await transaction.CommitAsync();
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task<IReadOnlyList<SyncCreateOperation>> LoadSyncCreateOperationsAsync(string? localEventId = null)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id, marker, account_binding_id, calendar_id, local_calendar_id, local_event_id, local_revision_utc_ticks,
                   remote_event_id, state, payload_json, diagnostic, created_at_utc_ticks, updated_at_utc_ticks, reason_code
            FROM sync_create_operations
            WHERE $local_event_id IS NULL OR local_event_id = $local_event_id
            ORDER BY created_at_utc_ticks, operation_id
            """;
        command.Parameters.AddWithValue("$local_event_id", (object?)localEventId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        var operations = new List<SyncCreateOperation>();
        while (await reader.ReadAsync())
        {
            operations.Add(new SyncCreateOperation(
                reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(5), reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), Enum.Parse<SyncCreateOperationState>(reader.GetString(8), ignoreCase: false),
                reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetInt64(11), reader.GetInt64(12))
            {
                LocalCalendarId = reader.IsDBNull(4) ? null : reader.GetString(4),
                ReasonCode = reader.IsDBNull(13) ? null : reader.GetString(13)
            });
        }

        return operations;
    }

    public async Task<bool> TryPrepareSyncCreateOperationAsync(
        SyncCreateOperation operation,
        long expectedUpdatedAtUtcTicks,
        long expectedLocalRevisionUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.State != SyncCreateOperationState.Ready
            || string.IsNullOrWhiteSpace(operation.AccountBindingId)
            || string.IsNullOrWhiteSpace(operation.CalendarId)
            || string.IsNullOrWhiteSpace(operation.LocalCalendarId)
            || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(operation.PayloadJson))
        {
            throw new ArgumentException("A prepared create must have an immutable remote identity and account/calendar binding.", nameof(operation));
        }

        await using var connection = OpenConnection();
        await using var transaction = connection.BeginTransaction();
        try
        {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE sync_create_operations
            SET account_binding_id = COALESCE(account_binding_id, $account_binding_id),
                calendar_id = COALESCE(calendar_id, $calendar_id),
                remote_event_id = COALESCE(remote_event_id, $remote_event_id),
                local_revision_utc_ticks = $local_revision_utc_ticks,
                state = 'Ready',
                reason_code = NULL,
                payload_json = $payload_json,
                diagnostic = NULL,
                updated_at_utc_ticks = $updated_at_utc_ticks
            WHERE operation_id = $operation_id
              AND marker = $marker
              AND local_event_id = $local_event_id
              AND local_calendar_id = $local_calendar_id
              AND created_at_utc_ticks = $created_at_utc_ticks
              AND updated_at_utc_ticks = $expected_updated_at_utc_ticks
              AND local_revision_utc_ticks = $expected_local_revision_utc_ticks
              AND state IN ('PendingBinding', 'Ready')
              AND (account_binding_id IS NULL OR account_binding_id = $account_binding_id)
              AND (calendar_id IS NULL OR calendar_id = $calendar_id)
              AND (remote_event_id IS NULL OR remote_event_id = $remote_event_id)
              AND EXISTS (
                  SELECT 1 FROM events
                  WHERE events.id = $local_event_id
                    AND events.calendar_id = $local_calendar_id
                    AND events.updated_at_utc_ticks = $local_revision_utc_ticks
                    AND events.google_event_id IS NULL
                    AND events.is_dirty = 1
                    AND events.is_deleted = 0
              )
            """;
        command.Parameters.AddWithValue("$account_binding_id", operation.AccountBindingId!);
        command.Parameters.AddWithValue("$calendar_id", operation.CalendarId!);
        command.Parameters.AddWithValue("$remote_event_id", operation.RemoteEventId!);
        command.Parameters.AddWithValue("$local_revision_utc_ticks", operation.LocalRevisionUtcTicks);
        command.Parameters.AddWithValue("$payload_json", operation.PayloadJson);
        command.Parameters.AddWithValue("$updated_at_utc_ticks", Math.Max(DateTimeOffset.UtcNow.UtcTicks, expectedUpdatedAtUtcTicks + 1));
        command.Parameters.AddWithValue("$operation_id", operation.OperationId);
        command.Parameters.AddWithValue("$marker", operation.Marker);
        command.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
        command.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId!);
        command.Parameters.AddWithValue("$created_at_utc_ticks", operation.CreatedAtUtcTicks);
        command.Parameters.AddWithValue("$expected_updated_at_utc_ticks", expectedUpdatedAtUtcTicks);
        command.Parameters.AddWithValue("$expected_local_revision_utc_ticks", expectedLocalRevisionUtcTicks);
        var updated = await command.ExecuteNonQueryAsync() == 1;
        if (updated) await transaction.CommitAsync(); else await transaction.RollbackAsync();
        return updated;
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    public async Task<bool> CancelUnsentDeletedSyncCreateOperationAsync(
        SyncCreateOperation operation,
        long expectedUpdatedAtUtcTicks,
        long expectedLocalRevisionUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (string.IsNullOrWhiteSpace(operation.LocalCalendarId))
        {
            throw new ArgumentException("An unsent create must retain its local calendar identity.", nameof(operation));
        }

        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var transaction = connection.BeginTransaction();
            try
            {
                await using (var cancel = connection.CreateCommand())
                {
                    cancel.Transaction = transaction;
                    cancel.CommandText = """
                        UPDATE sync_create_operations
                        SET state = 'Held', reason_code = 'CancelledBeforeRequest', diagnostic = 'Cancelled before any Google request because the local event was deleted.',
                            updated_at_utc_ticks = MAX($now_ticks, $expected_updated_at + 1)
                        WHERE operation_id = $operation_id AND marker = $marker
                          AND local_event_id = $local_event_id AND local_calendar_id = $local_calendar_id
                          AND updated_at_utc_ticks = $expected_updated_at
                          AND state IN ('PendingBinding', 'Ready')
                        """;
                    cancel.Parameters.AddWithValue("$now_ticks", DateTimeOffset.UtcNow.UtcTicks);
                    cancel.Parameters.AddWithValue("$expected_updated_at", expectedUpdatedAtUtcTicks);
                    cancel.Parameters.AddWithValue("$operation_id", operation.OperationId);
                    cancel.Parameters.AddWithValue("$marker", operation.Marker);
                    cancel.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
                    cancel.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId);
                    if (await cancel.ExecuteNonQueryAsync() != 1)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }
                }

                await using (var tombstone = connection.CreateCommand())
                {
                    tombstone.Transaction = transaction;
                    tombstone.CommandText = """
                        UPDATE events SET is_dirty = 0, dirty_fields = NULL,
                            last_synced_at = $synced_at, last_synced_at_utc_ticks = $synced_at_ticks
                        WHERE id = $local_event_id AND calendar_id = $local_calendar_id
                          AND updated_at_utc_ticks = $local_revision_utc_ticks
                          AND is_deleted = 1 AND google_event_id IS NULL
                        """;
                    tombstone.Parameters.AddWithValue("$synced_at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                    tombstone.Parameters.AddWithValue("$synced_at_ticks", DateTimeOffset.UtcNow.UtcTicks);
                    tombstone.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
                    tombstone.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId);
                    tombstone.Parameters.AddWithValue("$local_revision_utc_ticks", expectedLocalRevisionUtcTicks);
                    if (await tombstone.ExecuteNonQueryAsync() != 1)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }
                }

                await transaction.CommitAsync();
                return true;
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task<bool> CancelPendingSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM sync_create_operations
            WHERE operation_id = $operation_id
              AND marker = $marker
              AND local_event_id = $local_event_id
              AND state = 'PendingBinding'
              AND updated_at_utc_ticks = $expected_updated_at
            """;
        command.Parameters.AddWithValue("$operation_id", operation.OperationId);
        command.Parameters.AddWithValue("$marker", operation.Marker);
        command.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
        command.Parameters.AddWithValue("$expected_updated_at", expectedUpdatedAtUtcTicks);
        return await command.ExecuteNonQueryAsync() == 1;
    }

    public async Task<bool> TryUpdateSyncCreateOperationAsync(SyncCreateOperation operation, long expectedUpdatedAtUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.State == SyncCreateOperationState.PendingBinding
            && (operation.AccountBindingId is not null || operation.CalendarId is not null || operation.RemoteEventId is not null))
        {
            throw new ArgumentException("A pending operation cannot have an account/calendar binding.", nameof(operation));
        }
        if ((operation.State is SyncCreateOperationState.Ready or SyncCreateOperationState.InFlight
            or SyncCreateOperationState.OutcomeUnknown or SyncCreateOperationState.Confirmed)
            && (string.IsNullOrWhiteSpace(operation.AccountBindingId) || string.IsNullOrWhiteSpace(operation.CalendarId)
                || string.IsNullOrWhiteSpace(operation.LocalCalendarId)
                || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal)))
        {
            throw new ArgumentException("An active create operation requires its immutable remote ID and explicit account/calendar binding.", nameof(operation));
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE sync_create_operations
            SET account_binding_id = COALESCE(account_binding_id, $account_binding_id),
                calendar_id = COALESCE(calendar_id, $calendar_id),
                remote_event_id = COALESCE(remote_event_id, $remote_event_id),
                state = $state,
                reason_code = $reason_code,
                payload_json = CASE WHEN state IN ('PendingBinding', 'Ready') THEN $payload_json ELSE payload_json END,
                diagnostic = $diagnostic,
                updated_at_utc_ticks = $updated_at_utc_ticks
            WHERE operation_id = $operation_id
              AND marker = $marker
              AND local_event_id = $local_event_id
              AND local_calendar_id = $local_calendar_id
              AND local_revision_utc_ticks = $local_revision_utc_ticks
              AND created_at_utc_ticks = $created_at_utc_ticks
              AND updated_at_utc_ticks = $expected_updated_at_utc_ticks
              AND (account_binding_id IS NULL OR account_binding_id = $account_binding_id)
              AND (calendar_id IS NULL OR calendar_id = $calendar_id)
              AND (remote_event_id IS NULL OR remote_event_id = $remote_event_id)
              AND (state = $state
                   OR (state = 'PendingBinding' AND $state IN ('Ready', 'Held', 'Orphaned'))
                   OR (state = 'Ready' AND $state IN ('InFlight', 'Held', 'Orphaned'))
                   OR (state = 'InFlight' AND $state IN ('OutcomeUnknown', 'Held', 'Orphaned'))
                   OR (state = 'OutcomeUnknown' AND $state IN ('Held', 'Orphaned'))
                   OR (state = 'Held' AND $state = 'Orphaned')
                   OR (state = 'Orphaned' AND $state = 'Held'))
            """;
        command.Parameters.AddWithValue("$operation_id", operation.OperationId);
        command.Parameters.AddWithValue("$marker", operation.Marker);
        command.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
        command.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId!);
        command.Parameters.AddWithValue("$local_revision_utc_ticks", operation.LocalRevisionUtcTicks);
        command.Parameters.AddWithValue("$created_at_utc_ticks", operation.CreatedAtUtcTicks);
        command.Parameters.AddWithValue("$expected_updated_at_utc_ticks", expectedUpdatedAtUtcTicks);
        command.Parameters.AddWithValue("$account_binding_id", (object?)operation.AccountBindingId ?? DBNull.Value);
        command.Parameters.AddWithValue("$calendar_id", (object?)operation.CalendarId ?? DBNull.Value);
        command.Parameters.AddWithValue("$remote_event_id", (object?)operation.RemoteEventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$state", operation.State.ToString());
        command.Parameters.AddWithValue("$reason_code", (object?)operation.ReasonCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$payload_json", operation.PayloadJson);
        command.Parameters.AddWithValue("$diagnostic", (object?)operation.Diagnostic ?? DBNull.Value);
        command.Parameters.AddWithValue("$updated_at_utc_ticks", Math.Max(DateTimeOffset.UtcNow.UtcTicks, expectedUpdatedAtUtcTicks + 1));
        return await command.ExecuteNonQueryAsync() == 1;
    }

    public async Task<bool> CompleteSyncCreateOperationAsync(
        SyncCreateOperation operation,
        long expectedUpdatedAtUtcTicks,
        string etag,
        string remoteSnapshotJson,
        long? requiredLocalRevisionUtcTicks = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.State is not (SyncCreateOperationState.Confirmed or SyncCreateOperationState.Held)
            || string.IsNullOrWhiteSpace(operation.AccountBindingId)
            || string.IsNullOrWhiteSpace(operation.CalendarId)
            || string.IsNullOrWhiteSpace(operation.LocalCalendarId)
            || !string.Equals(operation.RemoteEventId, operation.OperationId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(etag)
            || string.IsNullOrWhiteSpace(remoteSnapshotJson))
        {
            throw new ArgumentException("A confirmed create requires its bound identity, stable remote ID, and ETag.", nameof(operation));
        }

        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var transaction = connection.BeginTransaction();
            try
            {
                var nowTicks = DateTimeOffset.UtcNow.UtcTicks;
                await using (var duplicateMapping = connection.CreateCommand())
                {
                    duplicateMapping.Transaction = transaction;
                    duplicateMapping.CommandText = "SELECT 1 FROM events WHERE calendar_id IN ($local_calendar_id, $canonical_calendar_id) AND google_event_id = $remote_event_id AND id <> $local_event_id LIMIT 1";
                    duplicateMapping.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId!);
                    duplicateMapping.Parameters.AddWithValue("$canonical_calendar_id", operation.CalendarId!);
                    duplicateMapping.Parameters.AddWithValue("$remote_event_id", operation.RemoteEventId!);
                    duplicateMapping.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
                    if (await duplicateMapping.ExecuteScalarAsync() is not null)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }
                }

                await using (var updateEvent = connection.CreateCommand())
                {
                    updateEvent.Transaction = transaction;
                    updateEvent.CommandText = """
                        UPDATE events
                        SET google_event_id = COALESCE(google_event_id, $remote_event_id),
                            last_synced_google_etag = $etag,
                            last_synced_at = $synced_at,
                            last_synced_at_utc_ticks = $synced_at_ticks,
                            is_dirty = CASE WHEN $operation_state = 'Confirmed' AND updated_at_utc_ticks = $local_revision THEN 0 ELSE is_dirty END,
                            dirty_fields = CASE WHEN $operation_state = 'Confirmed' AND updated_at_utc_ticks = $local_revision THEN NULL ELSE dirty_fields END
                        WHERE id = $local_event_id
                          AND calendar_id = $local_calendar_id
                          AND (google_event_id IS NULL OR google_event_id = $remote_event_id)
                          AND ($required_local_revision IS NULL OR updated_at_utc_ticks = $required_local_revision)
                        """;
                    updateEvent.Parameters.AddWithValue("$remote_event_id", operation.RemoteEventId!);
                    updateEvent.Parameters.AddWithValue("$etag", etag);
                    updateEvent.Parameters.AddWithValue("$operation_state", operation.State.ToString());
                    updateEvent.Parameters.AddWithValue("$synced_at", new DateTimeOffset(nowTicks, TimeSpan.Zero).ToString("O"));
                    updateEvent.Parameters.AddWithValue("$synced_at_ticks", nowTicks);
                    updateEvent.Parameters.AddWithValue("$local_revision", operation.LocalRevisionUtcTicks);
                    updateEvent.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
                    updateEvent.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId!);
                    updateEvent.Parameters.AddWithValue("$required_local_revision", (object?)requiredLocalRevisionUtcTicks ?? DBNull.Value);
                    if (await updateEvent.ExecuteNonQueryAsync() != 1)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }
                }

                await using (var updateOperation = connection.CreateCommand())
                {
                    updateOperation.Transaction = transaction;
                    updateOperation.CommandText = """
                        UPDATE sync_create_operations
                        SET state = $state, reason_code = NULL, diagnostic = $diagnostic, updated_at_utc_ticks = $updated_at
                        WHERE operation_id = $operation_id
                          AND local_event_id = $local_event_id
                          AND local_calendar_id = $local_calendar_id
                          AND remote_event_id = $remote_event_id
                          AND account_binding_id = $account_binding_id
                          AND calendar_id = $calendar_id
                          AND updated_at_utc_ticks = $expected_updated_at
                          AND state IN ('InFlight', 'OutcomeUnknown', 'Held')
                        """;
                    updateOperation.Parameters.AddWithValue("$updated_at", Math.Max(nowTicks, expectedUpdatedAtUtcTicks + 1));
                    updateOperation.Parameters.AddWithValue("$state", operation.State.ToString());
                    updateOperation.Parameters.AddWithValue("$reason_code", (object?)operation.ReasonCode ?? DBNull.Value);
                    updateOperation.Parameters.AddWithValue("$diagnostic", (object?)operation.Diagnostic ?? DBNull.Value);
                    updateOperation.Parameters.AddWithValue("$operation_id", operation.OperationId);
                    updateOperation.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
                    updateOperation.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId!);
                    updateOperation.Parameters.AddWithValue("$remote_event_id", operation.RemoteEventId!);
                    updateOperation.Parameters.AddWithValue("$account_binding_id", operation.AccountBindingId!);
                    updateOperation.Parameters.AddWithValue("$calendar_id", operation.CalendarId!);
                    updateOperation.Parameters.AddWithValue("$expected_updated_at", expectedUpdatedAtUtcTicks);
                    if (await updateOperation.ExecuteNonQueryAsync() != 1)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }
                }

                await using (var snapshot = connection.CreateCommand())
                {
                    snapshot.Transaction = transaction;
                    snapshot.CommandText = """
                        INSERT INTO sync_event_snapshots(
                            local_event_id, account_binding_id, calendar_id, remote_event_id, etag,
                            snapshot_schema_version, fields_json, captured_at_utc_ticks)
                        VALUES($local_event_id, $account_binding_id, $calendar_id, $remote_event_id, $etag, 2, $fields_json, $captured_at)
                        ON CONFLICT(local_event_id, account_binding_id, calendar_id, remote_event_id) DO UPDATE SET
                            etag = excluded.etag,
                            snapshot_schema_version = excluded.snapshot_schema_version,
                            fields_json = excluded.fields_json,
                            captured_at_utc_ticks = excluded.captured_at_utc_ticks
                        """;
                    snapshot.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
                    snapshot.Parameters.AddWithValue("$account_binding_id", operation.AccountBindingId!);
                    snapshot.Parameters.AddWithValue("$calendar_id", operation.CalendarId!);
                    snapshot.Parameters.AddWithValue("$remote_event_id", operation.RemoteEventId!);
                    snapshot.Parameters.AddWithValue("$etag", etag);
                    snapshot.Parameters.AddWithValue("$fields_json", remoteSnapshotJson);
                    snapshot.Parameters.AddWithValue("$captured_at", nowTicks);
                    await snapshot.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return true;
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task SaveSyncEventSnapshotAsync(SyncEventSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(snapshot.LocalEventId)
            || string.IsNullOrWhiteSpace(snapshot.AccountBindingId)
            || string.IsNullOrWhiteSpace(snapshot.CalendarId)
            || string.IsNullOrWhiteSpace(snapshot.RemoteEventId)
            || string.IsNullOrWhiteSpace(snapshot.ETag)
            || snapshot.SchemaVersion <= 0
            || string.IsNullOrWhiteSpace(snapshot.FieldsJson))
        {
            throw new ArgumentException("A snapshot requires event identity, ETag, schema version, and field data.", nameof(snapshot));
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sync_event_snapshots(local_event_id, account_binding_id, calendar_id, remote_event_id, etag,
                                             snapshot_schema_version, fields_json, captured_at_utc_ticks)
            VALUES($local_event_id, $account_binding_id, $calendar_id, $remote_event_id, $etag,
                   $schema_version, $fields_json, $captured_at_utc_ticks)
            ON CONFLICT(local_event_id, account_binding_id, calendar_id, remote_event_id) DO UPDATE SET
                etag = excluded.etag,
                snapshot_schema_version = excluded.snapshot_schema_version,
                fields_json = excluded.fields_json,
                captured_at_utc_ticks = excluded.captured_at_utc_ticks
            """;
        command.Parameters.AddWithValue("$local_event_id", snapshot.LocalEventId);
        command.Parameters.AddWithValue("$account_binding_id", snapshot.AccountBindingId);
        command.Parameters.AddWithValue("$calendar_id", snapshot.CalendarId);
        command.Parameters.AddWithValue("$remote_event_id", snapshot.RemoteEventId);
        command.Parameters.AddWithValue("$etag", snapshot.ETag);
        command.Parameters.AddWithValue("$schema_version", snapshot.SchemaVersion);
        command.Parameters.AddWithValue("$fields_json", snapshot.FieldsJson);
        command.Parameters.AddWithValue("$captured_at_utc_ticks", snapshot.CapturedAtUtcTicks);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<SyncEventSnapshot?> FindSyncEventSnapshotAsync(string localEventId, string accountBindingId, string calendarId, string remoteEventId)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT local_event_id, account_binding_id, calendar_id, remote_event_id, etag,
                   snapshot_schema_version, fields_json, captured_at_utc_ticks
            FROM sync_event_snapshots
            WHERE local_event_id = $local_event_id AND account_binding_id = $account_binding_id
              AND calendar_id = $calendar_id AND remote_event_id = $remote_event_id
            """;
        command.Parameters.AddWithValue("$local_event_id", localEventId);
        command.Parameters.AddWithValue("$account_binding_id", accountBindingId);
        command.Parameters.AddWithValue("$calendar_id", calendarId);
        command.Parameters.AddWithValue("$remote_event_id", remoteEventId);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;
        return new SyncEventSnapshot(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetString(4), reader.GetInt32(5), reader.GetString(6), reader.GetInt64(7));
    }

    public async Task<bool> TryCommitMergedTextEventAsync(
        string localEventId, string accountBindingId, string calendarId, string remoteEventId,
        long expectedLocalRevisionUtcTicks, string etag, string remoteSnapshotJson,
        string mergedTitle, string? mergedLocation, string? mergedDescription,
        string? remoteTitle, string? remoteLocation, string? remoteDescription, bool clearDirty,
        CalendarEvent? sentLocal = null)
    {
        if (string.IsNullOrWhiteSpace(localEventId) || string.IsNullOrWhiteSpace(accountBindingId)
            || string.IsNullOrWhiteSpace(calendarId) || string.IsNullOrWhiteSpace(remoteEventId)
            || string.IsNullOrWhiteSpace(etag) || string.IsNullOrWhiteSpace(remoteSnapshotJson))
        {
            throw new ArgumentException("A merged event commit requires complete remote identity, ETag, and snapshot data.");
        }

        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var transaction = connection.BeginTransaction();
            try
            {
                var now = DateTimeOffset.UtcNow;
                var responseMatchesMerge = clearDirty && string.Equals(mergedTitle, remoteTitle, StringComparison.Ordinal)
                    && string.Equals(mergedLocation, remoteLocation, StringComparison.Ordinal)
                    && string.Equals(mergedDescription, remoteDescription, StringComparison.Ordinal);
                await using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE events SET
                            title = CASE WHEN $response_matches = 1 AND (updated_at_utc_ticks = $expected_revision OR title IS $sent_title) THEN $remote_title ELSE title END,
                            location = CASE WHEN $response_matches = 1 AND (updated_at_utc_ticks = $expected_revision OR location IS $sent_location) THEN $remote_location ELSE location END,
                            description = CASE WHEN $response_matches = 1 AND (updated_at_utc_ticks = $expected_revision OR description IS $sent_description) THEN $remote_description ELSE description END,
                            is_dirty = CASE WHEN updated_at_utc_ticks = $expected_revision AND $response_matches = 1 THEN 0 ELSE is_dirty END,
                            dirty_fields = CASE WHEN updated_at_utc_ticks = $expected_revision AND $response_matches = 1 THEN NULL ELSE dirty_fields END,
                            last_synced_google_etag = $etag,
                            last_synced_at = $synced_at,
                            last_synced_at_utc_ticks = $synced_at_ticks
                        WHERE id = $local_event_id AND calendar_id = $calendar_id
                          AND google_event_id = $remote_event_id
                          AND ($check_etag = 0 OR last_synced_google_etag IS $prior_etag)
                          AND (updated_at_utc_ticks = $expected_revision
                               OR (updated_at_utc_ticks > $expected_revision
                                   AND $prior_etag IS NOT NULL
                                   AND $response_matches = 1
                                   AND (title IS $sent_title OR $remote_title IS $sent_title OR title IS $remote_title)
                                   AND (location IS $sent_location OR $remote_location IS $sent_location OR location IS $remote_location)
                                   AND (description IS $sent_description OR $remote_description IS $sent_description OR description IS $remote_description)))
                          AND is_dirty = 1 AND is_deleted = 0
                        """;
                    update.Parameters.AddWithValue("$response_matches", responseMatchesMerge ? 1 : 0);
                    update.Parameters.AddWithValue("$remote_title", (object?)remoteTitle ?? DBNull.Value);
                    update.Parameters.AddWithValue("$remote_location", (object?)remoteLocation ?? DBNull.Value);
                    update.Parameters.AddWithValue("$remote_description", (object?)remoteDescription ?? DBNull.Value);
                    update.Parameters.AddWithValue("$etag", etag);
                    update.Parameters.AddWithValue("$synced_at", now.ToString("O", CultureInfo.InvariantCulture));
                    update.Parameters.AddWithValue("$synced_at_ticks", now.UtcTicks);
                    update.Parameters.AddWithValue("$local_event_id", localEventId);
                    update.Parameters.AddWithValue("$calendar_id", calendarId);
                    update.Parameters.AddWithValue("$remote_event_id", remoteEventId);
                    // A newer edit keeps its content and dirty flags. Only advance the
                    // remote baseline if no other sync has replaced the previous ETag.
                    update.Parameters.AddWithValue("$check_etag", sentLocal is null ? 0 : 1);
                    update.Parameters.AddWithValue("$prior_etag", (object?)sentLocal?.LastSyncedGoogleEtag ?? DBNull.Value);
                    update.Parameters.AddWithValue("$sent_title", (object?)sentLocal?.Title ?? DBNull.Value);
                    update.Parameters.AddWithValue("$sent_location", (object?)sentLocal?.Location ?? DBNull.Value);
                    update.Parameters.AddWithValue("$sent_description", (object?)sentLocal?.Description ?? DBNull.Value);
                    update.Parameters.AddWithValue("$expected_revision", expectedLocalRevisionUtcTicks);
                    if (await update.ExecuteNonQueryAsync() != 1)
                    {
                        await transaction.RollbackAsync();
                        return false;
                    }
                }

                await using (var snapshot = connection.CreateCommand())
                {
                    snapshot.Transaction = transaction;
                    snapshot.CommandText = """
                        INSERT INTO sync_event_snapshots(local_event_id, account_binding_id, calendar_id, remote_event_id, etag,
                            snapshot_schema_version, fields_json, captured_at_utc_ticks)
                        VALUES($local_event_id, $account_binding_id, $calendar_id, $remote_event_id, $etag, 2, $fields_json, $captured_at)
                        ON CONFLICT(local_event_id, account_binding_id, calendar_id, remote_event_id) DO UPDATE SET
                            etag = excluded.etag,
                            snapshot_schema_version = excluded.snapshot_schema_version,
                            fields_json = excluded.fields_json,
                            captured_at_utc_ticks = excluded.captured_at_utc_ticks
                        """;
                    snapshot.Parameters.AddWithValue("$local_event_id", localEventId);
                    snapshot.Parameters.AddWithValue("$account_binding_id", accountBindingId);
                    snapshot.Parameters.AddWithValue("$calendar_id", calendarId);
                    snapshot.Parameters.AddWithValue("$remote_event_id", remoteEventId);
                    snapshot.Parameters.AddWithValue("$etag", etag);
                    snapshot.Parameters.AddWithValue("$fields_json", remoteSnapshotJson);
                    snapshot.Parameters.AddWithValue("$captured_at", now.UtcTicks);
                    await snapshot.ExecuteNonQueryAsync();
                }

                await transaction.CommitAsync();
                return true;
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task UpsertSyncedEventAsync(CalendarEvent calendarEvent)
    {
        await EnterEventMutationAsync();
        try
        {
            var existing = await FindEventByGoogleEventIdAsync(calendarEvent.CalendarId, calendarEvent.GoogleEventId);
            if (existing is not null)
            {
                calendarEvent.Id = existing.Id;
            }

            calendarEvent.IsDirty = false;
            calendarEvent.DirtyFields = null;
            calendarEvent.LastSyncedAt = DateTimeOffset.Now;
            calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
            await UpsertEventAsync(calendarEvent);
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task<bool> TryUpsertSyncedEventAsync(CalendarEvent calendarEvent, CalendarEvent? plannedLocalEvent, SyncEventSnapshot? snapshot = null)
    {
        await EnterEventMutationAsync();
        try
        {
            var existing = await FindEventByGoogleEventIdAsync(calendarEvent.CalendarId, calendarEvent.GoogleEventId);
            if (plannedLocalEvent is null)
            {
                if (existing?.IsDirty == true)
                {
                    return false;
                }
            }
            else if (existing is null
                     || !string.Equals(existing.Id, plannedLocalEvent.Id, StringComparison.Ordinal)
                     || existing.UpdatedAt.UtcTicks != plannedLocalEvent.UpdatedAt.UtcTicks)
            {
                return false;
            }

            if (existing is not null)
            {
                calendarEvent.Id = existing.Id;
                if (snapshot is not null)
                {
                    snapshot = snapshot with { LocalEventId = existing.Id };
                }
            }

            calendarEvent.IsDirty = false;
            calendarEvent.DirtyFields = null;
            calendarEvent.LastSyncedAt = DateTimeOffset.Now;
            calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
            if (snapshot is null)
            {
                await UpsertEventAsync(calendarEvent);
            }
            else
            {
                if (!string.Equals(snapshot.LocalEventId, calendarEvent.Id, StringComparison.Ordinal)
                    || !string.Equals(snapshot.CalendarId, calendarEvent.CalendarId, StringComparison.Ordinal)
                    || !string.Equals(snapshot.RemoteEventId, calendarEvent.GoogleEventId, StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(snapshot.AccountBindingId)
                    || string.IsNullOrWhiteSpace(snapshot.ETag)
                    || snapshot.SchemaVersion != 2
                    || string.IsNullOrWhiteSpace(snapshot.FieldsJson))
                {
                    throw new ArgumentException("A remote snapshot must match the event identity and use the trusted schema.", nameof(snapshot));
                }

                await using var connection = OpenConnection();
                await using var transaction = connection.BeginTransaction();
                try
                {
                    await UpsertEventAsync(connection, transaction, calendarEvent, insertOnly: false);
                    await using var saveSnapshot = connection.CreateCommand();
                    saveSnapshot.Transaction = transaction;
                    saveSnapshot.CommandText = """
                        INSERT INTO sync_event_snapshots(local_event_id, account_binding_id, calendar_id, remote_event_id, etag,
                            snapshot_schema_version, fields_json, captured_at_utc_ticks)
                        VALUES($local_event_id, $account_binding_id, $calendar_id, $remote_event_id, $etag, 2, $fields_json, $captured_at)
                        ON CONFLICT(local_event_id, account_binding_id, calendar_id, remote_event_id) DO UPDATE SET
                            etag = excluded.etag, snapshot_schema_version = excluded.snapshot_schema_version,
                            fields_json = excluded.fields_json, captured_at_utc_ticks = excluded.captured_at_utc_ticks
                        """;
                    saveSnapshot.Parameters.AddWithValue("$local_event_id", snapshot.LocalEventId);
                    saveSnapshot.Parameters.AddWithValue("$account_binding_id", snapshot.AccountBindingId);
                    saveSnapshot.Parameters.AddWithValue("$calendar_id", snapshot.CalendarId);
                    saveSnapshot.Parameters.AddWithValue("$remote_event_id", snapshot.RemoteEventId);
                    saveSnapshot.Parameters.AddWithValue("$etag", snapshot.ETag);
                    saveSnapshot.Parameters.AddWithValue("$fields_json", snapshot.FieldsJson);
                    saveSnapshot.Parameters.AddWithValue("$captured_at", snapshot.CapturedAtUtcTicks);
                    await saveSnapshot.ExecuteNonQueryAsync();
                    await transaction.CommitAsync();
                }
                catch
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            return true;
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task MarkSyncedAsync(CalendarEvent calendarEvent, string? googleEventId = null, string? lastSyncedGoogleEtag = null)
    {
        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE events
                SET google_event_id = CASE
                        WHEN calendar_id = $expected_calendar_id THEN COALESCE($google_event_id, google_event_id)
                        ELSE google_event_id
                    END,
                    is_dirty = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN 0
                        ELSE is_dirty
                    END,
                    dirty_fields = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN NULL
                        ELSE dirty_fields
                    END,
                    app_reminder_enabled = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN $app_reminder_enabled
                        ELSE app_reminder_enabled
                    END,
                    google_email_reminder_enabled = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN $google_email_reminder_enabled
                        ELSE google_email_reminder_enabled
                    END,
                    google_reminder_metadata_json = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN $google_reminder_metadata_json
                        ELSE google_reminder_metadata_json
                    END,
                    app_reminder_minutes_json = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN $app_reminder_minutes_json
                        ELSE app_reminder_minutes_json
                    END,
                    google_email_reminder_minutes_json = CASE
                        WHEN calendar_id = $expected_calendar_id AND updated_at_utc_ticks = $expected_updated_at_utc_ticks THEN $google_email_reminder_minutes_json
                        ELSE google_email_reminder_minutes_json
                    END,
                    last_synced_at = CASE
                        WHEN calendar_id = $expected_calendar_id THEN $last_synced_at
                        ELSE last_synced_at
                    END,
                    last_synced_at_utc_ticks = CASE
                        WHEN calendar_id = $expected_calendar_id THEN $last_synced_at_utc_ticks
                        ELSE last_synced_at_utc_ticks
                    END,
                    last_synced_google_etag = CASE
                        WHEN calendar_id = $expected_calendar_id THEN COALESCE($last_synced_google_etag, last_synced_google_etag)
                        ELSE last_synced_google_etag
                    END
                WHERE id = $id
                """;
            var appReminderMinutes = CalendarEvent.NormalizeReminderMinutes(calendarEvent.EffectiveAppReminderMinutesBeforeStart);
            var googleEmailReminderMinutes = GetStoredGoogleEmailReminderMinutes(calendarEvent);

            command.Parameters.AddWithValue("$id", calendarEvent.Id);
            command.Parameters.AddWithValue("$expected_calendar_id", calendarEvent.CalendarId);
            command.Parameters.AddWithValue("$expected_updated_at_utc_ticks", calendarEvent.UpdatedAt.UtcTicks);
            command.Parameters.AddWithValue("$google_event_id", (object?)googleEventId ?? DBNull.Value);
            command.Parameters.AddWithValue("$last_synced_google_etag", (object?)lastSyncedGoogleEtag ?? DBNull.Value);
            command.Parameters.AddWithValue("$app_reminder_enabled", appReminderMinutes.Count > 0 ? 1 : 0);
            command.Parameters.AddWithValue("$google_email_reminder_enabled", googleEmailReminderMinutes.Count > 0 ? 1 : 0);
            command.Parameters.AddWithValue("$google_reminder_metadata_json", calendarEvent.GoogleReminderMetadata is null
                ? DBNull.Value
                : JsonSerializer.Serialize(calendarEvent.GoogleReminderMetadata));
            command.Parameters.AddWithValue("$app_reminder_minutes_json", SerializeReminderMinutes(appReminderMinutes));
            command.Parameters.AddWithValue("$google_email_reminder_minutes_json", SerializeReminderMinutes(googleEmailReminderMinutes));
            var syncedAt = DateTimeOffset.Now;
            command.Parameters.AddWithValue("$last_synced_at", syncedAt.ToString("O"));
            command.Parameters.AddWithValue("$last_synced_at_utc_ticks", syncedAt.UtcTicks);
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task<int> MarkSyncedByIdsAsync(IEnumerable<string> ids)
    {
        const int chunkSize = 500;
        var idList = ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (idList.Length == 0)
        {
            return 0;
        }

        var updated = 0;
        await using var connection = OpenConnection();
        await using var transaction = connection.BeginTransaction();
        try
        {
            var syncedAt = DateTimeOffset.Now;
            var now = syncedAt.ToString("O");
            for (var offset = 0; offset < idList.Length; offset += chunkSize)
            {
                var chunk = idList.Skip(offset).Take(chunkSize).ToArray();
                var placeholders = string.Join(", ", Enumerable.Range(0, chunk.Length).Select(index => $"$id{index}"));
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"""
                    UPDATE events
                    SET is_dirty = 0,
                        dirty_fields = NULL,
                        last_synced_at = $last_synced_at,
                        last_synced_at_utc_ticks = $last_synced_at_utc_ticks
                    WHERE id IN ({placeholders})
                    """;
                command.Parameters.AddWithValue("$last_synced_at", now);
                command.Parameters.AddWithValue("$last_synced_at_utc_ticks", syncedAt.UtcTicks);
                for (var index = 0; index < chunk.Length; index++)
                {
                    command.Parameters.AddWithValue($"$id{index}", chunk[index]);
                }

                updated += await command.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }

        return updated;
    }

    public async Task<bool> HardDeleteEventAsync(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM events WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return await command.ExecuteNonQueryAsync() > 0;
    }

    public async Task<bool> TryHardDeleteEventAsync(CalendarEvent plannedEvent)
    {
        ArgumentNullException.ThrowIfNull(plannedEvent);
        await EnterEventMutationAsync();
        try
        {
            await using var connection = OpenConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM events WHERE id = $id AND calendar_id = $calendar_id AND updated_at_utc_ticks = $updated_at_utc_ticks";
            command.Parameters.AddWithValue("$id", plannedEvent.Id);
            command.Parameters.AddWithValue("$calendar_id", plannedEvent.CalendarId);
            command.Parameters.AddWithValue("$updated_at_utc_ticks", plannedEvent.UpdatedAt.UtcTicks);
            return await command.ExecuteNonQueryAsync() > 0;
        }
        finally
        {
            ExitEventMutation();
        }
    }

    public async Task<IReadOnlyList<string>> LoadDuplicateGoogleEventIdsAsync(IReadOnlyCollection<string> calendarIds)
    {
        var ids = calendarIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        var parameters = ids.Select((_, index) => $"$calendar{index}").ToArray();
        command.CommandText = $"""
            SELECT google_event_id
            FROM events
            WHERE google_event_id IS NOT NULL AND calendar_id IN ({string.Join(", ", parameters)})
            GROUP BY google_event_id
            HAVING COUNT(*) > 1
            """;
        for (var index = 0; index < ids.Length; index++)
        {
            command.Parameters.AddWithValue(parameters[index], ids[index]);
        }

        var duplicates = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            duplicates.Add(reader.GetString(0));
        }
        return duplicates;
    }

    public async Task<IReadOnlyList<SyncDuplicateEventMapping>> LoadGoogleEventMappingsAsync(IReadOnlyCollection<string> calendarIds)
    {
        ArgumentNullException.ThrowIfNull(calendarIds);
        var ids = calendarIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0) return [];
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        var parameters = ids.Select((_, index) => $"$calendar{index}").ToArray();
        command.CommandText = $"""
            SELECT events.calendar_id, events.google_event_id, events.id, events.is_deleted, events.is_dirty
            FROM events
            WHERE events.google_event_id IS NOT NULL
              AND events.calendar_id IN ({string.Join(", ", parameters)})
            ORDER BY events.calendar_id, events.google_event_id, events.id
            """;
        for (var index = 0; index < ids.Length; index++) command.Parameters.AddWithValue(parameters[index], ids[index]);
        var mappings = new List<SyncDuplicateEventMapping>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            mappings.Add(new SyncDuplicateEventMapping(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3) != 0, reader.GetInt32(4) != 0));
        }
        return mappings;
    }

    public async Task DeleteEventAsync(CalendarEvent calendarEvent)
    {
        calendarEvent.IsDeleted = true;
        calendarEvent.IsDirty = true;
        await SaveEventAsync(calendarEvent);
    }

    private static void PreserveExistingSyncState(CalendarEvent calendarEvent, CalendarEvent? existing)
    {
        if (existing is null
            || !string.Equals(existing.CalendarId, calendarEvent.CalendarId, StringComparison.Ordinal))
        {
            return;
        }

        calendarEvent.GoogleEventId = existing.GoogleEventId;
        calendarEvent.LastSyncedAt = existing.LastSyncedAt;
        calendarEvent.LastSyncedGoogleEtag = existing.LastSyncedGoogleEtag;
    }

    internal static DateTimeOffset CreateNextUpdatedAt(DateTimeOffset? existingUpdatedAt)
    {
        var now = DateTimeOffset.Now;
        return existingUpdatedAt is not null && now.UtcTicks <= existingUpdatedAt.Value.UtcTicks
            ? existingUpdatedAt.Value.AddTicks(1)
            : now;
    }

    public async Task<string?> GetSyncTokenAsync(string calendarId)
    {
        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", $"sync:{calendarId}");
        return await command.ExecuteScalarAsync() as string;
    }

    public async Task SaveSyncTokenAsync(string calendarId, string? syncToken)
    {
        await using var connection = OpenConnection();
        await using var transaction = connection.BeginTransaction();
        var syncKey = $"sync:{calendarId}";
        var recoveryKey = $"sync-recovery-start:{calendarId}";

        try
        {
            string? existingToken;
            await using (var readToken = connection.CreateCommand())
            {
                readToken.Transaction = transaction;
                readToken.CommandText = "SELECT value FROM settings WHERE key = $key";
                readToken.Parameters.AddWithValue("$key", syncKey);
                existingToken = await readToken.ExecuteScalarAsync() as string;
            }

            if (string.IsNullOrWhiteSpace(syncToken))
            {
                if (!string.IsNullOrWhiteSpace(existingToken))
                {
                    await using var markRecovery = connection.CreateCommand();
                    markRecovery.Transaction = transaction;
                    markRecovery.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES($key, $value)";
                    markRecovery.Parameters.AddWithValue("$key", recoveryKey);
                    markRecovery.Parameters.AddWithValue(
                        "$value",
                        DateTimeOffset.UtcNow.UtcTicks.ToString(CultureInfo.InvariantCulture));
                    await markRecovery.ExecuteNonQueryAsync();
                }

                await using var deleteToken = connection.CreateCommand();
                deleteToken.Transaction = transaction;
                deleteToken.CommandText = "DELETE FROM settings WHERE key = $key";
                deleteToken.Parameters.AddWithValue("$key", syncKey);
                await deleteToken.ExecuteNonQueryAsync();
            }
            else
            {
                string? recoveryStartValue;
                await using (var readRecovery = connection.CreateCommand())
                {
                    readRecovery.Transaction = transaction;
                    readRecovery.CommandText = "SELECT value FROM settings WHERE key = $key";
                    readRecovery.Parameters.AddWithValue("$key", recoveryKey);
                    recoveryStartValue = await readRecovery.ExecuteScalarAsync() as string;
                }

                if (long.TryParse(
                    recoveryStartValue,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var recoveryStartUtcTicks))
                {
                    await using var cleanup = connection.CreateCommand();
                    cleanup.Transaction = transaction;
                    cleanup.CommandText = """
                        DELETE FROM events
                        WHERE calendar_id = $calendar_id
                          AND is_dirty = 0
                          AND google_event_id IS NOT NULL
                          AND TRIM(google_event_id) <> ''
                          AND (last_synced_at_utc_ticks IS NULL OR last_synced_at_utc_ticks < $recovery_start_utc_ticks)
                        """;
                    cleanup.Parameters.AddWithValue("$calendar_id", calendarId);
                    cleanup.Parameters.AddWithValue("$recovery_start_utc_ticks", recoveryStartUtcTicks);
                    await cleanup.ExecuteNonQueryAsync();
                }

                await using (var saveToken = connection.CreateCommand())
                {
                    saveToken.Transaction = transaction;
                    saveToken.CommandText = "INSERT OR REPLACE INTO settings(key, value) VALUES($key, $value)";
                    saveToken.Parameters.AddWithValue("$key", syncKey);
                    saveToken.Parameters.AddWithValue("$value", syncToken);
                    await saveToken.ExecuteNonQueryAsync();
                }

                await using var clearRecovery = connection.CreateCommand();
                clearRecovery.Transaction = transaction;
                clearRecovery.CommandText = "DELETE FROM settings WHERE key = $key";
                clearRecovery.Parameters.AddWithValue("$key", recoveryKey);
                await clearRecovery.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private async Task UpsertEventAsync(CalendarEvent calendarEvent)
    {
        await using var connection = OpenConnection();
        await UpsertEventAsync(connection, transaction: null, calendarEvent, insertOnly: false);
    }

    private static async Task UpsertEventAsync(SqliteConnection connection, SqliteTransaction? transaction, CalendarEvent calendarEvent, bool insertOnly)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var replaceClause = insertOnly ? string.Empty : "OR REPLACE ";
        command.CommandText = $"""
            INSERT {replaceClause}INTO events(
                id, google_event_id, last_synced_google_etag, recurring_event_id, recurring_parent_id, original_start, original_start_utc_ticks, is_recurrence_exception,
                calendar_id, title, description, location, start, end, is_all_day,
                start_utc_ticks, end_utc_ticks,
                color_id, reminder_minutes_before_start, app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted, updated_at, last_synced_at, updated_at_utc_ticks, last_synced_at_utc_ticks, is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json, app_reminder_minutes_json, google_email_reminder_minutes_json)
            VALUES(
                $id, $google_event_id, $last_synced_google_etag, $recurring_event_id, $recurring_parent_id, $original_start, $original_start_utc_ticks, $is_recurrence_exception,
                $calendar_id, $title, $description, $location, $start, $end, $is_all_day,
                $start_utc_ticks, $end_utc_ticks,
                $color_id, $reminder_minutes_before_start, $app_reminder_enabled, $google_email_reminder_enabled, $recurrence_json, $is_deleted, $updated_at, $last_synced_at, $updated_at_utc_ticks, $last_synced_at_utc_ticks, $is_dirty, $is_todo_like, $dirty_fields, $google_reminder_metadata_json, $app_reminder_minutes_json, $google_email_reminder_minutes_json)
            """;
        AddEventParameters(command, calendarEvent);
        await command.ExecuteNonQueryAsync();
    }

    internal static async Task InsertSyncCreateOperationAsync(SqliteConnection connection, SqliteTransaction transaction, SyncCreateOperation operation)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO sync_create_operations(
                operation_id, marker, account_binding_id, calendar_id, local_calendar_id, local_event_id, local_revision_utc_ticks,
                remote_event_id, operation_type, state, reason_code, payload_json, diagnostic, created_at_utc_ticks, updated_at_utc_ticks)
            VALUES($operation_id, $marker, $account_binding_id, $calendar_id, $local_calendar_id, $local_event_id, $local_revision_utc_ticks,
                   $remote_event_id, 'Create', $state, $reason_code, $payload_json, $diagnostic, $created_at_utc_ticks, $updated_at_utc_ticks)
            """;
        command.Parameters.AddWithValue("$operation_id", operation.OperationId);
        command.Parameters.AddWithValue("$marker", operation.Marker);
        command.Parameters.AddWithValue("$account_binding_id", (object?)operation.AccountBindingId ?? DBNull.Value);
        command.Parameters.AddWithValue("$calendar_id", (object?)operation.CalendarId ?? DBNull.Value);
        command.Parameters.AddWithValue("$local_event_id", operation.LocalEventId);
        command.Parameters.AddWithValue("$local_calendar_id", operation.LocalCalendarId!);
        command.Parameters.AddWithValue("$local_revision_utc_ticks", operation.LocalRevisionUtcTicks);
        command.Parameters.AddWithValue("$remote_event_id", (object?)operation.RemoteEventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$state", operation.State.ToString());
        command.Parameters.AddWithValue("$reason_code", (object?)operation.ReasonCode ?? DBNull.Value);
        command.Parameters.AddWithValue("$payload_json", operation.PayloadJson);
        command.Parameters.AddWithValue("$diagnostic", (object?)operation.Diagnostic ?? DBNull.Value);
        command.Parameters.AddWithValue("$created_at_utc_ticks", operation.CreatedAtUtcTicks);
        command.Parameters.AddWithValue("$updated_at_utc_ticks", operation.UpdatedAtUtcTicks);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<string?> FindLocalIdByGoogleEventIdAsync(string calendarId, string? googleEventId)
    {
        if (string.IsNullOrWhiteSpace(googleEventId))
        {
            return null;
        }

        await using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM events WHERE calendar_id = $calendar_id AND google_event_id = $google_event_id LIMIT 1";
        command.Parameters.AddWithValue("$calendar_id", calendarId);
        command.Parameters.AddWithValue("$google_event_id", googleEventId);
        return await command.ExecuteScalarAsync() as string;
    }

    private async Task SeedTagsAsync(SqliteConnection connection)
    {
        foreach (var tag in DefaultCalendarTags.All)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT OR IGNORE INTO tags(name, color, is_visible, priority) VALUES($name, $color, $visible, $priority)";
            command.Parameters.AddWithValue("$name", tag.Name);
            command.Parameters.AddWithValue("$color", tag.Color);
            command.Parameters.AddWithValue("$visible", tag.IsVisible ? 1 : 0);
            command.Parameters.AddWithValue("$priority", tag.Priority);
            await command.ExecuteNonQueryAsync();
        }
    }

    internal SqliteConnection OpenConnection()
    {
        lock (_maintenanceLock)
        {
            if (_databaseMaintenanceRequested && _maintenanceAccess.Value?.IsActive != true)
            {
                throw new InvalidOperationException("Database maintenance is in progress.");
            }

            _activeConnectionCount++;
        }

        var released = 0;
        DatabaseRestoreConnectionLease? coordinationLease = null;
        void ReleaseConnection()
        {
            if (Interlocked.Exchange(ref released, 1) != 0)
            {
                return;
            }

            Interlocked.Exchange(ref coordinationLease, null)?.Dispose();

            lock (_maintenanceLock)
            {
                _activeConnectionCount--;
                if (_activeConnectionCount == 0)
                {
                    _connectionsDrained?.TrySetResult(true);
                }
            }
        }

        SqliteConnection? connection = null;
        try
        {
            var directory = Path.GetDirectoryName(_databasePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            coordinationLease = DatabaseRestoreCoordination.EnterConnection(_databasePath);

            connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                DefaultTimeout = 10,
                // A coordinator lease must cover the native SQLite file-handle lifetime.
                // Pooling would keep that handle alive after this logical connection closes.
                Pooling = false
            }.ToString());
            connection.StateChange += (_, args) =>
            {
                if (args.CurrentState == ConnectionState.Closed)
                {
                    try { ConnectionClosedForTest?.Invoke(); }
                    finally { ReleaseConnection(); }
                }
            };

            connection.Open();
            ConnectionOpenedForTest?.Invoke();
            connection.CreateCollation("CURRENT_CULTURE_IGNORE_CASE", (left, right) =>
                string.Compare(left, right, ignoreCase: true, CultureInfo.CurrentCulture));
            connection.CreateCollation("ORDINAL", StringComparer.Ordinal.Compare);
            return connection;
        }
        catch
        {
            try { connection?.Dispose(); }
            finally
            {
                // A failed close must not allow restore to swap the file under a possibly live
                // native handle. The Closed event normally releases this; this also covers
                // failures before the connection reached Open.
                if (connection is null || connection.State == ConnectionState.Closed)
                {
                    ReleaseConnection();
                }
            }

            throw;
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<IReadOnlyList<CalendarEvent>> ReadEventsAsync(SqliteCommand command, CancellationToken cancellationToken = default)
    {
        var events = new List<CalendarEvent>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            events.Add(ReadEvent(reader));
        }

        return events;
    }

    private static CalendarEvent ReadEvent(SqliteDataReader reader) => new()
    {
                Id = reader.GetString(0),
                GoogleEventId = reader.IsDBNull(1) ? null : reader.GetString(1),
                RecurringEventId = reader.IsDBNull(2) ? null : reader.GetString(2),
                RecurringParentId = reader.IsDBNull(3) ? null : reader.GetString(3),
                OriginalStart = reader.IsDBNull(4) ? null : ParseDateTimeOffset(reader.GetString(4)),
                IsRecurrenceException = reader.GetInt32(5) != 0,
                CalendarId = reader.GetString(6),
                Title = reader.GetString(7),
                Description = reader.IsDBNull(8) ? null : reader.GetString(8),
                Location = reader.IsDBNull(9) ? null : reader.GetString(9),
                Start = ParseDateTimeOffset(reader.GetString(10)),
                End = ParseDateTimeOffset(reader.GetString(11)),
                IsAllDay = reader.GetInt32(12) != 0,
                ColorId = reader.IsDBNull(13) ? null : reader.GetString(13),
                ReminderMinutesBeforeStart = reader.IsDBNull(14) ? null : reader.GetInt32(14),
                AppReminderEnabled = reader.IsDBNull(15) ? null : reader.GetInt32(15) != 0,
                GoogleEmailReminderEnabled = reader.IsDBNull(16) ? null : reader.GetInt32(16) != 0,
                RecurrenceJson = reader.IsDBNull(17) ? null : reader.GetString(17),
                IsDeleted = reader.GetInt32(18) != 0,
                UpdatedAt = ParseDateTimeOffset(reader.GetString(19)),
                LastSyncedAt = reader.IsDBNull(20) ? null : ParseDateTimeOffset(reader.GetString(20)),
                IsDirty = reader.GetInt32(21) != 0,
                IsTodoLike = reader.GetInt32(22) != 0,
                DirtyFields = reader.IsDBNull(23) ? null : reader.GetString(23),
                GoogleReminderMetadata = reader.IsDBNull(24)
                    ? null
                    : DeserializeGoogleReminderMetadata(reader.GetString(24)),
                AppReminderMinutesBeforeStart = reader.FieldCount <= 25 || reader.IsDBNull(25)
                    ? []
                    : DeserializeReminderMinutes(reader.GetString(25)),
                GoogleEmailReminderMinutesBeforeStart = reader.FieldCount <= 26 || reader.IsDBNull(26)
                    ? []
                    : DeserializeReminderMinutes(reader.GetString(26)),
                LastSyncedGoogleEtag = reader.FieldCount <= 27 || reader.IsDBNull(27) ? null : reader.GetString(27)
    };

    private static DateTimeOffset ParseDateTimeOffset(string value)
    {
        return DateTimeOffset.Parse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind);
    }

    private static void AddEventParameters(SqliteCommand command, CalendarEvent calendarEvent)
    {
        var appReminderMinutes = CalendarEvent.NormalizeReminderMinutes(calendarEvent.EffectiveAppReminderMinutesBeforeStart);
        var googleEmailReminderMinutes = GetStoredGoogleEmailReminderMinutes(calendarEvent);
        command.Parameters.AddWithValue("$id", calendarEvent.Id);
        command.Parameters.AddWithValue("$google_event_id", (object?)calendarEvent.GoogleEventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$last_synced_google_etag", (object?)calendarEvent.LastSyncedGoogleEtag ?? DBNull.Value);
        command.Parameters.AddWithValue("$recurring_event_id", (object?)calendarEvent.RecurringEventId ?? DBNull.Value);
        command.Parameters.AddWithValue("$recurring_parent_id", (object?)calendarEvent.RecurringParentId ?? DBNull.Value);
        command.Parameters.AddWithValue("$original_start", calendarEvent.OriginalStart?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$original_start_utc_ticks", calendarEvent.OriginalStart?.UtcTicks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$is_recurrence_exception", calendarEvent.IsRecurrenceException ? 1 : 0);
        command.Parameters.AddWithValue("$calendar_id", calendarEvent.CalendarId);
        command.Parameters.AddWithValue("$title", calendarEvent.Title);
        command.Parameters.AddWithValue("$description", (object?)calendarEvent.Description ?? DBNull.Value);
        command.Parameters.AddWithValue("$location", (object?)calendarEvent.Location ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", calendarEvent.Start.ToString("O"));
        command.Parameters.AddWithValue("$end", calendarEvent.End.ToString("O"));
        command.Parameters.AddWithValue("$start_utc_ticks", calendarEvent.Start.UtcTicks);
        command.Parameters.AddWithValue("$end_utc_ticks", calendarEvent.End.UtcTicks);
        command.Parameters.AddWithValue("$is_all_day", calendarEvent.IsAllDay ? 1 : 0);
        command.Parameters.AddWithValue("$color_id", (object?)calendarEvent.ColorId ?? DBNull.Value);
        command.Parameters.AddWithValue("$reminder_minutes_before_start", appReminderMinutes.Count == 0 ? DBNull.Value : appReminderMinutes[0]);
        command.Parameters.AddWithValue("$app_reminder_enabled", appReminderMinutes.Count > 0 ? 1 : 0);
        command.Parameters.AddWithValue("$google_email_reminder_enabled", googleEmailReminderMinutes.Count > 0 ? 1 : 0);
        command.Parameters.AddWithValue("$recurrence_json", (object?)calendarEvent.RecurrenceJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$is_deleted", calendarEvent.IsDeleted ? 1 : 0);
        command.Parameters.AddWithValue("$updated_at", calendarEvent.UpdatedAt.ToString("O"));
        command.Parameters.AddWithValue("$last_synced_at", calendarEvent.LastSyncedAt?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$updated_at_utc_ticks", calendarEvent.UpdatedAt.UtcTicks);
        command.Parameters.AddWithValue("$last_synced_at_utc_ticks", calendarEvent.LastSyncedAt?.UtcTicks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$is_dirty", calendarEvent.IsDirty ? 1 : 0);
        command.Parameters.AddWithValue("$is_todo_like", calendarEvent.IsTodoLike ? 1 : 0);
        command.Parameters.AddWithValue("$dirty_fields", (object?)calendarEvent.DirtyFields ?? DBNull.Value);
        command.Parameters.AddWithValue("$google_reminder_metadata_json", calendarEvent.GoogleReminderMetadata is null
            ? DBNull.Value
            : JsonSerializer.Serialize(calendarEvent.GoogleReminderMetadata));
        command.Parameters.AddWithValue("$app_reminder_minutes_json", SerializeReminderMinutes(appReminderMinutes));
        command.Parameters.AddWithValue("$google_email_reminder_minutes_json", SerializeReminderMinutes(googleEmailReminderMinutes));
    }

    private static async Task EnsureEventColumnsAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        await EnsureColumnAsync(connection, transaction, "events", "last_synced_google_etag", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "recurring_event_id", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "recurring_parent_id", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "original_start", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "original_start_utc_ticks", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "is_recurrence_exception", "INTEGER NOT NULL DEFAULT 0");
        await EnsureColumnAsync(connection, transaction, "events", "reminder_minutes_before_start", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "app_reminder_enabled", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "google_email_reminder_enabled", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "dirty_fields", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "google_reminder_metadata_json", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "app_reminder_minutes_json", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "google_email_reminder_minutes_json", "TEXT");
        await EnsureColumnAsync(connection, transaction, "events", "start_utc_ticks", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "end_utc_ticks", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "updated_at_utc_ticks", "INTEGER");
        await EnsureColumnAsync(connection, transaction, "events", "last_synced_at_utc_ticks", "INTEGER");
    }

    private static async Task BackfillUtcTicksAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        var rows = new List<(string Id, string Start, string End, string? OriginalStart, string UpdatedAt, string? LastSyncedAt)>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT id, start, end, original_start, updated_at, last_synced_at
                FROM events
                WHERE start_utc_ticks IS NULL
                   OR end_utc_ticks IS NULL
                   OR updated_at_utc_ticks IS NULL
                   OR (original_start IS NOT NULL AND original_start_utc_ticks IS NULL)
                   OR (last_synced_at IS NOT NULL AND last_synced_at_utc_ticks IS NULL)
                """;
            await using var reader = await select.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        foreach (var row in rows)
        {
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE events
                SET start_utc_ticks = $start_utc_ticks,
                    end_utc_ticks = $end_utc_ticks,
                    original_start_utc_ticks = $original_start_utc_ticks,
                    updated_at_utc_ticks = $updated_at_utc_ticks,
                    last_synced_at_utc_ticks = $last_synced_at_utc_ticks
                WHERE id = $id
                """;
            update.Parameters.AddWithValue("$id", row.Id);
            update.Parameters.AddWithValue("$start_utc_ticks", ParseDateTimeOffset(row.Start).UtcTicks);
            update.Parameters.AddWithValue("$end_utc_ticks", ParseDateTimeOffset(row.End).UtcTicks);
            update.Parameters.AddWithValue("$original_start_utc_ticks", row.OriginalStart is null ? DBNull.Value : ParseDateTimeOffset(row.OriginalStart).UtcTicks);
            update.Parameters.AddWithValue("$updated_at_utc_ticks", ParseDateTimeOffset(row.UpdatedAt).UtcTicks);
            update.Parameters.AddWithValue("$last_synced_at_utc_ticks", row.LastSyncedAt is null ? DBNull.Value : ParseDateTimeOffset(row.LastSyncedAt).UtcTicks);
            await update.ExecuteNonQueryAsync();
        }
    }

    private static async Task CreateEventIndexesAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_dates ON events(start, end);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_utc_dates ON events(start_utc_ticks, end_utc_ticks);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_google ON events(calendar_id, google_event_id);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_recurring_parent ON events(recurring_parent_id, original_start);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_utc_recurring_parent ON events(recurring_parent_id, original_start_utc_ticks);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_recurring_event ON events(recurring_event_id, original_start);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_utc_recurring_event ON events(recurring_event_id, original_start_utc_ticks);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_recurring_master_start ON events(start) WHERE recurrence_json IS NOT NULL AND is_recurrence_exception = 0;");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_utc_recurring_master_start ON events(start_utc_ticks) WHERE recurrence_json IS NOT NULL AND is_recurrence_exception = 0;");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_calendar_utc_dates ON events(calendar_id, start_utc_ticks, end_utc_ticks);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_calendar_utc_all ON events(calendar_id, start_utc_ticks, title);");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_calendar_utc_recurrence ON events(calendar_id, start_utc_ticks) WHERE recurrence_json IS NOT NULL AND is_recurrence_exception = 0;");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_calendar_utc_exception_original ON events(calendar_id, original_start_utc_ticks) WHERE is_recurrence_exception = 1;");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_exception_original_start ON events(original_start) WHERE is_recurrence_exception = 1;");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_utc_exception_original_start ON events(original_start_utc_ticks) WHERE is_recurrence_exception = 1;");
        await ExecuteAsync(connection, transaction, "CREATE INDEX IF NOT EXISTS ix_events_utc_dirty_updated ON events(updated_at_utc_ticks) WHERE is_dirty = 1;");
    }

    private static bool HasGooglePopupReminder(GoogleReminderMetadata? metadata)
    {
        return metadata is not null
            && (metadata.PopupMinutes.Count > 0 || metadata.DefaultPopupMinutes.Count > 0);
    }

    private static bool HasGoogleEmailReminder(GoogleReminderMetadata? metadata)
    {
        return metadata is not null
            && (metadata.EmailMinutes.Count > 0 || metadata.DefaultEmailMinutes.Count > 0);
    }

    private static object SerializeReminderMinutes(IEnumerable<int> minutes)
    {
        var normalized = CalendarEvent.NormalizeReminderMinutes(minutes);
        return normalized.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(normalized);
    }

    private static IReadOnlyList<int> GetStoredGoogleEmailReminderMinutes(CalendarEvent calendarEvent)
    {
        var configured = CalendarEvent.NormalizeReminderMinutes(calendarEvent.GoogleEmailReminderMinutesBeforeStart);
        if (configured.Count > 0)
        {
            return configured;
        }

        return calendarEvent.GoogleEmailReminderEnabled == true && calendarEvent.ReminderMinutesBeforeStart is int minutes
            ? [minutes]
            : [];
    }

    private static GoogleReminderMetadata? DeserializeGoogleReminderMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<GoogleReminderMetadata>(json);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static List<int> DeserializeReminderMinutes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return CalendarEvent.NormalizeReminderMinutes(JsonSerializer.Deserialize<List<int>>(json)).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static async Task EnsureColumnAsync(SqliteConnection connection, SqliteTransaction transaction, string tableName, string columnName, string sqlDefinition)
    {
        await using var pragma = connection.CreateCommand();
        pragma.Transaction = transaction;
        pragma.CommandText = $"PRAGMA table_info({tableName})";
        await using var reader = await pragma.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        await ExecuteAsync(connection, transaction, $"ALTER TABLE {tableName} ADD COLUMN {columnName} {sqlDefinition};");
    }

    private sealed class MaintenanceAccessToken
    {
        private int _isActive = 1;

        public bool IsActive => Volatile.Read(ref _isActive) != 0;

        public void Deactivate() => Interlocked.Exchange(ref _isActive, 0);
    }
}
