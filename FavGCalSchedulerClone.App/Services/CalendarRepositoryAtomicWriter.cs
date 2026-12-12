using System.Globalization;
using System.Text.Json;
using FavGCalSchedulerClone.App.Models;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.App.Services;

internal static class CalendarRepositoryAtomicWriter
{
    internal sealed record ExpectedDeletedRemoteEventSet(
        string CalendarId,
        string GoogleEventId,
        string ExcludedId,
        long StartUtcTicks,
        long EndUtcTicks,
        IReadOnlyCollection<string> EventIds);

    public static async Task SaveEventsAsync(
        CalendarRepository repository,
        IEnumerable<CalendarEvent> events,
        IEnumerable<string>? hardDeleteIds = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<SyncCreateOperation>? createOperations = null,
        IReadOnlyCollection<CalendarEvent>? expectedEvents = null,
        IReadOnlyCollection<string>? expectedNewIds = null,
        IReadOnlyCollection<string>? clearRemoteLinkIds = null,
        IReadOnlyCollection<string>? expectedMissingIds = null,
        IReadOnlyCollection<ExpectedDeletedRemoteEventSet>? expectedDeletedRemoteEventSets = null)
    {
        await repository.InitializeAsync();
        var items = events.ToArray();
        var deleteIds = hardDeleteIds?
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];
        var operationsByEventId = (createOperations ?? []).ToDictionary(operation => operation.LocalEventId, StringComparer.Ordinal);
        var expectedItems = expectedEvents?.ToArray() ?? [];
        var expectedNewIdSet = (expectedNewIds ?? []).ToHashSet(StringComparer.Ordinal);
        var clearRemoteLinkIdSet = (clearRemoteLinkIds ?? []).ToHashSet(StringComparer.Ordinal);
        var expectedMissingIdSet = (expectedMissingIds ?? []).ToHashSet(StringComparer.Ordinal);
        var expectedDeletedSets = expectedDeletedRemoteEventSets?.ToArray() ?? [];
        if (expectedMissingIdSet.Count != (expectedMissingIds?.Count ?? 0)
            || expectedMissingIdSet.Any(string.IsNullOrWhiteSpace)
            || expectedItems.Any(item => expectedMissingIdSet.Contains(item.Id)))
            throw new ArgumentException("Expected-missing IDs must be unique and distinct from expected existing events.", nameof(expectedMissingIds));
        var itemIds = items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        if (expectedNewIdSet.Count != (expectedNewIds?.Count ?? 0)
            || expectedNewIdSet.Any(string.IsNullOrWhiteSpace)
            || expectedNewIdSet.Any(id => !itemIds.Contains(id))
            || (expectedNewIdSet.Count > 0 && (itemIds.Count != items.Length
                || items.Any(item => !expectedNewIdSet.Contains(item.Id)))))
        {
            throw new ArgumentException("Every expected-new ID must be unique and included in the same atomic save.", nameof(expectedNewIds));
        }
        if (clearRemoteLinkIdSet.Count != (clearRemoteLinkIds?.Count ?? 0)
            || clearRemoteLinkIdSet.Any(string.IsNullOrWhiteSpace)
            || clearRemoteLinkIdSet.Any(id => !itemIds.Contains(id)))
        {
            throw new ArgumentException("Every remote-link clear ID must be unique and included in the same atomic save.", nameof(clearRemoteLinkIds));
        }
        if (items.Length == 0 && deleteIds.Length == 0 && operationsByEventId.Count == 0 && expectedItems.Length == 0 && expectedNewIdSet.Count == 0 && expectedMissingIdSet.Count == 0 && expectedDeletedSets.Length == 0)
        {
            return;
        }
        if (operationsByEventId.Keys.Any(id => !itemIds.Contains(id)))
        {
            throw new ArgumentException("Every create intent must have a matching event in the same atomic save.", nameof(createOperations));
        }
        if (operationsByEventId.Values.Any(operation =>
                !Guid.TryParseExact(operation.OperationId, "N", out _)
                || !Guid.TryParseExact(operation.Marker, "N", out _)
                || string.IsNullOrWhiteSpace(operation.PayloadJson)
                || operation.State != SyncCreateOperationState.PendingBinding
                || operation.AccountBindingId is not null || operation.CalendarId is not null || operation.RemoteEventId is not null)
            || deleteIds.Any(operationsByEventId.ContainsKey))
        {
            throw new ArgumentException("Batch create intents must be valid, unbound, and separate from hard deletes.", nameof(createOperations));
        }

