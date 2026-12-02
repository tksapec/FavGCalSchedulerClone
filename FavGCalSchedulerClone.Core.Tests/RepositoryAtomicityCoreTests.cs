using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class RepositoryAtomicityCoreTests
{
    [Fact]
    public async Task BulkAtomicWriter_AcceptsUnchangedTodoRecurrenceSelectionSnapshot()
    {
        var (directory, repository) = await CreateRepositoryAsync("bulk-cas-series");
        try
        {
            var originalStart = new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.FromHours(9));
            var original = new CalendarEvent
            {
                Id = "bulk-cas-series-event",
                CalendarId = "primary",
                GoogleEventId = "google-bulk-cas-series-event",
                RecurringEventId = "google-series",
                RecurringParentId = "local-series",
                OriginalStart = originalStart,
                IsRecurrenceException = true,
                IsTodoLike = true,
                Title = "Series todo",
                Description = "#todoA20%",
                Start = originalStart,
                End = originalStart.AddHours(1),
                IsDirty = false
            };
            await repository.UpsertSyncedEventAsync(original);
            var expected = await repository.FindEventByIdAsync(original.Id);
            Assert.NotNull(expected);
            Assert.True(expected!.IsTodoLike);
            Assert.True(expected.IsRecurrenceException);
            Assert.Equal("google-series", expected.RecurringEventId);
            Assert.Equal("local-series", expected.RecurringParentId);
            Assert.Equal(originalStart, expected.OriginalStart);

            var mutation = System.Text.Json.JsonSerializer.Deserialize<CalendarEvent>(
                System.Text.Json.JsonSerializer.Serialize(expected))!;
            mutation.ColorId = "4";
            mutation.IsDirty = true;
            await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [mutation], expectedEvents: [expected]);

            var stored = (await repository.FindEventByIdAsync(original.Id))!;
            Assert.Equal("4", stored.ColorId);
            Assert.True(stored.IsTodoLike);
            Assert.True(stored.IsRecurrenceException);
            Assert.Equal("google-series", stored.RecurringEventId);
            Assert.Equal("local-series", stored.RecurringParentId);
            Assert.Equal(originalStart, stored.OriginalStart);
        }
        finally
        {
            await DeleteRepositoryDirectoryAsync(directory);
        }
    }

    [Fact]
    public async Task BulkAtomicWriter_RejectsSelectionChangedAfterConfirmationWithoutOverwritingIt()
    {
        var (directory, repository) = await CreateRepositoryAsync("bulk-cas");
        try
        {
            var original = new CalendarEvent
            {
                Id = "bulk-cas-event",
                CalendarId = "primary",
                GoogleEventId = "google-bulk-cas-event",
                Title = "Before confirmation",
                Start = new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.FromHours(9)),
                End = new DateTimeOffset(2026, 11, 4, 10, 0, 0, TimeSpan.FromHours(9)),
                IsDirty = false
            };
            await repository.UpsertSyncedEventAsync(original);
            var expected = System.Text.Json.JsonSerializer.Deserialize<CalendarEvent>(
                System.Text.Json.JsonSerializer.Serialize((await repository.FindEventByIdAsync(original.Id))!))!;

            var concurrentEdit = (await repository.FindEventByIdAsync(original.Id))!;
            concurrentEdit.Title = "Concurrent remote edit";
            concurrentEdit.ColorId = "3";
            concurrentEdit.UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(2);
            concurrentEdit.IsDirty = true;
            await repository.SaveEventAsync(concurrentEdit);

            var staleMutation = System.Text.Json.JsonSerializer.Deserialize<CalendarEvent>(
                System.Text.Json.JsonSerializer.Serialize(expected))!;
            staleMutation.ColorId = "5";
            staleMutation.IsDirty = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => CalendarRepositoryAtomicWriter.SaveEventsAsync(
                repository, [staleMutation], expectedEvents: [expected]));

            var stored = (await repository.FindEventByIdAsync(original.Id))!;
            Assert.Equal("Concurrent remote edit", stored.Title);
            Assert.Equal("3", stored.ColorId);
            Assert.True(stored.IsDirty);
        }
        finally
        {
            await DeleteRepositoryDirectoryAsync(directory);
        }
    }

    [Fact]
    public async Task TryUpsertSyncedEventAsync_RejectsAStaleSnapshotAfterLocalEdit()
    {
        var (directory, repository) = await CreateRepositoryAsync("cas");
        try
        {
            var start = new DateTimeOffset(2026, 11, 4, 9, 0, 0, TimeSpan.FromHours(9));
            var original = new CalendarEvent
            {
                Id = "cas-event",
                CalendarId = "primary",
                GoogleEventId = "google-cas-event",
                Title = "Original",
                Start = start,
                End = start.AddHours(1),
                IsDirty = false
            };
            await repository.UpsertSyncedEventAsync(original);
            var plannedSnapshot = await repository.FindEventByIdAsync(original.Id);
            Assert.NotNull(plannedSnapshot);

            var edited = await repository.FindEventByIdAsync(original.Id);
            Assert.NotNull(edited);
            edited!.Title = "Local edit after snapshot";
            edited.IsDirty = true;
            await repository.SaveEventAsync(edited);

            var remote = new CalendarEvent
            {
                CalendarId = "primary",
                GoogleEventId = "google-cas-event",
                Title = "Remote snapshot",
                Start = start,
                End = start.AddHours(1),
                IsDirty = false
            };
            var applied = await repository.TryUpsertSyncedEventAsync(remote, plannedSnapshot);

            Assert.False(applied);
            var stored = await repository.FindEventByIdAsync(original.Id);
            Assert.NotNull(stored);
            Assert.Equal("Local edit after snapshot", stored!.Title);
            Assert.True(stored.IsDirty);
        }
        finally
        {
            await DeleteRepositoryDirectoryAsync(directory);
        }
    }

    [Fact]
    public async Task SaveTagsAsync_RollsBackBatchWhenOneInsertFails()
    {
        var (directory, repository) = await CreateRepositoryAsync("tag-atomic");
        try
        {
            await repository.SaveTagAsync(new CalendarTag { Name = "atomic-one", Color = "#111111", Priority = 1 });
            await repository.SaveTagAsync(new CalendarTag { Name = "atomic-two", Color = "#222222", Priority = 2 });
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = repository.DatabasePath }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER fail_second_tag_write
                    BEFORE INSERT ON tags
                    WHEN NEW.name = 'atomic-two'
                    BEGIN
                        SELECT RAISE(ABORT, 'synthetic second tag failure');
                    END;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            await Assert.ThrowsAsync<SqliteException>(() => CalendarTagAtomicWriter.SaveTagsAsync(repository,
            [
                new CalendarTag { Name = "atomic-one", Color = "#AAAAAA", Priority = 1 },
                new CalendarTag { Name = "atomic-two", Color = "#BBBBBB", Priority = 2 }
            ]));

            var tags = await repository.LoadTagsAsync();
            Assert.Equal("#111111", Assert.Single(tags, tag => tag.Name == "atomic-one").Color);
            Assert.Equal("#222222", Assert.Single(tags, tag => tag.Name == "atomic-two").Color);
        }
        finally
        {
            await DeleteRepositoryDirectoryAsync(directory);
        }
    }

    private static async Task<(string Directory, CalendarRepository Repository)> CreateRepositoryAsync(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"repository-{prefix}-{Guid.NewGuid():N}");
        var repository = new CalendarRepository(Path.Combine(directory, "calendar.db"));
        await repository.InitializeAsync();
        return (directory, repository);
    }

    private static Task DeleteRepositoryDirectoryAsync(string directory)
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    }
}
