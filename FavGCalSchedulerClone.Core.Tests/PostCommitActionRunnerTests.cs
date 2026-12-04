using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using FavGCalSchedulerClone.Tests;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class PostCommitActionRunnerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshFailureAfterAtomicImportSaveDoesNotUndoOrRepeatCommittedData(bool includeCreateIntent)
    {
        using var directory = new TestTempDirectory("post-commit-import");
        var repository = new CalendarRepository(Path.Combine(directory.RootPath, "calendar.db"));
        await repository.InitializeAsync();
        var calendarEvent = new CalendarEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            CalendarId = "primary",
            Title = "synthetic committed import",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeSpan.Zero),
            IsDirty = includeCreateIntent
        };
        SyncCreateOperation[] operations = includeCreateIntent
            ? [SyncCreateOperation.CreatePending(calendarEvent, System.Text.Json.JsonSerializer.Serialize(new Event { Summary = calendarEvent.Title }))]
            : [];
        await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [calendarEvent], createOperations: operations);

        var failure = await PostCommitActionRunner.CaptureFailureAsync(
            () => Task.FromException(new IOException("synthetic view refresh failure")));

        Assert.IsType<IOException>(failure);
        var stored = Assert.Single(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue));
        Assert.Equal(calendarEvent.Id, stored.Id);
        Assert.Equal(includeCreateIntent ? 1 : 0, (await repository.LoadSyncCreateOperationsAsync(calendarEvent.Id)).Count);
    }
}
