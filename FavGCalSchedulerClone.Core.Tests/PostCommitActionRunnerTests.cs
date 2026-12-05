using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.Core.Services;
using FavGCalSchedulerClone.Tests;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class PostCommitActionRunnerTests
{
    [Fact]
    public async Task CaptureFailuresAsync_ContinuesPostCommitActionsAfterSidecarAndUiFailures()
    {
        using var directory = new TestTempDirectory("post-commit-import-side-effects");
        var repository = new CalendarRepository(Path.Combine(directory.RootPath, "calendar.db"));
        await repository.InitializeAsync();
        var calendarEvent = new CalendarEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            CalendarId = "primary",
            Title = "synthetic durable import",
            Start = new DateTimeOffset(2026, 5, 16, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 16, 10, 0, 0, TimeSpan.Zero)
        };
        await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [calendarEvent]);
        var order = new List<string>();

        var failures = await PostCommitActionRunner.CaptureFailuresAsync(
        [
            () => { order.Add("sidecar"); return Task.FromException(new IOException("sidecar sentinel")); },
            () => { order.Add("calendar-selection"); return Task.FromException(new InvalidOperationException("selection sentinel")); },
            () => { order.Add("persist"); return Task.CompletedTask; },
            () => { order.Add("reload"); return Task.CompletedTask; },
            () => { order.Add("refresh"); return Task.CompletedTask; }
        ]);

        Assert.Equal(["sidecar", "calendar-selection", "persist", "reload", "refresh"], order);
        Assert.Equal(5, failures.Count);
        Assert.IsType<IOException>(failures[0]);
        Assert.IsType<InvalidOperationException>(failures[1]);
        Assert.Null(failures[2]);
        Assert.Null(failures[3]);
        Assert.Null(failures[4]);
        Assert.Equal(calendarEvent.Id, Assert.Single(await repository.LoadEventsAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue)).Id);
    }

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
