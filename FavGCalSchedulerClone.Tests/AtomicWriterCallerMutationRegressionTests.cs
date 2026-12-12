using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class AtomicWriterCallerMutationRegressionTests
{
    [Fact]
    public async Task SaveEventsAsync_RejectsChangedLastSyncTime()
    {
        using var directory = new TestTempDirectory("atomic-last-sync");
        var repository = new CalendarRepository(Path.Combine(directory.RootPath, "calendar.db"));
        await repository.InitializeAsync();
        var item = CreateEvent("event", DateTimeOffset.UtcNow);
        item.GoogleEventId = "remote";
        await repository.UpsertSyncedEventAsync(item);
        var expected = (await repository.FindEventByIdAsync(item.Id))!;
        var write = CreateEvent(expected.Id, expected.UpdatedAt);
        write.GoogleEventId = expected.GoogleEventId;
        write.LastSyncedGoogleEtag = expected.LastSyncedGoogleEtag;
        write.LastSyncedAt = expected.LastSyncedAt;
        write.IsDirty = expected.IsDirty;
        write.DirtyFields = expected.DirtyFields;
        write.IsTodoLike = expected.IsTodoLike;
        write.Title = "Changed";
        await using (var connection = repository.OpenConnection())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE events SET last_synced_at = NULL WHERE id = $id";
            command.Parameters.AddWithValue("$id", item.Id);
            await command.ExecuteNonQueryAsync();
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            repository, [write], expectedEvents: [expected]));
        Assert.Equal(item.Title, (await repository.FindEventByIdAsync(item.Id))!.Title);
    }

    [Fact]
    public async Task SaveEventsAsync_RejectsUnexpectedExistingExpectedMissingId()
    {
        using var directory = new TestTempDirectory("atomic-expected-missing");
        var repository = new CalendarRepository(Path.Combine(directory.RootPath, "calendar.db"));
        await repository.InitializeAsync();
        var existing = CreateEvent("unexpected-id", DateTimeOffset.UtcNow);
        await repository.SaveEventAsync(existing);
        var attempted = CreateEvent("new-id", DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            repository, [attempted], expectedMissingIds: [existing.Id, attempted.Id]));

        Assert.Null(await repository.FindEventByIdAsync(attempted.Id));
        Assert.NotNull(await repository.FindEventByIdAsync(existing.Id));
    }

    [Fact]
    public async Task SaveEventsAsync_RejectsChangedDeletedRemoteEventSet()
    {
        using var directory = new TestTempDirectory("atomic-deleted-set");
        var repository = new CalendarRepository(Path.Combine(directory.RootPath, "calendar.db"));
        await repository.InitializeAsync();
        var start = new DateTimeOffset(2026, 8, 28, 9, 0, 0, TimeSpan.Zero);
        var unexpected = CreateEvent("late-tombstone", start);
        unexpected.CalendarId = "primary";
        unexpected.GoogleEventId = "remote";
        unexpected.IsDeleted = true;
        await repository.SaveEventAsync(unexpected);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
            repository,
            [CreateEvent("undo-write", start)],
            expectedDeletedRemoteEventSets:
            [
                new CalendarRepositoryAtomicWriter.ExpectedDeletedRemoteEventSet(
                    "primary", "remote", "restored-event", start.AddDays(-1).UtcTicks,
                    start.AddDays(1).UtcTicks, [])
            ]));

        Assert.Null(await repository.FindEventByIdAsync("undo-write"));
        Assert.NotNull(await repository.FindEventByIdAsync(unexpected.Id));
    }
    [Fact]
    public async Task SaveEventsAsync_WhenTransactionRollsBack_DoesNotMutateCallerOwnedEvents()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"atomic-writer-caller-{Guid.NewGuid():N}.db");
        try
        {
            var repository = new CalendarRepository(dbPath);
            await repository.InitializeAsync();
            await using (var connection = new SqliteConnection($"Data Source={dbPath}"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER fail_second_atomic_write
                    BEFORE INSERT ON events
                    WHEN NEW.id = 'second-event'
                    BEGIN
                        SELECT RAISE(ABORT, 'intentional atomic writer failure');
                    END;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var originalUpdatedAt = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var first = CreateEvent("first-event", originalUpdatedAt);
            var second = CreateEvent("second-event", originalUpdatedAt);

            await Assert.ThrowsAnyAsync<Exception>(() =>
                CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [first, second]));

            Assert.Equal(originalUpdatedAt, first.UpdatedAt);
            Assert.Equal(originalUpdatedAt, second.UpdatedAt);
            Assert.Null(first.DirtyFields);
            Assert.Null(second.DirtyFields);
            Assert.False(first.IsTodoLike);
            Assert.False(second.IsTodoLike);
            Assert.Empty(await repository.LoadEventsAsync(
                new DateTimeOffset(2026, 8, 28, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 8, 29, 0, 0, 0, TimeSpan.Zero),
                includeDeleted: true));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            DeleteIfExists(dbPath);
            DeleteIfExists(dbPath + "-wal");
            DeleteIfExists(dbPath + "-shm");
        }
    }

    private static CalendarEvent CreateEvent(string id, DateTimeOffset updatedAt)
    {
        return new CalendarEvent
        {
            Id = id,
            Title = id,
            Start = new DateTimeOffset(2026, 8, 28, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 8, 28, 10, 0, 0, TimeSpan.Zero),
            UpdatedAt = updatedAt,
            DirtyFields = null,
            IsTodoLike = false
        };
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