        await repository.EnterEventMutationAsync(cancellationToken);
        try
        {
            var mutationSnapshots = items.Select(EventMutationSnapshot.Capture).ToArray();
            await using var connection = repository.OpenConnection();
            await using var transaction = connection.BeginTransaction();
            try
            {
                foreach (var expected in expectedItems)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var current = await LoadExistingAsync(connection, transaction, expected.Id, cancellationToken);
                    if (!MatchesExpectedMutationState(expected, current))
                    {
                        throw new InvalidOperationException("一括処理の確認後に予定が変更されました。対象を再読み込みしてからやり直してください。");
                    }
                }

                foreach (var missingId in expectedMissingIdSet)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await LoadExistingAsync(connection, transaction, missingId, cancellationToken) is not null)
                        throw new InvalidOperationException("元に戻す予定が変更されています。同期状態を確認してください。");
                }

                foreach (var expectedSet in expectedDeletedSets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = """
                        SELECT id FROM events
                        WHERE is_deleted = 1 AND calendar_id = $calendar_id AND google_event_id = $google_event_id
                          AND id <> $excluded_id
                          AND ( (start_utc_ticks < $end_ticks AND end_utc_ticks > $start_ticks)
                             OR (recurrence_json IS NOT NULL AND is_recurrence_exception = 0 AND start_utc_ticks < $end_ticks)
                             OR (is_recurrence_exception = 1 AND original_start_utc_ticks IS NOT NULL
                                 AND original_start_utc_ticks >= $start_ticks AND original_start_utc_ticks < $end_ticks) )
                        ORDER BY id
                        """;
                    command.Parameters.AddWithValue("$calendar_id", expectedSet.CalendarId);
                    command.Parameters.AddWithValue("$google_event_id", expectedSet.GoogleEventId);
                    command.Parameters.AddWithValue("$excluded_id", expectedSet.ExcludedId);
                    command.Parameters.AddWithValue("$start_ticks", expectedSet.StartUtcTicks);
                    command.Parameters.AddWithValue("$end_ticks", expectedSet.EndUtcTicks);
                    var currentIds = new List<string>();
                    await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                    {
                        while (await reader.ReadAsync(cancellationToken)) currentIds.Add(reader.GetString(0));
                    }
                    if (!currentIds.SequenceEqual(expectedSet.EventIds.OrderBy(id => id, StringComparer.Ordinal)))
                        throw new InvalidOperationException("削除済み予定の一覧がUndo処理中に変更されました。再読み込みしてからやり直してください。");
                }

                foreach (var expectedNewId in expectedNewIdSet)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await LoadExistingAsync(connection, transaction, expectedNewId, cancellationToken) is not null)
                        throw new InvalidOperationException("CSV import preview is stale because an event with a planned ID already exists.");

                    await using var intentCommand = connection.CreateCommand();
                    intentCommand.Transaction = transaction;
                    intentCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM sync_create_operations WHERE local_event_id = $id)";
                    intentCommand.Parameters.AddWithValue("$id", expectedNewId);
                    if (Convert.ToInt64(await intentCommand.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) != 0)
                        throw new InvalidOperationException("CSV import preview is stale because a create intent with a planned ID already exists.");
                }

                foreach (var calendarEvent in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // expectedNewIdSet was validated while this non-deferred write transaction
                    // held SQLite's writer reservation. Re-reading each row here is redundant;
                    // no other writer can insert one before this transaction commits.
                    var existing = expectedNewIdSet.Contains(calendarEvent.Id)
                        ? null
                        : await LoadExistingAsync(connection, transaction, calendarEvent.Id, cancellationToken);
                    if (!clearRemoteLinkIdSet.Contains(calendarEvent.Id))
                    {
                        PreserveExistingRemoteLink(calendarEvent, existing);
                    }
                    calendarEvent.DirtyFields = EventDirtyFieldTracker.Merge(
                        existing?.DirtyFields ?? calendarEvent.DirtyFields,
                        existing,
                        calendarEvent);
                    calendarEvent.UpdatedAt = CalendarRepository.CreateNextUpdatedAt(existing?.UpdatedAt);
                    calendarEvent.IsTodoLike = TodoMarkerService.IsTodoLike(calendarEvent);
                    await UpsertAsync(connection, transaction, calendarEvent, cancellationToken);
                    var pendingIntent = await LoadPendingCreateIntentAsync(connection, transaction, calendarEvent.Id, cancellationToken);
                    if (pendingIntent is not null && !calendarEvent.IsRecurrenceException)
                    {
                        // A PendingBinding intent has never crossed the network boundary. Keep
                        // its stable operation/marker identity while retargeting its local
                        // calendar and payload in the same transaction as the event edit.
                        var payload = JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(calendarEvent));
                        await using var retarget = connection.CreateCommand();
                        retarget.Transaction = transaction;
                        retarget.CommandText = """
                            UPDATE sync_create_operations
                            SET local_calendar_id = $calendar_id,
                                local_revision_utc_ticks = $revision,
                                payload_json = $payload,
                                updated_at_utc_ticks = $updated
                            WHERE operation_id = $operation_id AND marker = $marker
                              AND local_event_id = $event_id AND state = 'PendingBinding'
                              AND updated_at_utc_ticks = $expected_updated
                            """;
                        retarget.Parameters.AddWithValue("$calendar_id", calendarEvent.CalendarId);
                        retarget.Parameters.AddWithValue("$revision", calendarEvent.UpdatedAt.UtcTicks);
                        retarget.Parameters.AddWithValue("$payload", payload);
                        retarget.Parameters.AddWithValue("$updated", Math.Max(DateTimeOffset.UtcNow.UtcTicks, pendingIntent.Value.UpdatedAt + 1));
                        retarget.Parameters.AddWithValue("$operation_id", pendingIntent.Value.OperationId);
                        retarget.Parameters.AddWithValue("$marker", pendingIntent.Value.Marker);
                        retarget.Parameters.AddWithValue("$event_id", calendarEvent.Id);
                        retarget.Parameters.AddWithValue("$expected_updated", pendingIntent.Value.UpdatedAt);
                        if (await retarget.ExecuteNonQueryAsync(cancellationToken) != 1)
                            throw new InvalidOperationException("同期intentが並行して変更されたため、予定の保存を取り消しました。再読み込みしてからやり直してください。");
                        operationsByEventId.Remove(calendarEvent.Id);
                    }
                    if (operationsByEventId.TryGetValue(calendarEvent.Id, out var operation))
                    {
                        var isCalendarMove = existing is not null
                            && !string.Equals(existing.CalendarId, calendarEvent.CalendarId, StringComparison.Ordinal)
                            && string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId);
                        if (existing is not null && !isCalendarMove
                            || !string.IsNullOrWhiteSpace(calendarEvent.GoogleEventId)
                            || calendarEvent.IsDeleted || calendarEvent.IsRecurrenceException || !calendarEvent.IsDirty
                            || operation.State != SyncCreateOperationState.PendingBinding
                            || operation.AccountBindingId is not null || operation.CalendarId is not null
                            || operation.RemoteEventId is not null
                            || operation.LocalCalendarId is not null
                                && !string.Equals(operation.LocalCalendarId, calendarEvent.CalendarId, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException("Only an explicitly new or calendar-moved live event without a remote identity can receive a create intent.");
                        }

                        await using (var existingIntent = connection.CreateCommand())
                        {
                            existingIntent.Transaction = transaction;
                            existingIntent.CommandText = "SELECT EXISTS(SELECT 1 FROM sync_create_operations WHERE local_event_id = $id AND state <> 'Confirmed')";
                            existingIntent.Parameters.AddWithValue("$id", calendarEvent.Id);
                            if (Convert.ToInt64(await existingIntent.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) != 0)
                                throw new InvalidOperationException("A local event cannot receive a duplicate create intent.");
                        }

                        await CalendarRepository.InsertSyncCreateOperationAsync(connection, transaction, operation with
                        {
                            LocalRevisionUtcTicks = calendarEvent.UpdatedAt.UtcTicks,
                            LocalCalendarId = calendarEvent.CalendarId,
                            CreatedAtUtcTicks = operation.CreatedAtUtcTicks == 0 ? DateTimeOffset.UtcNow.UtcTicks : operation.CreatedAtUtcTicks,
                            UpdatedAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks
                        });
                        operationsByEventId.Remove(calendarEvent.Id);
                    }
                }

                if (operationsByEventId.Count > 0)
                {
                    throw new InvalidOperationException("One or more create intents were not applied to a new event.");
                }

                foreach (var id in deleteIds)
                {
                    var operationStates = new List<string>();
                    await using (var operation = connection.CreateCommand())
                    {
                        operation.Transaction = transaction;
                        operation.CommandText = "SELECT state FROM sync_create_operations WHERE local_event_id = $id ORDER BY created_at_utc_ticks";
                        operation.Parameters.AddWithValue("$id", id);
                        await using var reader = await operation.ExecuteReaderAsync(cancellationToken);
                        while (await reader.ReadAsync(cancellationToken)) operationStates.Add(reader.GetString(0));
                    }

                    var pendingBindings = operationStates.Count(state => state == nameof(SyncCreateOperationState.PendingBinding));
                    var confirmedHistory = operationStates.Any(state => state == nameof(SyncCreateOperationState.Confirmed));
                    var unresolvedStates = operationStates.Where(state =>
                        state is not (nameof(SyncCreateOperationState.PendingBinding) or nameof(SyncCreateOperationState.Confirmed))).ToArray();
                    if (pendingBindings > 1)
                        throw new InvalidOperationException("この予定に複数の未送信同期intentがあります。同期センターで確認してください。");
                    if (unresolvedStates.Length > 1)
                        throw new InvalidOperationException("この予定に複数の未確定な同期intentがあります。同期センターで確認してください。");
                    if (unresolvedStates.Any(state => state is nameof(SyncCreateOperationState.Held) or nameof(SyncCreateOperationState.Orphaned)))
                        throw new InvalidOperationException("新規登録結果が確定していない予定を削除できません。同期センターで登録状態を確認してください。");

                    if (unresolvedStates.Length > 0 || confirmedHistory)
                    {
                        var deletedAt = CalendarRepository.CreateNextUpdatedAt(DateTimeOffset.UtcNow);
                        await using var markDeleted = connection.CreateCommand();
                        markDeleted.Transaction = transaction;
                        markDeleted.CommandText = """
                            UPDATE events
                            SET is_deleted = 1, is_dirty = 1, updated_at = $updated_at,
                                updated_at_utc_ticks = $updated_at_ticks,
                                dirty_fields = CASE WHEN dirty_fields IS NULL OR dirty_fields = '' THEN 'Deleted' ELSE dirty_fields END
                            WHERE id = $id
                            """;
                        markDeleted.Parameters.AddWithValue("$updated_at", deletedAt.ToString("O"));
                        markDeleted.Parameters.AddWithValue("$updated_at_ticks", deletedAt.UtcTicks);
                        markDeleted.Parameters.AddWithValue("$id", id);
                        await markDeleted.ExecuteNonQueryAsync(cancellationToken);
                        if (pendingBindings == 1)
                        {
                            await using var deleteUnsent = connection.CreateCommand();
                            deleteUnsent.Transaction = transaction;
                            deleteUnsent.CommandText = "DELETE FROM sync_create_operations WHERE local_event_id = $id AND state = 'PendingBinding'";
                            deleteUnsent.Parameters.AddWithValue("$id", id);
                            await deleteUnsent.ExecuteNonQueryAsync(cancellationToken);
                        }
                        continue;
                    }

                    if (pendingBindings == 1)
                    {
                        await using var deleteOperation = connection.CreateCommand();
                        deleteOperation.Transaction = transaction;
                        deleteOperation.CommandText = "DELETE FROM sync_create_operations WHERE local_event_id = $id AND state = 'PendingBinding'";
                        deleteOperation.Parameters.AddWithValue("$id", id);
                        await deleteOperation.ExecuteNonQueryAsync(cancellationToken);
                    }

                    await using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "DELETE FROM events WHERE id = $id";
                    command.Parameters.AddWithValue("$id", id);
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await RollbackSafelyAsync(transaction);
                foreach (var snapshot in mutationSnapshots)
                {
                    snapshot.Restore();
                }
                throw;
            }
        }
        finally
        {
            repository.ExitEventMutation();
        }
    }

    private static async Task<(string OperationId, string Marker, long UpdatedAt)?> LoadPendingCreateIntentAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT operation_id, marker, updated_at_utc_ticks FROM sync_create_operations WHERE local_event_id = $id AND state = 'PendingBinding' LIMIT 2";
        command.Parameters.AddWithValue("$id", eventId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var result = (reader.GetString(0), reader.GetString(1), reader.GetInt64(2));
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("この予定に複数の未送信同期intentがあります。同期センターで確認してください。");
        return result;
    }

    private static void PreserveExistingRemoteLink(CalendarEvent current, CalendarEvent? existing)
    {
        if (existing is null
            || !string.Equals(existing.CalendarId, current.CalendarId, StringComparison.Ordinal))
        {
            return;
        }

        current.GoogleEventId = existing.GoogleEventId;
        current.LastSyncedAt = existing.LastSyncedAt;
        current.LastSyncedGoogleEtag = existing.LastSyncedGoogleEtag;
    }

    private static bool MatchesExpectedMutationState(CalendarEvent expected, CalendarEvent? current) =>
        current is not null
        && string.Equals(expected.Id, current.Id, StringComparison.Ordinal)
        && expected.UpdatedAt.UtcTicks == current.UpdatedAt.UtcTicks
        && string.Equals(expected.CalendarId, current.CalendarId, StringComparison.Ordinal)
        && string.Equals(expected.GoogleEventId, current.GoogleEventId, StringComparison.Ordinal)
        && string.Equals(expected.LastSyncedGoogleEtag, current.LastSyncedGoogleEtag, StringComparison.Ordinal)
        && expected.LastSyncedAt?.UtcTicks == current.LastSyncedAt?.UtcTicks
        && expected.IsDeleted == current.IsDeleted
        && expected.IsDirty == current.IsDirty
        && string.Equals(expected.DirtyFields, current.DirtyFields, StringComparison.Ordinal)
        && string.Equals(expected.RecurringEventId, current.RecurringEventId, StringComparison.Ordinal)
        && string.Equals(expected.RecurringParentId, current.RecurringParentId, StringComparison.Ordinal)
        && expected.OriginalStart?.Ticks == current.OriginalStart?.Ticks
        && expected.OriginalStart?.Offset == current.OriginalStart?.Offset
        && expected.IsRecurrenceException == current.IsRecurrenceException
        && string.Equals(expected.Title, current.Title, StringComparison.Ordinal)
        && string.Equals(expected.Description, current.Description, StringComparison.Ordinal)
        && string.Equals(expected.Location, current.Location, StringComparison.Ordinal)
        && expected.Start.Ticks == current.Start.Ticks
        && expected.Start.Offset == current.Start.Offset
        && expected.End.Ticks == current.End.Ticks
        && expected.End.Offset == current.End.Offset
        && expected.IsAllDay == current.IsAllDay
        && string.Equals(expected.StartTimeZoneId, current.StartTimeZoneId, StringComparison.Ordinal)
        && string.Equals(expected.EndTimeZoneId, current.EndTimeZoneId, StringComparison.Ordinal)
        && string.Equals(expected.ColorId, current.ColorId, StringComparison.Ordinal)
        && string.Equals(expected.RecurrenceJson, current.RecurrenceJson, StringComparison.Ordinal)
        && expected.IsTodoLike == current.IsTodoLike
        && expected.ReminderMinutesBeforeStart == current.ReminderMinutesBeforeStart
        && expected.EffectiveAppReminderMinutesBeforeStart.SequenceEqual(current.EffectiveAppReminderMinutesBeforeStart)
        && expected.EffectiveGoogleEmailReminderMinutesBeforeStart.SequenceEqual(current.EffectiveGoogleEmailReminderMinutesBeforeStart)
        && string.Equals(JsonSerializer.Serialize(expected.GoogleReminderMetadata), JsonSerializer.Serialize(current.GoogleReminderMetadata), StringComparison.Ordinal);

    private static async Task<CalendarEvent?> LoadExistingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string id,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT google_event_id, last_synced_google_etag, calendar_id, title, description, location,
                   start, end, is_all_day, color_id, reminder_minutes_before_start,
                   app_reminder_enabled, google_email_reminder_enabled, recurrence_json,
                   is_deleted, last_synced_at, is_dirty, dirty_fields, google_reminder_metadata_json,
                   app_reminder_minutes_json, google_email_reminder_minutes_json, updated_at,
                   recurring_event_id, recurring_parent_id, original_start, is_recurrence_exception, is_todo_like
            FROM events WHERE id = $id LIMIT 1
            """;
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new CalendarEvent
        {
            Id = id,
            GoogleEventId = reader.IsDBNull(0) ? null : reader.GetString(0),
            LastSyncedGoogleEtag = reader.IsDBNull(1) ? null : reader.GetString(1),
            CalendarId = reader.GetString(2),
            Title = reader.GetString(3),
            Description = reader.IsDBNull(4) ? null : reader.GetString(4),
            Location = reader.IsDBNull(5) ? null : reader.GetString(5),
            Start = ParseDateTimeOffset(reader.GetString(6)),
            End = ParseDateTimeOffset(reader.GetString(7)),
            IsAllDay = reader.GetInt32(8) != 0,
            ColorId = reader.IsDBNull(9) ? null : reader.GetString(9),
            ReminderMinutesBeforeStart = reader.IsDBNull(10) ? null : reader.GetInt32(10),
            AppReminderEnabled = reader.IsDBNull(11) ? null : reader.GetInt32(11) != 0,
            GoogleEmailReminderEnabled = reader.IsDBNull(12) ? null : reader.GetInt32(12) != 0,
            RecurrenceJson = reader.IsDBNull(13) ? null : reader.GetString(13),
            IsDeleted = reader.GetInt32(14) != 0,
            LastSyncedAt = reader.IsDBNull(15) ? null : ParseDateTimeOffset(reader.GetString(15)),
            IsDirty = reader.GetInt32(16) != 0,
            DirtyFields = reader.IsDBNull(17) ? null : reader.GetString(17),
            GoogleReminderMetadata = reader.IsDBNull(18) ? null : DeserializeGoogleReminderMetadata(reader.GetString(18)),
            AppReminderMinutesBeforeStart = reader.IsDBNull(19) ? [] : DeserializeReminderMinutes(reader.GetString(19)),
            GoogleEmailReminderMinutesBeforeStart = reader.IsDBNull(20) ? [] : DeserializeReminderMinutes(reader.GetString(20)),
            UpdatedAt = ParseDateTimeOffset(reader.GetString(21)),
            RecurringEventId = reader.IsDBNull(22) ? null : reader.GetString(22),
            RecurringParentId = reader.IsDBNull(23) ? null : reader.GetString(23),
            OriginalStart = reader.IsDBNull(24) ? null : ParseDateTimeOffset(reader.GetString(24)),
            IsRecurrenceException = reader.GetInt32(25) != 0,
            IsTodoLike = reader.GetInt32(26) != 0
        };
    }

    private static async Task UpsertAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CalendarEvent calendarEvent,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR REPLACE INTO events(
                id, google_event_id, last_synced_google_etag, recurring_event_id, recurring_parent_id,
                original_start, original_start_utc_ticks, is_recurrence_exception,
                calendar_id, title, description, location, start, end, is_all_day,
                start_utc_ticks, end_utc_ticks, color_id, reminder_minutes_before_start,
                app_reminder_enabled, google_email_reminder_enabled, recurrence_json, is_deleted,
                updated_at, last_synced_at, updated_at_utc_ticks, last_synced_at_utc_ticks,
                is_dirty, is_todo_like, dirty_fields, google_reminder_metadata_json,
                app_reminder_minutes_json, google_email_reminder_minutes_json)
            VALUES(
                $id, $google_event_id, $last_synced_google_etag, $recurring_event_id, $recurring_parent_id,
                $original_start, $original_start_utc_ticks, $is_recurrence_exception,
                $calendar_id, $title, $description, $location, $start, $end, $is_all_day,
                $start_utc_ticks, $end_utc_ticks, $color_id, $reminder_minutes_before_start,
                $app_reminder_enabled, $google_email_reminder_enabled, $recurrence_json, $is_deleted,
                $updated_at, $last_synced_at, $updated_at_utc_ticks, $last_synced_at_utc_ticks,
                $is_dirty, $is_todo_like, $dirty_fields, $google_reminder_metadata_json,
                $app_reminder_minutes_json, $google_email_reminder_minutes_json)
            """;
        AddEventParameters(command, calendarEvent);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddEventParameters(SqliteCommand command, CalendarEvent calendarEvent)
    {
        var appReminderMinutes = CalendarEvent.NormalizeReminderMinutes(calendarEvent.EffectiveAppReminderMinutesBeforeStart);
        var googleEmailReminderMinutes = CalendarEvent.NormalizeReminderMinutes(calendarEvent.GoogleEmailReminderMinutesBeforeStart);
        if (googleEmailReminderMinutes.Count == 0
            && calendarEvent.GoogleEmailReminderEnabled == true
            && calendarEvent.ReminderMinutesBeforeStart is int fallbackEmailMinutes)
        {
            googleEmailReminderMinutes = CalendarEvent.NormalizeReminderMinutes([fallbackEmailMinutes]);
        }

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

    private static async Task RollbackSafelyAsync(SqliteTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception rollbackException)
        {
            System.Diagnostics.Debug.WriteLine(rollbackException.GetType().FullName);
        }
    }

    private static DateTimeOffset ParseDateTimeOffset(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static GoogleReminderMetadata? DeserializeGoogleReminderMetadata(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<GoogleReminderMetadata>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<int> DeserializeReminderMinutes(string json)
    {
        try
        {
            return CalendarEvent.NormalizeReminderMinutes(JsonSerializer.Deserialize<List<int>>(json)).ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static object SerializeReminderMinutes(IEnumerable<int> minutes)
    {
        var normalized = CalendarEvent.NormalizeReminderMinutes(minutes);
        return normalized.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(normalized);
    }

    private sealed class EventMutationSnapshot
    {
        private readonly CalendarEvent _calendarEvent;
        private readonly string? _googleEventId;
        private readonly DateTimeOffset? _lastSyncedAt;
        private readonly string? _lastSyncedGoogleEtag;
        private readonly string? _dirtyFields;
        private readonly DateTimeOffset _updatedAt;
        private readonly bool _isTodoLike;

        private EventMutationSnapshot(CalendarEvent calendarEvent)
        {
            _calendarEvent = calendarEvent;
            _googleEventId = calendarEvent.GoogleEventId;
            _lastSyncedAt = calendarEvent.LastSyncedAt;
            _lastSyncedGoogleEtag = calendarEvent.LastSyncedGoogleEtag;
            _dirtyFields = calendarEvent.DirtyFields;
            _updatedAt = calendarEvent.UpdatedAt;
            _isTodoLike = calendarEvent.IsTodoLike;
        }

        public static EventMutationSnapshot Capture(CalendarEvent calendarEvent) => new(calendarEvent);

        public void Restore()
        {
            _calendarEvent.GoogleEventId = _googleEventId;
            _calendarEvent.LastSyncedAt = _lastSyncedAt;
            _calendarEvent.LastSyncedGoogleEtag = _lastSyncedGoogleEtag;
            _calendarEvent.DirtyFields = _dirtyFields;
            _calendarEvent.UpdatedAt = _updatedAt;
            _calendarEvent.IsTodoLike = _isTodoLike;
        }
    }
}
