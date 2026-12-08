using FavGCalSchedulerClone.App.Models;
using Microsoft.Data.Sqlite;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;

namespace FavGCalSchedulerClone.Tests;

public sealed class MainViewModelTodoTests : IAsyncLifetime
{
    private readonly TestTempDirectory _tempFiles = new("renewal-main-todo");
    private readonly List<MainViewModel> _viewModels = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var viewModel in _viewModels)
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
        _tempFiles.Dispose();
    }

    private MainViewModel Track(MainViewModel viewModel)
    {
        _viewModels.Add(viewModel);
        return viewModel;
    }
    [Fact]
    public async Task SaveTodoAsync_SplitsIncompleteAndCompletedTodos()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        var dueDate = DateTime.Today;

        await viewModel.SaveTodoAsync(dueDate, "A", 56, "未処理ToDo", "本文");
        var firstIntent = Assert.Single(await repository.LoadSyncCreateOperationsAsync());
        await viewModel.SaveTodoAsync(dueDate, "B", 100, "処理済みToDo", "本文");

        Assert.Single(viewModel.TodoEvents);
        Assert.Single(viewModel.CompletedTodoEvents);
        Assert.Equal("A", viewModel.TodoEvents[0].TodoPriority);
        Assert.Equal(56, viewModel.TodoEvents[0].TodoProgress);
        Assert.True(viewModel.CompletedTodoEvents[0].IsTodoDone);
        Assert.Equal(2, (await repository.LoadSyncCreateOperationsAsync()).Count);
        Assert.Equal(firstIntent.LocalEventId, viewModel.TodoEvents[0].Id);
    }

    [Fact]
    public async Task MarkSelectedTodoDoneAsync_MovesTodoToCompletedCollection()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveTodoAsync(DateTime.Today, "A", 56, "確認", "本文 #todoB10% 詳細");

        viewModel.SelectedEvent = viewModel.TodoEvents.Single();
        await viewModel.MarkSelectedTodoDoneAsync();

        Assert.Empty(viewModel.TodoEvents);
        Assert.Single(viewModel.CompletedTodoEvents);
        Assert.Contains("#todoA100%", viewModel.CompletedTodoEvents[0].Description);
        Assert.DoesNotContain("#todoB10%", viewModel.CompletedTodoEvents[0].Description);
    }

    [Fact]
    public async Task SaveApplicationSettingsAsync_PersistsAndInitializesRuntimeProperties()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        await viewModel.SaveApplicationSettingsAsync(
            startupTabIndex: 3,
            confirmBeforeDelete: false,
            closeButtonExitsApplication: false,
            defaultNewEventIsAllDay: false);

        var reloadedRepository = new CalendarRepository(dbPath);
        var reloaded = Track(new MainViewModel(reloadedRepository, new GoogleCalendarSyncService(reloadedRepository)));
        await reloaded.InitializeAsync();

        Assert.Equal(3, reloaded.StartupTabIndex);
        Assert.Equal(3, reloaded.SelectedTabIndex);
        Assert.False(reloaded.ConfirmBeforeDelete);
        Assert.False(reloaded.CloseButtonExitsApplication);
        Assert.False(reloaded.DefaultNewEventIsAllDay);
    }

    [Fact]
    public async Task BeginNewEvent_AlwaysStartsAsTimedEventEvenWhenLegacySettingIsEnabled()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveApplicationSettingsAsync(
            startupTabIndex: 0,
            confirmBeforeDelete: true,
            closeButtonExitsApplication: true,
            defaultNewEventIsAllDay: true);

        viewModel.BeginNewEvent(DateTime.Today);

        Assert.False(viewModel.IsAllDay);
    }

    [Fact]
    public async Task BeginNewEvent_UsesRoundedTimeAndRollsSelectedDateForwardAtMidnight()
    {
        var viewModel = await CreateViewModelAsync();

        viewModel.BeginNewEvent(new DateTime(2026, 8, 9), new DateTime(2026, 8, 9, 23, 31, 0));

        Assert.Equal(new DateTime(2026, 8, 10), viewModel.StartDate);
        Assert.Equal(new DateTime(2026, 8, 10), viewModel.EndDate);
        Assert.Equal("00:00", viewModel.StartTime);
        Assert.Equal("01:00", viewModel.EndTime);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_PersistsAndUpdatesSelectedEventColor()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "Colored schedule";
        viewModel.EditorColorId = "9";

        await viewModel.SaveCurrentEventAsync();

        Assert.NotNull(viewModel.SelectedEvent);
        Assert.Equal("9", viewModel.SelectedEvent.ColorId);
        var createOperation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(viewModel.SelectedEvent.Id));
        Assert.Equal(SyncCreateOperationState.PendingBinding, createOperation.State);

        viewModel.EditorColorId = "5";
        await viewModel.SaveCurrentEventAsync();

        Assert.NotNull(viewModel.SelectedEvent);
        Assert.Equal("5", viewModel.SelectedEvent.ColorId);
        Assert.Single(await repository.LoadSyncCreateOperationsAsync(viewModel.SelectedEvent.Id));
    }

    [Fact]
    public async Task WhiteEventColorOption_RoundTripsAsNullAndWhiteLabel()
    {
        var viewModel = await CreateViewModelAsync();
        var white = Assert.Single(viewModel.EventColorOptions, option => option.Id is null);
        Assert.Equal("#FFFFFF", white.Background);

        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "White schedule";
        viewModel.EditorColorId = null;

        await viewModel.SaveCurrentEventAsync();

        Assert.Null(viewModel.SelectedEvent!.ColorId);
        Assert.Equal("#FFFFFF", viewModel.SelectedEvent.DisplayColor);
    }

    [Fact]
    public async Task SaveApplicationSettingsAsync_PersistsEventColorLabels()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        var settings = viewModel.CreateSettingsSnapshot();
        settings.EventColorSettings =
        [
            new EventColorSetting { ColorId = "5", Label = "Important", IsEnabled = true },
            new EventColorSetting { ColorId = "6", Label = "Hidden", IsEnabled = false }
        ];

        await viewModel.SaveApplicationSettingsAsync(settings);

        var reloaded = Track(new MainViewModel(new CalendarRepository(dbPath), new GoogleCalendarSyncService(new CalendarRepository(dbPath))));
        await reloaded.InitializeAsync();
        Assert.Equal("Important", Assert.Single(reloaded.EventColorOptions, item => item.Id == "5").Label);
        Assert.DoesNotContain(reloaded.EventColorOptions, item => item.Id == "6");
    }

    [Fact]
    public async Task GoToTodayAsync_FromDifferentMonth_ReturnsToCurrentMonthAndSelectsToday()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.CurrentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);

        await viewModel.GoToTodayAsync();

        Assert.Equal(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), viewModel.CurrentMonth);
        Assert.NotNull(viewModel.SelectedDay);
        Assert.Equal(DateTime.Today, viewModel.SelectedDay.Date);
        Assert.Equal("今日を表示しました。", viewModel.Status);
    }

    [Fact]
    public async Task GoToTodayAsync_FromCurrentMonth_ReselectsToday()
    {
        var viewModel = await CreateViewModelAsync();
        var otherDay = viewModel.CalendarDays.First(day => day.Date != DateTime.Today);
        viewModel.SelectedDay = otherDay;

        await viewModel.GoToTodayAsync();

        Assert.NotSame(otherDay, viewModel.SelectedDay);
        Assert.NotNull(viewModel.SelectedDay);
        Assert.Equal(DateTime.Today, viewModel.SelectedDay.Date);
    }

    [Fact]
    public async Task SaveApplicationSettingsAsync_ClampsStartupTabIndex()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.SaveApplicationSettingsAsync(
            startupTabIndex: 99,
            confirmBeforeDelete: true,
            closeButtonExitsApplication: true,
            defaultNewEventIsAllDay: true);

        Assert.Equal(4, viewModel.StartupTabIndex);
    }

    [Fact]
    public async Task InitializeAsync_UsesLegacyActiveCalendarAsVisibleSelection()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveSettingsAsync(new AppSettings
        {
            ActiveCalendarId = "team-calendar"
        });

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        Assert.Contains(viewModel.AvailableCalendars, item => item.Id == "team-calendar" && item.IsSelected);
        Assert.Equal("team-calendar", viewModel.EditorCalendarId);
    }

    [Fact]
    public async Task ApplyCalendarSelectionAsync_FiltersVisibleEventsAndPersistsSelection()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "Primary event",
            CalendarId = "primary",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10))
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "Team event",
            CalendarId = "team",
            Start = new DateTimeOffset(DateTime.Today.AddHours(11)),
            End = new DateTimeOffset(DateTime.Today.AddHours(12))
        });
        await repository.SaveSettingsAsync(new AppSettings
        {
            VisibleCalendarIds = ["primary", "team"]
        });

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        Assert.Equal(2, viewModel.SelectedDayEvents.Count);

        var primary = viewModel.AvailableCalendars.Single(item => item.Id == "primary");
        var team = viewModel.AvailableCalendars.Single(item => item.Id == "team");
        primary.IsSelected = false;
        team.IsSelected = true;

        await viewModel.ApplyCalendarSelectionAsync();

        Assert.Single(viewModel.SelectedDayEvents);
        Assert.Equal("Team event", viewModel.SelectedDayEvents[0].Title);

        var reloadedRepository = new CalendarRepository(dbPath);
        var settings = await reloadedRepository.LoadSettingsAsync();
        Assert.Equal(["team"], settings.VisibleCalendarIds);
        Assert.Equal("team", settings.ActiveCalendarId);
    }

    [Fact]
    public async Task ApplyCalendarSelectionAsync_ClearsSelectedEventWhenItsCalendarIsHidden()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "Primary event",
            CalendarId = "primary",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10))
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = "Team event",
            CalendarId = "team",
            Start = new DateTimeOffset(DateTime.Today.AddHours(11)),
            End = new DateTimeOffset(DateTime.Today.AddHours(12))
        });
        await repository.SaveSettingsAsync(new AppSettings { VisibleCalendarIds = ["primary", "team"] });

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.SelectedEvent = viewModel.SelectedDayEvents.Single(item => item.CalendarId == "primary");
        viewModel.AvailableCalendars.Single(item => item.Id == "primary").IsSelected = false;
        viewModel.AvailableCalendars.Single(item => item.Id == "team").IsSelected = true;

        await viewModel.ApplyCalendarSelectionAsync();

        Assert.Null(viewModel.SelectedEvent);
    }

    [Fact]
    public async Task ApplyCalendarSelectionAsync_RestoresFirstCalendarWhenAllUnchecked()
    {
        var viewModel = await CreateViewModelAsync();
        foreach (var calendar in viewModel.AvailableCalendars)
        {
            calendar.IsSelected = false;
        }

        await viewModel.ApplyCalendarSelectionAsync();

        Assert.True(viewModel.AvailableCalendars[0].IsSelected);
        var settings = viewModel.CreateSettingsSnapshot();
        Assert.Equal([viewModel.AvailableCalendars[0].Id], settings.VisibleCalendarIds);
    }

    [Fact]
    public async Task ApplyCalendarSelectionAsync_CoalescesConcurrentRequests()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveSettingsAsync(new AppSettings { VisibleCalendarIds = ["primary", "team"] });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Primary event",
            CalendarId = "primary",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10))
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Team event",
            CalendarId = "team",
            Start = new DateTimeOffset(DateTime.Today.AddHours(11)),
            End = new DateTimeOffset(DateTime.Today.AddHours(12))
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.AvailableCalendars.Single(item => item.Id == "primary").IsSelected = false;
        viewModel.AvailableCalendars.Single(item => item.Id == "team").IsSelected = true;

        await Task.WhenAll(
            viewModel.ApplyCalendarSelectionAsync(),
            viewModel.ApplyCalendarSelectionAsync(),
            viewModel.ApplyCalendarSelectionAsync());

        Assert.Single(viewModel.SelectedDayEvents);
        Assert.Equal("Team event", viewModel.SelectedDayEvents[0].Title);
        var settings = await repository.LoadSettingsAsync();
        Assert.Equal(["team"], settings.VisibleCalendarIds);
    }

    [Fact]
    public async Task ApplyCalendarSelectionAsync_ReportsRefreshFailure()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.BeforeLoadCalendarSnapshotAsync = (_, _) => throw new InvalidOperationException("refresh failed");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.ApplyCalendarSelectionAsync());

        Assert.Contains("再読込", viewModel.Status);
        Assert.Contains("refresh failed", Assert.IsType<InvalidOperationException>(exception.InnerException).Message);
    }

    [Fact]
    public async Task SaveTodoAsync_UsesEditorCalendarIdAsSaveTarget()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveSettingsAsync(new AppSettings
        {
            VisibleCalendarIds = ["primary", "team"]
        });

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.EditorCalendarId = "team";

        await viewModel.SaveTodoAsync(DateTime.Today, "A", 20, "Team todo", "body");

        Assert.Single(viewModel.TodoEvents);
        Assert.Equal("team", viewModel.TodoEvents[0].CalendarId);
    }

    [Fact]
    public async Task SaveTodoAsync_PersistsSelectedColorAndDoesNotCreateReminder()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.EditorColorId = "5";
        viewModel.ReminderMinutesBeforeStart = 10;

        await viewModel.SaveTodoAsync(DateTime.Today, "A", 0, "Colored todo", "body");

        var item = Assert.Single(viewModel.TodoEvents);
        Assert.Equal("5", item.ColorId);
        Assert.Null(item.ReminderMinutesBeforeStart);
    }

    [Fact]
    public async Task SaveTodoAsync_PreservesMultilineBodyAndKeepsMarkerInternal()
    {
        var viewModel = await CreateViewModelAsync();
        var body = $"first line{Environment.NewLine}{Environment.NewLine}third line";

        await viewModel.SaveTodoAsync(DateTime.Today, "A", 20, "Multiline todo", body);

        var item = Assert.Single(viewModel.TodoEvents);
        Assert.Contains("#todoA20%", item.Description);
        Assert.Equal(body, TagService.GetTodoBodyForEditing(item.Description));
    }

    [Fact]
    public async Task SaveTodoAsync_EditClearsLegacyReminderWhileChangingProgressAndColor()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Imported todo",
            Description = "#todoF90% body",
            CalendarId = "primary",
            ColorId = "5",
            ReminderMinutesBeforeStart = 30,
            AppReminderMinutesBeforeStart = [0, 30],
            GoogleEmailReminderMinutesBeforeStart = [60],
            IsAppReminderEnabled = true,
            IsGoogleEmailReminderEnabled = true,
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        var item = Assert.Single(viewModel.TodoEvents);
        viewModel.SelectEvent(item);
        viewModel.EditorColorId = "9";

        await viewModel.SaveTodoAsync(item, DateTime.Today, "F", 56, item.Title, item.Description);

        var updated = Assert.Single(viewModel.TodoEvents);
        Assert.Equal("9", updated.ColorId);
        Assert.Null(updated.ReminderMinutesBeforeStart);
        Assert.Empty(updated.AppReminderMinutesBeforeStart);
        Assert.Empty(updated.GoogleEmailReminderMinutesBeforeStart);
        Assert.False(updated.IsAppReminderEnabled);
        Assert.False(updated.IsGoogleEmailReminderEnabled);
        Assert.Null(updated.GoogleReminderMetadata);
        Assert.Contains("Reminder", updated.DirtyFields);
        Assert.Equal("F", updated.TodoPriority);
        Assert.Equal(56, updated.TodoProgress);
    }

    [Fact]
    public async Task MoveEventAsync_MovesTodoDueDateWithoutChangingMetadataOrColor()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.EditorColorId = "2";
        await viewModel.SaveTodoAsync(DateTime.Today, "F", 56, "Move todo", "body");
        var todo = Assert.Single(viewModel.TodoEvents);

        var moved = await viewModel.MoveEventAsync(todo, DateTime.Today, DateTime.Today.AddDays(2));

        Assert.True(moved);
        var updated = Assert.Single(viewModel.TodoEvents);
        Assert.Equal(DateTime.Today.AddDays(2), updated.Start.Date);
        Assert.Equal("F", updated.TodoPriority);
        Assert.Equal(56, updated.TodoProgress);
        Assert.Equal("2", updated.ColorId);
    }

    [Fact]
    public async Task TodoOutsideDisplayedMonth_UsesColorAndDisplayPeriodSetting()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Title = "Old colored todo",
            Description = "#todoA20%",
            ColorId = "2",
            IsTodoLike = true,
            CalendarId = "primary",
            Start = new DateTimeOffset(DateTime.Today.AddYears(-1)),
            End = new DateTimeOffset(DateTime.Today.AddYears(-1).AddDays(1)),
            IsAllDay = true
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        var item = Assert.Single(viewModel.TodoEvents);
        Assert.Equal("#7AE7BF", item.DisplayColor);

        var settings = viewModel.CreateSettingsSnapshot();
        settings.IncompleteTodoDisplayPeriodMonths = 3;
        await viewModel.SaveApplicationSettingsAsync(settings);

        Assert.Empty(viewModel.TodoEvents);
    }

    [Fact]
    public async Task ScheduleHistory_StoresNormalEventInputsButCanBeCleared()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "History title";
        viewModel.Location = "History room";

        await viewModel.SaveCurrentEventAsync();

        Assert.Contains("History title", await viewModel.LoadScheduleTitleHistoryAsync());
        Assert.Contains("History room", await viewModel.LoadScheduleLocationHistoryAsync());

        await viewModel.ClearScheduleTitleHistoryAsync();
        await viewModel.ClearScheduleLocationHistoryAsync();

        Assert.Empty(await viewModel.LoadScheduleTitleHistoryAsync());
        Assert.Empty(await viewModel.LoadScheduleLocationHistoryAsync());
    }

    [Fact]
    public async Task SaveCurrentEventAsync_PreservesMultilineDescription()
    {
        var viewModel = await CreateViewModelAsync();
        var description = $"first line{Environment.NewLine}{Environment.NewLine}third line";
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "Multiline event";
        viewModel.Description = description;

        await viewModel.SaveCurrentEventAsync();

        Assert.Equal(description, viewModel.SelectedEvent?.Description);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_AllDaySameDayAndMultiDayAreSaved()
    {
        var viewModel = await CreateViewModelAsync();
        var start = new DateTime(2026, 7, 4);
        viewModel.BeginNewEvent(start);
        viewModel.Title = "Same day all day";
        viewModel.IsAllDay = true;
        viewModel.StartDate = start;
        viewModel.EndDate = start;

        await viewModel.SaveCurrentEventAsync();

        Assert.NotNull(viewModel.SelectedEvent);
        Assert.Equal(start, viewModel.SelectedEvent!.Start.Date);
        Assert.Equal(start.AddDays(1), viewModel.SelectedEvent.End.Date);

        viewModel.BeginNewEvent(start);
        viewModel.Title = "Multi day all day";
        viewModel.IsAllDay = true;
        viewModel.StartDate = start;
        viewModel.EndDate = start.AddDays(2);

        await viewModel.SaveCurrentEventAsync();

        Assert.NotNull(viewModel.SelectedEvent);
        Assert.Equal(start, viewModel.SelectedEvent!.Start.Date);
        Assert.Equal(start.AddDays(3), viewModel.SelectedEvent.End.Date);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_AllDayEndBeforeStartIsRejected()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.BeginNewEvent(new DateTime(2026, 7, 4));
        viewModel.Title = "Invalid all day";
        viewModel.IsAllDay = true;
        viewModel.StartDate = new DateTime(2026, 7, 4);
        viewModel.EndDate = new DateTime(2026, 7, 3);

        await viewModel.SaveCurrentEventAsync();

        Assert.Null(viewModel.SelectedEvent);
        Assert.Contains("開始日", viewModel.Status);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_TimedEndAtStartIsStillRejected()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.BeginNewEvent(new DateTime(2026, 7, 4));
        viewModel.Title = "Invalid timed";
        viewModel.IsAllDay = false;
        viewModel.StartDate = new DateTime(2026, 7, 4);
        viewModel.EndDate = new DateTime(2026, 7, 4);
        viewModel.StartTime = "10:00";
        viewModel.EndTime = "10:00";

        await viewModel.SaveCurrentEventAsync();

        Assert.Null(viewModel.SelectedEvent);
        Assert.Contains("開始日時", viewModel.Status);
    }

    [Fact]
    public async Task SaveTodoAsync_WithExistingEventId_UpdatesTodoWithoutDuplicatingMarker()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveTodoAsync(DateTime.Today, "B", 10, "Existing todo", "body #todoC20%");
        var existing = viewModel.TodoEvents.Single();

        await viewModel.SaveTodoAsync(existing.Id, DateTime.Today.AddDays(1), "A", 100, "Updated todo", "updated #todoB10%");

        Assert.Empty(viewModel.TodoEvents);
        Assert.Single(viewModel.CompletedTodoEvents);
        Assert.Equal(existing.Id, viewModel.CompletedTodoEvents[0].Id);
        Assert.Equal("Updated todo", viewModel.CompletedTodoEvents[0].Title);
        Assert.Contains("#todoA100%", viewModel.CompletedTodoEvents[0].Description);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(viewModel.CompletedTodoEvents[0].Description ?? "", "#todo", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task MarkTodoDoneAsync_MovesSpecificTodoToCompletedCollection()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveTodoAsync(DateTime.Today, "C", 30, "Click done", "body #todoA10%");
        var todo = viewModel.TodoEvents.Single();

        await viewModel.MarkTodoDoneAsync(todo);

        Assert.Empty(viewModel.TodoEvents);
        Assert.Single(viewModel.CompletedTodoEvents);
        Assert.Equal(todo.Id, viewModel.CompletedTodoEvents[0].Id);
        Assert.Contains("#todoC100%", viewModel.CompletedTodoEvents[0].Description);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(viewModel.CompletedTodoEvents[0].Description ?? "", "#todo", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    [Fact]
    public async Task RefreshTodosAsync_LimitsCompletedTodosByNearestDueDate()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        for (var index = 0; index <= 100; index++)
        {
            await repository.SaveEventAsync(new CalendarEvent
            {
                Title = $"done-{index:000}",
                Description = "#todoA100% body",
                CalendarId = GoogleCalendarDefaults.PrimaryCalendarId,
                Start = new DateTimeOffset(DateTime.Today.AddDays(index)),
                End = new DateTimeOffset(DateTime.Today.AddDays(index + 1)),
                IsAllDay = true
            });
        }

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        Assert.Equal(100, viewModel.CompletedTodoEvents.Count);
        Assert.Equal("done-000", viewModel.CompletedTodoEvents[0].Title);
        Assert.DoesNotContain(viewModel.CompletedTodoEvents, item => item.Title == "done-100");
    }

    [Fact]
    public async Task RefreshTodosAsync_OrdersSameDueDateCompletedTodosByNewestUpdate()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "older-completed-todo",
            Title = "older",
            Description = "#todoA100% body",
            CalendarId = GoogleCalendarDefaults.PrimaryCalendarId,
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "newer-completed-todo",
            Title = "newer",
            Description = "#todoA100% body",
            CalendarId = GoogleCalendarDefaults.PrimaryCalendarId,
            Start = new DateTimeOffset(DateTime.Today),
            End = new DateTimeOffset(DateTime.Today.AddDays(1)),
            IsAllDay = true
        });
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE events SET updated_at = $updated WHERE id = $id";
            command.Parameters.AddWithValue("$updated", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).ToString("O"));
            command.Parameters.AddWithValue("$id", "older-completed-todo");
            await command.ExecuteNonQueryAsync();
            command.Parameters["$updated"].Value = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero).ToString("O");
            command.Parameters["$id"].Value = "newer-completed-todo";
            await command.ExecuteNonQueryAsync();
        }

        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        Assert.Equal(["newer", "older"], viewModel.CompletedTodoEvents.Select(item => item.Title));
    }

    [Fact]
    public async Task SaveTodoAsync_Progress100FromCompleteCheckboxIsCompleted()
    {
        var viewModel = await CreateViewModelAsync();

        await viewModel.SaveTodoAsync(DateTime.Today, "A", 100, "Complete from editor", "body");

        Assert.Empty(viewModel.TodoEvents);
        var item = Assert.Single(viewModel.CompletedTodoEvents);
        Assert.True(item.IsTodoDone);
        Assert.Contains("#todoA100%", item.Description);
    }

    [Fact]
    public async Task CopyAndPasteEventLabel_CreatesNewEventOnTargetDate()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "Copy source";
        viewModel.EditorColorId = "5";
        await viewModel.SaveCurrentEventAsync();
        var source = viewModel.SelectedEvent!;
        viewModel.CopySelectedEventLabel();

        var pasted = await viewModel.PasteEventLabelAsync(DateTime.Today.AddDays(2));

        Assert.True(pasted);
        Assert.True(viewModel.CanPasteEventLabel);
        Assert.NotNull(viewModel.SelectedEvent);
        Assert.NotEqual(source.Id, viewModel.SelectedEvent!.Id);
        Assert.Equal("Copy source", viewModel.SelectedEvent.Title);
        Assert.Equal("5", viewModel.SelectedEvent.ColorId);
        Assert.Equal(DateTime.Today.AddDays(2), viewModel.SelectedEvent.Start.Date);
    }

    [Fact]
    public async Task CutAndPasteEventLabel_MovesEventAndClearsClipboard()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "Cut source";
        await viewModel.SaveCurrentEventAsync();
        var source = viewModel.SelectedEvent!;
        viewModel.CutSelectedEventLabel();

        var pasted = await viewModel.PasteEventLabelAsync(DateTime.Today.AddDays(3));

        Assert.True(pasted);
        Assert.False(viewModel.CanPasteEventLabel);
        var allEvents = await repository.LoadEventsAsync(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(10), includeDeleted: true);
        Assert.Contains(allEvents, item => item.Id == source.Id && item.IsDeleted);
        Assert.Contains(allEvents, item => item.Id != source.Id && item.Title == "Cut source" && item.Start.Date == DateTime.Today.AddDays(3));
    }

    [Fact]
    public async Task CutSelectedEventLabel_IgnoresRecurringEvents()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.SelectedEvent = new CalendarEvent
        {
            Title = "Recurring source",
            CalendarId = GoogleCalendarDefaults.PrimaryCalendarId,
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10)),
            RecurrenceJson = """{"Rules":["RRULE:FREQ=DAILY;COUNT=2"]}"""
        };

        viewModel.CutSelectedEventLabel();
        var pasted = await viewModel.PasteEventLabelAsync(DateTime.Today.AddDays(1));

        Assert.False(viewModel.CanCutSelectedEventLabel);
        Assert.False(pasted);
        Assert.False(viewModel.CanPasteEventLabel);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_PreservesGoogleEventIdAfterCopiedEventWasSynced()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "Copy source";
        await viewModel.SaveCurrentEventAsync();
        viewModel.CopySelectedEventLabel();
        await viewModel.PasteEventLabelAsync(DateTime.Today.AddDays(1));
        var staleSelected = viewModel.SelectedEvent!;
        await repository.MarkSyncedAsync(staleSelected, "google-pasted");

        viewModel.Title = "Edited copied event";
        await viewModel.SaveCurrentEventAsync();

        var stored = await repository.FindMasterByIdAsync(staleSelected.Id);
        Assert.NotNull(stored);
        Assert.Equal("google-pasted", stored!.GoogleEventId);
        Assert.Equal("Edited copied event", stored.Title);
        Assert.True(stored.IsDirty);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_CalendarMoveCreatesDeleteTombstoneForOldRemoteEvent()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "event-1",
            Title = "Move calendar",
            CalendarId = "primary",
            GoogleEventId = "google-old",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10)),
            IsDirty = false
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.AvailableCalendars.Add(new GoogleCalendarSelectionItem
        {
            Id = "team",
            Summary = "team",
            IsSelected = true
        });
        viewModel.SelectedEvent = (await repository.FindMasterByIdAsync("event-1"))!;
        viewModel.EditorCalendarId = "team";
        viewModel.Title = "Move calendar";

        await viewModel.SaveCurrentEventAsync();

        var dirty = await repository.LoadDirtyEventsAsync();
        Assert.Contains(dirty, item => item.Id == "event-1" && item.CalendarId == "team" && item.GoogleEventId is null && !item.IsDeleted);
        Assert.Contains(dirty, item => item.Id != "event-1" && item.CalendarId == "primary" && item.GoogleEventId == "google-old" && item.IsDeleted);
    }

    [Fact]
    public async Task SaveCurrentEventAsync_InvalidCompactTimeShowsFourDigitHelp()
    {
        var viewModel = await CreateViewModelAsync();
        viewModel.BeginNewEvent(DateTime.Today);
        viewModel.Title = "Invalid time";
        viewModel.IsAllDay = false;
        viewModel.StartTime = "900";
        viewModel.EndTime = "10:00";

        await viewModel.SaveCurrentEventAsync();

        Assert.Contains("4桁数字", viewModel.Status);
        Assert.Contains("0900", viewModel.Status);
    }

    [Fact]
    public async Task SetTodoQuickFilterAsync_FiltersIncompleteTodos()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveTodoAsync(DateTime.Today.AddDays(-1), "A", 10, "Overdue", "body");
        await viewModel.SaveTodoAsync(DateTime.Today, "C", 10, "Today", "body");
        await viewModel.SaveTodoAsync(DateTime.Today.AddDays(3), "B", 10, "High", "body");

        await viewModel.SetTodoQuickFilterAsync(TodoQuickFilter.Today);
        Assert.Single(viewModel.TodoEvents);
        Assert.Equal("Today", viewModel.TodoEvents[0].Title);

        await viewModel.SetTodoQuickFilterAsync(TodoQuickFilter.HighPriority);
        Assert.Equal(["High", "Overdue"], viewModel.TodoEvents.Select(item => item.Title).Order().ToArray());
    }

    [Fact]
    public async Task UpdateSelectedTodoAsync_ChangesProgressAndPriority()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveTodoAsync(DateTime.Today, "C", 20, "Quick edit", "body");
        viewModel.SelectedEvent = viewModel.TodoEvents.Single();

        await viewModel.UpdateSelectedTodoAsync(priority: "A");
        await viewModel.UpdateSelectedTodoAsync(progressDelta: 10);

        var updated = viewModel.TodoEvents.Single();
        Assert.Equal("A", updated.TodoPriority);
        Assert.Equal(30, updated.TodoProgress);
        Assert.True(updated.IsDirty);
    }

    [Fact]
    public async Task BulkUpdateEventsAsync_UpdatesSelectedFieldsAndMarksEventsDirty()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        var first = new CalendarEvent
        {
            Id = "bulk-1",
            CalendarId = "primary",
            Title = "Bulk 1",
            Location = "Keep room",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10)),
            IsDirty = false
        };
        var second = new CalendarEvent
        {
            Id = "bulk-2",
            CalendarId = "primary",
            Title = "Bulk 2",
            Location = "Keep room",
            Start = new DateTimeOffset(DateTime.Today.AddHours(11)),
            End = new DateTimeOffset(DateTime.Today.AddHours(12)),
            IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(first);
        await repository.UpsertSyncedEventAsync(second);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        var updated = await viewModel.BulkUpdateEventsAsync(
            ["bulk-1", "bulk-2"],
            new BulkEventUpdateRequest(
                CalendarId: "team",
                ColorId: "5",
                ReminderMinutesBeforeStart: 15,
                AppReminderEnabled: true,
                GoogleEmailReminderEnabled: false));

        Assert.Equal(2, updated);
        var stored = await repository.LoadDirtyEventsAsync();
        Assert.Equal(["bulk-1", "bulk-2"], stored.Select(item => item.Id).Order().ToArray());
        Assert.All(stored, item =>
        {
            Assert.Equal("team", item.CalendarId);
            Assert.Equal("5", item.ColorId);
            Assert.Equal(15, item.ReminderMinutesBeforeStart);
            Assert.True(item.IsAppReminderEnabled);
            Assert.False(item.IsGoogleEmailReminderEnabled);
            Assert.Equal("Keep room", item.Location);
            Assert.Contains("Reminder", item.DirtyFields);
        });
    }

    [Fact]
    public async Task BulkDeleteEventsAsync_MarksOnlySelectedEventsDeletedAndDirty()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "delete-1",
            CalendarId = "primary",
            GoogleEventId = "g-1",
            Title = "Delete 1",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10)),
            IsDirty = false
        });
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "keep-1",
            CalendarId = "primary",
            GoogleEventId = "g-keep",
            Title = "Keep 1",
            Start = new DateTimeOffset(DateTime.Today.AddHours(11)),
            End = new DateTimeOffset(DateTime.Today.AddHours(12)),
            IsDirty = false
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        var deleted = await viewModel.BulkDeleteEventsAsync(["delete-1"]);

        Assert.Equal(1, deleted);
        var dirty = Assert.Single(await repository.LoadDirtyEventsAsync());
        Assert.Equal("delete-1", dirty.Id);
        Assert.True(dirty.IsDeleted);
        var keep = await repository.FindMasterByIdAsync("keep-1");
        Assert.NotNull(keep);
        Assert.False(keep!.IsDeleted);
        Assert.False(keep.IsDirty);
    }

    [Fact]
    public async Task UndoLastChangeAsync_RestoresPreviousSingleEventStateAsDirty()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "undo-edit",
            CalendarId = "primary",
            GoogleEventId = "g-undo",
            Title = "Before",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10)),
            IsDirty = false
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        var editing = await repository.FindMasterByIdAsync("undo-edit");
        Assert.NotNull(editing);
        viewModel.SelectEvent(editing);
        viewModel.Title = "After";
        await viewModel.SaveCurrentEventAsync();
        Assert.True(viewModel.CanUndoLastChange);

        var undone = await viewModel.UndoLastChangeAsync();

        Assert.True(undone);
        var stored = await repository.FindMasterByIdAsync("undo-edit");
        Assert.NotNull(stored);
        Assert.Equal("Before", stored!.Title);
        Assert.True(stored.IsDirty);
        Assert.False(viewModel.CanUndoLastChange);
    }

    [Fact]
    public async Task UndoLastChangeAsync_RestoresBulkDeletedEventsAsDirty()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        await repository.UpsertSyncedEventAsync(new CalendarEvent
        {
            Id = "undo-delete",
            CalendarId = "primary",
            GoogleEventId = "g-delete",
            Title = "Undo delete",
            Start = new DateTimeOffset(DateTime.Today.AddHours(9)),
            End = new DateTimeOffset(DateTime.Today.AddHours(10)),
            IsDirty = false
        });
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        await viewModel.BulkDeleteEventsAsync(["undo-delete"]);
        var undone = await viewModel.UndoLastChangeAsync();

        Assert.True(undone);
        var stored = await repository.FindMasterByIdAsync("undo-delete");
        Assert.NotNull(stored);
        Assert.False(stored!.IsDeleted);
        Assert.True(stored.IsDirty);
    }

    [Fact]
    public async Task CreateTwoMinuteReminderTestEventAsync_CreatesStartTimeReminder()
    {
        var repository = new CalendarRepository(Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();

        var created = await viewModel.CreateTwoMinuteReminderTestEventAsync();

        Assert.False(created.IsAllDay);
        Assert.Equal(0, created.ReminderMinutesBeforeStart);
        Assert.InRange(created.Start, DateTimeOffset.Now.AddSeconds(90), DateTimeOffset.Now.AddMinutes(3));
        Assert.Contains(viewModel.SelectedDayEvents, item => item.Id == created.Id);
        var createIntent = Assert.Single(await repository.LoadSyncCreateOperationsAsync(created.Id));
        Assert.Equal(SyncCreateOperationState.PendingBinding, createIntent.State);
    }

    [Fact]
    public async Task RefreshOperationalStatusAsync_ExposesDirtyAndReminderState()
    {
        var viewModel = await CreateViewModelAsync();
        await viewModel.SaveTodoAsync(DateTime.Today, "A", 10, "Dirty status", "body");
        var reminder = new ReminderMonitoringSnapshot(
            true,
            DateTimeOffset.Now,
            DateTimeOffset.Now,
            DateTimeOffset.Now.AddSeconds(30),
            1,
            1,
            1,
            0,
            1,
            0,
            0,
            0,
            0,
            0,
            null,
            []);

        await viewModel.RefreshOperationalStatusAsync(reminder);

        Assert.Contains("未同期", viewModel.SyncStatusText);
        Assert.Contains("1", viewModel.SyncStatusText);
        Assert.Contains("起動中", viewModel.ReminderStatusText);
    }

    private async Task<MainViewModel> CreateViewModelAsync()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        var viewModel = Track(new MainViewModel(repository, new GoogleCalendarSyncService(repository)));
        await viewModel.InitializeAsync();
        viewModel.CurrentMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        return viewModel;
    }
}
