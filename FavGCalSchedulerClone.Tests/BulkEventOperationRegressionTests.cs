using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class BulkEventOperationRegressionTests : IAsyncLifetime
{
    [Fact]
    public async Task Undo_WhenCurrentEventChangesBeforeSave_PreservesConcurrentEdit()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        var start = new DateTimeOffset(DateTime.Today.AddHours(9));
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "undo-race", CalendarId = "primary", Title = "Original", ColorId = "1",
            Start = start, End = start.AddHours(1)
        });
        await viewModel.BulkUpdateEventsDetailedAsync(["undo-race"], new BulkEventUpdateRequest(ColorId: "2"));
        viewModel.BeforeUndoAtomicSaveForTest = async () =>
        {
            var concurrent = (await repository.FindEventByIdAsync("undo-race"))!;
            concurrent.Title = "Concurrent edit";
            await repository.SaveEventAsync(concurrent);
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.UndoLastChangeAsync());
        Assert.Equal("Concurrent edit", (await repository.FindEventByIdAsync("undo-race"))!.Title);
        Assert.True(viewModel.CanUndoLastChange);
        viewModel.BeforeUndoAtomicSaveForTest = null;
    }

    [Fact]
    public async Task Undo_WhenMissingEventIdIsReusedBeforeSave_PreservesNewEvent()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        var start = new DateTimeOffset(DateTime.Today.AddHours(9));
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "undo-reused-id", CalendarId = "primary", Title = "Original", ColorId = "1",
            Start = start, End = start.AddHours(1)
        });
        await viewModel.BulkUpdateEventsDetailedAsync(["undo-reused-id"], new BulkEventUpdateRequest(ColorId: "2"));
        await using (var connection = repository.OpenConnection())
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "DELETE FROM events WHERE id = $id";
            command.Parameters.AddWithValue("$id", "undo-reused-id");
            Assert.Equal(1, await command.ExecuteNonQueryAsync());
        }
        viewModel.BeforeUndoAtomicSaveForTest = async () => await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "undo-reused-id", CalendarId = "primary", Title = "New unrelated event",
            Start = start.AddDays(2), End = start.AddDays(2).AddHours(1)
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.UndoLastChangeAsync());
        Assert.Equal("New unrelated event", (await repository.FindEventByIdAsync("undo-reused-id"))!.Title);
        Assert.True(viewModel.CanUndoLastChange);
        viewModel.BeforeUndoAtomicSaveForTest = null;
    }
    [Fact]
    public async Task BulkUpdate_RecurrenceSearchPreservesDirtySnapshotAndRejectsLaterChanges()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        var start = new DateTimeOffset(DateTime.Today.AddHours(9));
        var normal = new CalendarEvent { Id = "dirty-normal", CalendarId = "primary", Title = "Before", Start = start, End = start.AddHours(1) };
        await repository.UpsertSyncedEventAsync(normal);
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "search-parent", CalendarId = "primary", Title = "Series", Start = start, End = start.AddHours(1),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]"
        });
        normal.Title = "Edited";
        await repository.SaveEventAsync(normal);
        var filter = new EventListFilter("", EventKindFilter.All, EventSearchRange.Year, DateTime.Today);
        var page = await viewModel.SearchEventsPageAsync(filter, 0);
        var selected = Assert.Single(page.Events, item => item.Id == normal.Id);
        Assert.False(string.IsNullOrEmpty(selected.DirtyFields));
        var result = await viewModel.BulkUpdateEventsDetailedAsync([normal.Id], new BulkEventUpdateRequest(ColorId: "2"), [selected]);
        Assert.Equal(1, result.AffectedCount);
        var secondPage = await viewModel.SearchEventsPageAsync(filter, 0);
        var stale = Assert.Single(secondPage.Events, item => item.Id == normal.Id);
        var changed = (await repository.FindMasterByIdAsync(normal.Id))!;
        changed.Title = "Changed by another operation";
        await repository.SaveEventAsync(changed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.BulkUpdateEventsDetailedAsync(
            [normal.Id], new BulkEventUpdateRequest(ColorId: "3"), [stale]));
        Assert.Equal("2", (await repository.FindMasterByIdAsync(normal.Id))!.ColorId);
    }
    [Fact]
    public async Task BulkUpdate_RecurrenceExceptionMovingCalendars_IsSkipped()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        var start = new DateTimeOffset(DateTime.Today.AddHours(9));
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "exception", CalendarId = "primary", GoogleEventId = "remote-exception",
            IsRecurrenceException = true, RecurringParentId = "parent", OriginalStart = start,
            Start = start, End = start.AddHours(1), Title = "Exception"
        });
        var result = await viewModel.BulkUpdateEventsDetailedAsync(["exception"],
            new BulkEventUpdateRequest(CalendarId: "destination"));
        Assert.Equal(0, result.AffectedCount);
        Assert.Equal(1, result.UnsupportedRecurrenceCount);
        Assert.Equal("primary", (await repository.FindMasterByIdAsync("exception"))!.CalendarId);
    }

    [Fact]
    public async Task BulkUpdate_RecurrenceExceptionInSameCalendar_CanChangeColor()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        var start = new DateTimeOffset(DateTime.Today.AddHours(9));
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "exception-same", CalendarId = "primary", GoogleEventId = "remote-same",
            IsRecurrenceException = true, RecurringParentId = "parent", OriginalStart = start,
            Start = start, End = start.AddHours(1), Title = "Exception", ColorId = "1"
        });
        var result = await viewModel.BulkUpdateEventsDetailedAsync(["exception-same"],
            new BulkEventUpdateRequest(CalendarId: "primary", ColorId: "2"));
        Assert.Equal(1, result.AffectedCount);
        Assert.Equal(0, result.UnsupportedRecurrenceCount);
        Assert.Equal("2", (await repository.FindMasterByIdAsync("exception-same"))!.ColorId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BulkUpdate_MixedEvents_SkipsExceptionMovingCalendars(bool synced)
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        var start = new DateTimeOffset(DateTime.Today.AddHours(9));
        var exception = new CalendarEvent
        {
            Id = "mixed-exception", CalendarId = "primary", GoogleEventId = synced ? "remote-mixed" : null,
            IsRecurrenceException = true, RecurringParentId = "parent", OriginalStart = start,
            Start = start, End = start.AddHours(1), Title = "Exception", ColorId = "1"
        };
        var normal = new CalendarEvent { Id = "mixed-normal", CalendarId = "primary", Start = start, End = start.AddHours(1), Title = "Normal" };
        await repository.UpsertSyncedEventAsync(exception);
        await repository.UpsertSyncedEventAsync(normal);
        var result = await viewModel.BulkUpdateEventsDetailedAsync(["mixed-exception", "mixed-normal"],
            new BulkEventUpdateRequest(CalendarId: "destination", ColorId: "2"));
        Assert.Equal(1, result.AffectedCount);
        Assert.Equal(1, result.UnsupportedRecurrenceCount);
        var retained = await repository.FindMasterByIdAsync("mixed-exception");
        Assert.Equal("primary", retained!.CalendarId);
        Assert.Equal("1", retained.ColorId);
        Assert.Equal("destination", (await repository.FindMasterByIdAsync("mixed-normal"))!.CalendarId);
    }

    private readonly List<string> _databasePaths = [];
    private readonly List<MainViewModel> _viewModels = [];

    public Task InitializeAsync() => Task.CompletedTask;

    [Fact]
    public async Task BulkUpdateEventsAsync_NoOpDoesNotDirtyOrCountEvent()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "no-op",
            CalendarId = "primary",
            GoogleEventId = "google-no-op",
            Title = "Already yellow",
            ColorId = "5",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10))
        });

        var affected = await viewModel.BulkUpdateEventsAsync(
            ["no-op"],
            new BulkEventUpdateRequest(ColorId: "5", UpdateColor: true));

        Assert.Equal(0, affected);
        var stored = await repository.FindMasterByIdAsync("no-op");
        Assert.NotNull(stored);
        Assert.Equal("5", stored!.ColorId);
        Assert.False(stored.IsDirty);
        Assert.Null(stored.DirtyFields);
    }

    [Fact]
    public async Task BulkUpdateEventsAsync_ReminderChangeSkipsTodoAndLeavesItClean()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "todo-reminder",
            CalendarId = "primary",
            GoogleEventId = "google-todo-reminder",
            Title = "Todo",
            Description = "#todoA0%",
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });

        var affected = await viewModel.BulkUpdateEventsAsync(
            ["todo-reminder"],
            new BulkEventUpdateRequest(
                ReminderMinutesBeforeStart: 15,
                AppReminderEnabled: true,
                GoogleEmailReminderEnabled: true));

        Assert.Equal(0, affected);
        var stored = await repository.FindMasterByIdAsync("todo-reminder");
        Assert.NotNull(stored);
        Assert.True(stored!.IsTodoLike);
        Assert.Null(stored.ReminderMinutesBeforeStart);
        Assert.Empty(stored.AppReminderMinutesBeforeStart);
        Assert.Empty(stored.GoogleEmailReminderMinutesBeforeStart);
        Assert.False(stored.IsAppReminderEnabled);
        Assert.False(stored.IsGoogleEmailReminderEnabled);
        Assert.False(stored.IsDirty);
        Assert.Null(stored.DirtyFields);
    }

    [Fact]
    public async Task BulkUpdateEventsAsync_MixedScheduleAndTodoReturnsChangedScheduleCount()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "schedule-reminder",
            CalendarId = "primary",
            GoogleEventId = "google-schedule-reminder",
            Title = "Schedule",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10))
        });
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "todo-reminder-mixed",
            CalendarId = "primary",
            GoogleEventId = "google-todo-reminder-mixed",
            Title = "Todo mixed",
            Description = "#todoB0%",
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });

        var affected = await viewModel.BulkUpdateEventsAsync(
            ["schedule-reminder", "todo-reminder-mixed"],
            new BulkEventUpdateRequest(
                ReminderMinutesBeforeStart: 30,
                AppReminderEnabled: true,
                GoogleEmailReminderEnabled: false));

        Assert.Equal(1, affected);
        var schedule = await repository.FindMasterByIdAsync("schedule-reminder");
        var todo = await repository.FindMasterByIdAsync("todo-reminder-mixed");
        Assert.NotNull(schedule);
        Assert.NotNull(todo);
        Assert.Equal(30, schedule!.ReminderMinutesBeforeStart);
        Assert.True(schedule.IsDirty);
        Assert.Null(todo!.ReminderMinutesBeforeStart);
        Assert.False(todo.IsDirty);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task BulkUpdateEventsDetailedAsync_ReportsGeneratedOccurrenceAndMissingTarget()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "series",
            CalendarId = "primary",
            GoogleEventId = "google-series",
            Title = "Recurring master",
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]",
            Start = new DateTimeOffset(DateTime.Today.AddHours(8)),
            End = new DateTimeOffset(DateTime.Today.AddHours(9))
        });
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "normal-target",
            CalendarId = "primary",
            GoogleEventId = "google-normal-target",
            Title = "Normal",
            Start = new DateTimeOffset(DateTime.Today.AddHours(10)),
            End = new DateTimeOffset(DateTime.Today.AddHours(11))
        });
        var occurrenceId = $"series@{new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(8)).UtcTicks}";

        var result = await viewModel.BulkUpdateEventsDetailedAsync(
            ["normal-target", occurrenceId, "missing-target"],
            new BulkEventUpdateRequest(ColorId: "6", UpdateColor: true));

        Assert.Equal(3, result.SelectedCount);
        Assert.Equal(1, result.AffectedCount);
        Assert.Equal(1, result.UnsupportedRecurrenceCount);
        Assert.Equal(1, result.MissingCount);
        Assert.Equal(0, result.TodoReminderSkippedCount);
        var normal = await repository.FindMasterByIdAsync("normal-target");
        var master = await repository.FindMasterByIdAsync("series");
        Assert.Equal("6", normal!.ColorId);
        Assert.True(normal.IsDirty);
        Assert.Null(master!.ColorId);
        Assert.False(master.IsDirty);
    }

    [Fact]
    public async Task BulkUpdateEventsDetailedAsync_RecurringMasterIsUnsupportedAndRemainsClean()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "direct-series-update",
            CalendarId = "primary",
            GoogleEventId = "google-direct-series-update",
            Title = "Recurring master",
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]",
            Start = new DateTimeOffset(DateTime.Today.AddHours(8)),
            End = new DateTimeOffset(DateTime.Today.AddHours(9))
        });

        var result = await viewModel.BulkUpdateEventsDetailedAsync(
            ["direct-series-update"],
            new BulkEventUpdateRequest(ColorId: "7", UpdateColor: true));

        Assert.Equal(1, result.SelectedCount);
        Assert.Equal(0, result.AffectedCount);
        Assert.Equal(1, result.UnsupportedRecurrenceCount);
        var master = await repository.FindMasterByIdAsync("direct-series-update");
        Assert.NotNull(master);
        Assert.Null(master!.ColorId);
        Assert.False(master.IsDirty);
    }

    [Fact]
    public async Task BulkUpdateEventsDetailedAsync_ReportsTodoReminderSkipped()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "schedule-detailed",
            CalendarId = "primary",
            GoogleEventId = "google-schedule-detailed",
            Title = "Schedule",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10))
        });
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "todo-detailed",
            CalendarId = "primary",
            GoogleEventId = "google-todo-detailed",
            Title = "Todo detailed",
            Description = "#todoC0%",
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });

        var result = await viewModel.BulkUpdateEventsDetailedAsync(
            ["schedule-detailed", "todo-detailed"],
            new BulkEventUpdateRequest(
                ReminderMinutesBeforeStart: 20,
                AppReminderEnabled: true,
                GoogleEmailReminderEnabled: false));

        Assert.Equal(2, result.SelectedCount);
        Assert.Equal(1, result.AffectedCount);
        Assert.Equal(1, result.TodoReminderSkippedCount);
        Assert.Equal(0, result.UnsupportedRecurrenceCount);
        Assert.Equal(0, result.MissingCount);
    }

    [Fact]
    public async Task BulkDeleteEventsAsync_ReturnsAffectedCount()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "delete-count",
            CalendarId = "primary",
            GoogleEventId = "google-delete-count",
            Title = "Delete count",
            Start = new DateTimeOffset(DateTime.Today.AddHours(14)),
            End = new DateTimeOffset(DateTime.Today.AddHours(15))
        });

        var affected = await viewModel.BulkDeleteEventsAsync(["delete-count"]);

        Assert.Equal(1, affected);
        var stored = await repository.FindMasterByIdAsync("delete-count");
        Assert.NotNull(stored);
        Assert.True(stored!.IsDeleted);
        Assert.True(stored.IsDirty);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task BulkDeleteEventsDetailedAsync_ReportsGeneratedOccurrenceAndMissingTarget()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "delete-series",
            CalendarId = "primary",
            GoogleEventId = "google-delete-series",
            Title = "Recurring master",
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]",
            Start = new DateTimeOffset(DateTime.Today.AddHours(8)),
            End = new DateTimeOffset(DateTime.Today.AddHours(9))
        });
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "delete-normal",
            CalendarId = "primary",
            GoogleEventId = "google-delete-normal",
            Title = "Delete normal",
            Start = new DateTimeOffset(DateTime.Today.AddHours(12)),
            End = new DateTimeOffset(DateTime.Today.AddHours(13))
        });
        var occurrenceId = $"delete-series@{new DateTimeOffset(DateTime.Today.AddDays(1).AddHours(8)).UtcTicks}";

        var result = await viewModel.BulkDeleteEventsDetailedAsync(
            ["delete-normal", occurrenceId, "delete-missing"]);

        Assert.Equal(3, result.SelectedCount);
        Assert.Equal(1, result.AffectedCount);
        Assert.Equal(1, result.UnsupportedRecurrenceCount);
        Assert.Equal(1, result.MissingCount);
        var normal = await repository.FindMasterByIdAsync("delete-normal");
        var master = await repository.FindMasterByIdAsync("delete-series");
        Assert.True(normal!.IsDeleted);
        Assert.True(normal.IsDirty);
        Assert.False(master!.IsDeleted);
        Assert.False(master.IsDirty);
    }

    [Fact]
    public async Task BulkDeleteEventsDetailedAsync_RecurringMasterIsUnsupportedAndRemainsClean()
    {
        var (viewModel, repository) = await CreateViewModelAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "direct-series-delete",
            CalendarId = "primary",
            GoogleEventId = "google-direct-series-delete",
            Title = "Recurring master",
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]",
            Start = new DateTimeOffset(DateTime.Today.AddHours(8)),
            End = new DateTimeOffset(DateTime.Today.AddHours(9))
        });

        var result = await viewModel.BulkDeleteEventsDetailedAsync(["direct-series-delete"]);

        Assert.Equal(1, result.SelectedCount);
        Assert.Equal(0, result.AffectedCount);
        Assert.Equal(1, result.UnsupportedRecurrenceCount);
        var master = await repository.FindMasterByIdAsync("direct-series-delete");
        Assert.NotNull(master);
        Assert.False(master!.IsDeleted);
        Assert.False(master.IsDirty);
    }

    private async Task<(MainViewModel ViewModel, CalendarRepository Repository)> CreateViewModelAsync()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.db");
        _databasePaths.Add(dbPath);
        var repository = new CalendarRepository(dbPath);
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository));
        _viewModels.Add(viewModel);
        await viewModel.InitializeAsync();
        return (viewModel, repository);
    }

    public async Task DisposeAsync()
    {
        foreach (var viewModel in _viewModels)
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
        SqliteConnection.ClearAllPools();
        foreach (var databasePath in _databasePaths)
        {
            foreach (var path in new[] { databasePath, $"{databasePath}-wal", $"{databasePath}-shm" })
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        }
    }
}
