using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class SyncPersistenceCoreTests
{
    [Fact]
    public async Task InitializeAsync_StoresSchemaVersionAndIsIdempotent()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            await repository.SaveEventAsync(CreateEvent("preserved"));
            await repository.InitializeAsync();

            await using var connection = OpenConnection(databasePath);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            Assert.Equal(3L, (long)(await command.ExecuteScalarAsync())!);
            Assert.Equal("preserved", (await repository.FindEventByIdAsync("preserved"))!.Id);
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InitializeAsync_MigratesVersionOneCreateOperationsWithLocalCalendarIdentity()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var local = CreateEvent("v1-operation");
            local.CalendarId = "local-calendar-alias";
            var pending = CreateOperation(local.Id, Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(local, pending);
            SqliteConnection.ClearAllPools();
            await using (var connection = OpenConnection(databasePath))
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "ALTER TABLE sync_create_operations DROP COLUMN local_calendar_id; PRAGMA user_version = 1;";
                await command.ExecuteNonQueryAsync();
            }

            var reopened = new CalendarRepository(databasePath);
            await reopened.InitializeAsync();
            var migrated = Assert.Single(await reopened.LoadSyncCreateOperationsAsync(local.Id));
            Assert.Equal("local-calendar-alias", migrated.LocalCalendarId);
            Assert.Equal(SyncCreateOperationState.PendingBinding, migrated.State);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InitializeAsync_RecoversCancellationReasonFromLegacyDiagnostic()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var local = CreateEvent("legacy-cancelled-operation");
            var pending = CreateOperation(local.Id, Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(local, pending);
            var stored = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
            Assert.True(await repository.TryUpdateSyncCreateOperationAsync(stored with
            {
                State = SyncCreateOperationState.Held,
                Diagnostic = "Cancelled before any Google request because the local event was deleted."
            }, stored.UpdatedAtUtcTicks));
            SqliteConnection.ClearAllPools();
            await using (var connection = OpenConnection(databasePath))
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "ALTER TABLE sync_create_operations DROP COLUMN reason_code; PRAGMA user_version = 2;";
                await command.ExecuteNonQueryAsync();
            }

            var reopened = new CalendarRepository(databasePath);
            await reopened.InitializeAsync();
            var migrated = Assert.Single(await reopened.LoadSyncCreateOperationsAsync(local.Id));
            Assert.Equal(SyncCreateOperationState.Held, migrated.State);
            Assert.Equal("CancelledBeforeRequest", migrated.ReasonCode);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InitializeAsync_RejectsUnknownFutureSchemaBeforeCreatingApplicationTables()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await using (var connection = OpenConnection(databasePath))
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA user_version = 900; CREATE TABLE sentinel(value TEXT);";
                await command.ExecuteNonQueryAsync();
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(() => repository.InitializeAsync());
            Assert.Contains("newer than the supported version", exception.Message);

            await using var check = OpenConnection(databasePath);
            await using var tables = check.CreateCommand();
            tables.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
            await using var reader = await tables.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("sentinel", reader.GetString(0));
            Assert.False(await reader.ReadAsync());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InitializeAsync_RollsBackLegacySchemaChangesWhenMigrationFails()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await using (var connection = OpenConnection(databasePath))
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "CREATE TABLE events(id TEXT PRIMARY KEY, calendar_id TEXT NOT NULL);";
                await command.ExecuteNonQueryAsync();
            }

            await Assert.ThrowsAsync<SqliteException>(() => repository.InitializeAsync());

            await using var check = OpenConnection(databasePath);
            await using var columns = check.CreateCommand();
            columns.CommandText = "PRAGMA table_info(events);";
            await using var reader = await columns.ExecuteReaderAsync();
            var names = new List<string>();
            while (await reader.ReadAsync()) names.Add(reader.GetString(1));
            Assert.Equal(["id", "calendar_id"], names);
            await using var version = check.CreateCommand();
            version.CommandText = "PRAGMA user_version;";
            Assert.Equal(0L, (long)(await version.ExecuteScalarAsync())!);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task InitializeAsync_MigratesLegacyRowsWithoutChangingExistingSyncState()
    {
        var (directory, databasePath, repository) = CreateRepository();
        var start = new DateTimeOffset(2026, 7, 2, 9, 0, 0, TimeSpan.FromHours(9));
        try
        {
            await using (var connection = OpenConnection(databasePath))
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    CREATE TABLE events(
                        id TEXT PRIMARY KEY, google_event_id TEXT, last_synced_google_etag TEXT, dirty_fields TEXT,
                        calendar_id TEXT NOT NULL, title TEXT NOT NULL,
                        description TEXT, location TEXT, start TEXT NOT NULL, end TEXT NOT NULL,
                        is_all_day INTEGER NOT NULL, color_id TEXT, reminder_minutes_before_start INTEGER,
                        recurrence_json TEXT, is_deleted INTEGER NOT NULL, updated_at TEXT NOT NULL,
                        last_synced_at TEXT, is_dirty INTEGER NOT NULL, is_todo_like INTEGER NOT NULL);
                    CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    INSERT INTO settings(key, value) VALUES('synthetic-setting', 'preserve-me');
                    INSERT INTO events(id, google_event_id, last_synced_google_etag, dirty_fields, calendar_id, title, start, end, is_all_day,
                                       recurrence_json, is_deleted, updated_at, last_synced_at, is_dirty, is_todo_like)
                    VALUES('legacy-row', 'remote-legacy', 'etag-legacy', 'Title', 'calendar-legacy', 'Synthetic legacy',
                           '2026-07-02T09:00:00.0000000+09:00', '2026-07-02T10:00:00.0000000+09:00',
                           0, 'FREQ=DAILY', 0, '2026-07-01T12:00:00.0000000+09:00',
                           '2026-06-30T12:00:00.0000000+09:00', 1, 0);
                    """;
                await command.ExecuteNonQueryAsync();
            }

            await repository.InitializeAsync();

            var row = await repository.FindEventByIdAsync("legacy-row");
            Assert.NotNull(row);
            Assert.Equal("remote-legacy", row!.GoogleEventId);
            Assert.Equal("calendar-legacy", row.CalendarId);
            Assert.Equal("Synthetic legacy", row.Title);
            Assert.Equal(start, row.Start);
            Assert.True(row.IsDirty);
            Assert.Equal("FREQ=DAILY", row.RecurrenceJson);
            Assert.Equal("etag-legacy", row.LastSyncedGoogleEtag);
            Assert.Equal("Title", row.DirtyFields);
            Assert.Equal("preserve-me", await repository.LoadSettingValueAsync("synthetic-setting"));
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync());
            Assert.Null(await repository.FindSyncEventSnapshotAsync("legacy-row", "account", "calendar-legacy", "remote-legacy"));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task SaveNewEventWithCreateOperationAsync_RollsBackEventIfIntentInsertFails()
    {
        var (directory, _, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var first = CreateOperation("event-a", Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(CreateEvent("event-a"), first);

            var duplicateMarkerOperation = CreateOperation("event-b", first.Marker);
            var duplicateEvent = CreateEvent("event-b");
            var originalUpdatedAt = duplicateEvent.UpdatedAt;
            var originalDirtyFields = duplicateEvent.DirtyFields;
            await Assert.ThrowsAsync<SqliteException>(() => repository.SaveNewEventWithCreateOperationAsync(
                duplicateEvent, duplicateMarkerOperation));

            Assert.Null(await repository.FindEventByIdAsync("event-b"));
            Assert.Equal(originalUpdatedAt, duplicateEvent.UpdatedAt);
            Assert.Equal(originalDirtyFields, duplicateEvent.DirtyFields);
            Assert.True(duplicateEvent.IsDirty);
            var storedOperations = await repository.LoadSyncCreateOperationsAsync();
            var stored = Assert.Single(storedOperations);
            Assert.Equal("event-a", stored.LocalEventId);
            Assert.Equal(first.OperationId, stored.OperationId);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task SaveLegacyEventWithCreateOperationAsync_RequiresUnchangedDirtyRowAndCreatesOneIntent()
    {
        var (directory, _, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var legacy = CreateEvent("legacy-approved");
            await repository.SaveEventAsync(legacy);
            var snapshot = await repository.FindEventByIdAsync(legacy.Id);
            var payload = System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(snapshot!));
            var intent = SyncCreateOperation.CreatePending(snapshot!, payload);

            await repository.SaveLegacyEventWithCreateOperationAsync(snapshot!, intent);

            var durable = Assert.Single(await repository.LoadSyncCreateOperationsAsync(legacy.Id));
            var unchanged = await repository.FindEventByIdAsync(legacy.Id);
            Assert.Equal(SyncCreateOperationState.PendingBinding, durable.State);
            Assert.Null(durable.AccountBindingId);
            Assert.Null(unchanged!.GoogleEventId);
            Assert.True(unchanged.IsDirty);
            Assert.Equal(legacy.Title, unchanged.Title);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveLegacyEventWithCreateOperationAsync(snapshot!, intent));

            var changedLegacy = CreateEvent("legacy-changed-during-confirmation");
            await repository.SaveEventAsync(changedLegacy);
            var staleSnapshot = await repository.FindEventByIdAsync(changedLegacy.Id);
            var staleIntent = SyncCreateOperation.CreatePending(staleSnapshot!,
                System.Text.Json.JsonSerializer.Serialize(GoogleEventMapper.ToGoogleEvent(staleSnapshot!)));
            staleSnapshot!.Title = "changed after confirmation began";
            await repository.SaveEventAsync(staleSnapshot);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveLegacyEventWithCreateOperationAsync(
                staleSnapshot, staleIntent));
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync(changedLegacy.Id));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task AtomicUndo_CancelsOnlyUnsentIntentAndKeepsPossiblySentEventAsTombstone()
    {
        var (directory, _, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var unsent = CreateEvent("unsent-undo");
            var unsentOperation = CreateOperation(unsent.Id, Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(unsent, unsentOperation);
            await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [], [unsent.Id]);
            Assert.Null(await repository.FindEventByIdAsync(unsent.Id));
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync(unsent.Id));

            var possiblySent = CreateEvent("sent-undo");
            var pending = CreateOperation(possiblySent.Id, Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(possiblySent, pending);
            var stored = Assert.Single(await repository.LoadSyncCreateOperationsAsync(possiblySent.Id));
            var ready = stored with
            {
                AccountBindingId = "account-binding",
                CalendarId = "calendar-id",
                RemoteEventId = stored.OperationId,
                State = SyncCreateOperationState.Ready
            };
            Assert.True(await repository.TryPrepareSyncCreateOperationAsync(ready, stored.UpdatedAtUtcTicks, stored.LocalRevisionUtcTicks));
            stored = Assert.Single(await repository.LoadSyncCreateOperationsAsync(possiblySent.Id));
            Assert.True(await repository.TryUpdateSyncCreateOperationAsync(stored with { State = SyncCreateOperationState.InFlight }, stored.UpdatedAtUtcTicks));

            await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [], [possiblySent.Id]);

            var tombstone = await repository.FindEventByIdAsync(possiblySent.Id);
            Assert.NotNull(tombstone);
            Assert.True(tombstone!.IsDeleted);
            Assert.True(tombstone.IsDirty);
            Assert.Equal(SyncCreateOperationState.InFlight,
                Assert.Single(await repository.LoadSyncCreateOperationsAsync(possiblySent.Id)).State);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task TryUpdateSyncCreateOperationAsync_DoesNotResetAnOutcomeUnknownCreateToReady()
    {
        var (directory, _, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var pending = CreateOperation("event-outcome", Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(CreateEvent("event-outcome"), pending);
            var loaded = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-outcome"));
            var ready = loaded with
            {
                AccountBindingId = "account-binding",
                CalendarId = "calendar-id",
                RemoteEventId = loaded.OperationId,
                State = SyncCreateOperationState.Ready
            };
            Assert.True(await repository.TryUpdateSyncCreateOperationAsync(ready, loaded.UpdatedAtUtcTicks));
            loaded = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-outcome"));
            var inFlight = loaded with { State = SyncCreateOperationState.InFlight };
            Assert.True(await repository.TryUpdateSyncCreateOperationAsync(inFlight, loaded.UpdatedAtUtcTicks));
            loaded = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-outcome"));
            var unknown = loaded with { State = SyncCreateOperationState.OutcomeUnknown };
            Assert.True(await repository.TryUpdateSyncCreateOperationAsync(unknown, loaded.UpdatedAtUtcTicks));
            loaded = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-outcome"));
            var held = loaded with { State = SyncCreateOperationState.Held, Diagnostic = "outcome unknown" };
            Assert.True(await repository.TryUpdateSyncCreateOperationAsync(held, loaded.UpdatedAtUtcTicks));
            loaded = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-outcome"));

            Assert.False(await repository.TryUpdateSyncCreateOperationAsync(
                loaded with { State = SyncCreateOperationState.Ready, PayloadJson = "changed" },
                loaded.UpdatedAtUtcTicks));

            var durable = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-outcome"));
            Assert.Equal(SyncCreateOperationState.Held, durable.State);
            Assert.Equal(loaded.PayloadJson, durable.PayloadJson);
            Assert.Equal(loaded.OperationId, durable.RemoteEventId);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task CreateOperation_IsDurableAndBindingUsesCompareAndSwap()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var operation = CreateOperation("event-bind", Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(CreateEvent("event-bind"), operation);
            var loaded = Assert.Single(await repository.LoadSyncCreateOperationsAsync("event-bind"));
            Assert.Null(loaded.AccountBindingId);
            Assert.Null(loaded.CalendarId);
            Assert.Equal(SyncCreateOperationState.PendingBinding, loaded.State);

            var bound = loaded with
            {
                AccountBindingId = "synthetic-account-binding",
                CalendarId = "calendar@example.test",
                RemoteEventId = loaded.OperationId,
                State = SyncCreateOperationState.Ready
            };
            Assert.True(await repository.TryPrepareSyncCreateOperationAsync(bound, loaded.UpdatedAtUtcTicks, loaded.LocalRevisionUtcTicks));
            Assert.False(await repository.TryUpdateSyncCreateOperationAsync(bound with { Diagnostic = "stale" }, loaded.UpdatedAtUtcTicks));

            var reopened = new CalendarRepository(databasePath);
            await reopened.InitializeAsync();
            var durable = Assert.Single(await reopened.LoadSyncCreateOperationsAsync("event-bind"));
            Assert.Equal("synthetic-account-binding", durable.AccountBindingId);
            Assert.Equal("calendar@example.test", durable.CalendarId);
            Assert.Equal(SyncCreateOperationState.Ready, durable.State);
            Assert.False(await reopened.TryUpdateSyncCreateOperationAsync(
                durable with { AccountBindingId = "different-account", State = SyncCreateOperationState.Ready }, durable.UpdatedAtUtcTicks));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task TryPrepareSyncCreateOperationAsync_DoesNotClaimAnEventDeletedAfterPlanning()
    {
        var (directory, _, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var local = CreateEvent("delete-before-claim");
            var pending = CreateOperation(local.Id, Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(local, pending);
            var stored = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
            var deleted = (await repository.FindEventByIdAsync(local.Id))!;
            deleted.IsDeleted = true;
            await repository.SaveEventAsync(deleted);
            var current = (await repository.FindEventByIdAsync(local.Id))!;

            var prepared = stored with
            {
                AccountBindingId = "binding", CalendarId = "calendar", RemoteEventId = stored.OperationId,
                LocalRevisionUtcTicks = current.UpdatedAt.UtcTicks, State = SyncCreateOperationState.Ready
            };

            Assert.False(await repository.TryPrepareSyncCreateOperationAsync(prepared, stored.UpdatedAtUtcTicks, stored.LocalRevisionUtcTicks));
            Assert.Equal(SyncCreateOperationState.PendingBinding,
                Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id)).State);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task DeleteCancellationAndHttpClaim_AreMutuallyExclusiveAcrossRepositoryInstances()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var local = CreateEvent("claim-delete-race");
            var pending = CreateOperation(local.Id, Guid.NewGuid().ToString("N"));
            await repository.SaveNewEventWithCreateOperationAsync(local, pending);
            var stored = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
            var ready = stored with
            {
                AccountBindingId = "binding", CalendarId = "calendar", RemoteEventId = stored.OperationId,
                State = SyncCreateOperationState.Ready
            };
            Assert.True(await repository.TryPrepareSyncCreateOperationAsync(ready, stored.UpdatedAtUtcTicks, stored.LocalRevisionUtcTicks));
            var tombstone = (await repository.FindEventByIdAsync(local.Id))!;
            tombstone.IsDeleted = true;
            await repository.SaveEventAsync(tombstone);
            var readyOperation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
            var secondConnection = new CalendarRepository(databasePath);
            await secondConnection.InitializeAsync();

            var cancel = repository.CancelUnsentDeletedSyncCreateOperationAsync(
                readyOperation, readyOperation.UpdatedAtUtcTicks, tombstone.UpdatedAt.UtcTicks);
            var claim = secondConnection.TryUpdateSyncCreateOperationAsync(
                readyOperation with { State = SyncCreateOperationState.InFlight }, readyOperation.UpdatedAtUtcTicks);
            var outcomes = await Task.WhenAll(cancel, claim);

            Assert.NotEqual(outcomes[0], outcomes[1]);
            var finalOperation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
            var finalEvent = (await repository.FindEventByIdAsync(local.Id))!;
            if (outcomes[0])
            {
                Assert.Equal(SyncCreateOperationState.Held, finalOperation.State);
                Assert.False(finalEvent.IsDirty);
            }
            else
            {
                Assert.Equal(SyncCreateOperationState.InFlight, finalOperation.State);
                Assert.True(finalEvent.IsDirty);
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task AtomicWriter_SavesExplicitNewEventAndCreateIntentTogether()
    {
        var (directory, _, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var local = CreateEvent("atomic-batch-create");
            var operation = CreateOperation(local.Id, Guid.NewGuid().ToString("N"));

            await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [local], createOperations: [operation]);

            var stored = await repository.FindEventByIdAsync(local.Id);
            Assert.NotNull(stored);
            var storedOperation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(local.Id));
            Assert.True(stored.IsDirty);
            Assert.Equal(local.UpdatedAt.UtcTicks, storedOperation.LocalRevisionUtcTicks);
            Assert.Equal(local.CalendarId, storedOperation.LocalCalendarId);
            Assert.Equal(SyncCreateOperationState.PendingBinding, storedOperation.State);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public async Task Snapshot_IsDurableAndNamespacedByAccountCalendarAndRemoteId()
    {
        var (directory, databasePath, repository) = CreateRepository();
        try
        {
            await repository.InitializeAsync();
            var snapshot = new SyncEventSnapshot("local-1", "synthetic-account", "calendar-1", "remote-1",
                "etag-1", 1, "{\"title\":\"synthetic\"}", DateTimeOffset.UtcNow.UtcTicks);
            await repository.SaveSyncEventSnapshotAsync(snapshot);

            var reopened = new CalendarRepository(databasePath);
            await reopened.InitializeAsync();
            Assert.Equal(snapshot, await reopened.FindSyncEventSnapshotAsync("local-1", "synthetic-account", "calendar-1", "remote-1"));
            Assert.Null(await reopened.FindSyncEventSnapshotAsync("local-1", "another-account", "calendar-1", "remote-1"));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static CalendarEvent CreateEvent(string id) => new()
    {
        Id = id,
        CalendarId = "primary",
        Title = "Synthetic event",
        Start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        IsDirty = true
    };

    private static SyncCreateOperation CreateOperation(string eventId, string marker)
    {
        var ticks = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        return new SyncCreateOperation(Guid.NewGuid().ToString("N"), marker, null, null, eventId, 0, null,
            SyncCreateOperationState.PendingBinding, "{\"title\":\"synthetic event\"}", null, ticks, ticks);
    }

    private static (string Directory, string DatabasePath, CalendarRepository Repository) CreateRepository()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"sync-persistence-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        return (directory, databasePath, new CalendarRepository(databasePath));
    }

    private static SqliteConnection OpenConnection(string databasePath)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString());
        connection.Open();
        return connection;
    }

    private static void DeleteDirectory(string directory)
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }
}
