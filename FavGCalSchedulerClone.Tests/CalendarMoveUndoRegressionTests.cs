using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Tests;

public sealed class CalendarMoveUndoRegressionTests : IDisposable
{
    private readonly TestTempDirectory _temporaryFiles = new("renewal-calendar-move-undo");

    [Fact]
    public async Task CalendarMove_Sync_Undo_Sync_DoesNotLeaveDestinationRemoteEvent()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var original = new CalendarEvent
        {
            Id = "move-undo",
            CalendarId = "A",
            GoogleEventId = "remote-a",
            LastSyncedGoogleEtag = "etag-a",
            Title = "Move me",
            Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = false,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        await repository.UpsertSyncedEventAsync(original);
        api.Upsert("A", ToGoogle(original, "remote-a", "etag-a"));
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        await viewModel.InitializeAsync();

        await viewModel.BulkUpdateEventsAsync([original.Id], new BulkEventUpdateRequest(CalendarId: "B"));
        var firstSync = await sync.SyncAsync(settings);
        var firstFailures = await sync.LoadDiagnosticsAsync(settings);
        if (firstSync.Failed > 0) await viewModel.StopAndDrainForShutdownAsync();
        Assert.True(firstSync.Failed == 0, $"First synthetic move sync failed: {firstSync.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", firstFailures.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.Title}:{item.FailureReason}:{item.ExceptionMessage}:{item.GoogleErrorMessage}"))}");
        var moved = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(original.Id));
        Assert.Equal("B", moved.CalendarId);
        Assert.False(string.IsNullOrWhiteSpace(moved.GoogleEventId));
        Assert.Single(api.Events["B"]);

        Assert.True(await viewModel.UndoLastChangeAsync());
        var secondSync = await sync.SyncAsync(settings);
        Assert.True(secondSync.Failed == 0, $"Synthetic undo sync failed: {secondSync.Message}");

        Assert.Empty(api.Events["B"]);
        Assert.Single(api.Events["A"]);
        var restored = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(original.Id));
        Assert.Equal("A", restored.CalendarId);
        Assert.False(restored.IsDeleted);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task CutThenMoveCalendarAndSync_PasteUsesCurrentDestinationAndRemoteLink()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var original = new CalendarEvent
        {
            Id = "cut-calendar-move",
            CalendarId = "A",
            GoogleEventId = "remote-a-cut",
            LastSyncedGoogleEtag = "etag-a-cut",
            Title = "Cut, then move",
            Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = false,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        await repository.UpsertSyncedEventAsync(original);
        api.Upsert("A", ToGoogle(original, "remote-a-cut", "etag-a-cut"));
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        await viewModel.InitializeAsync();
        viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(original.Id)));
        viewModel.CutSelectedEventLabel();

        await viewModel.BulkUpdateEventsAsync([original.Id], new BulkEventUpdateRequest(CalendarId: "B"));
        var moveSync = await sync.SyncAsync(settings);
        var moveFailures = await sync.LoadDiagnosticsAsync(settings);
        if (moveSync.Failed > 0) await viewModel.StopAndDrainForShutdownAsync();
        Assert.True(moveSync.Failed == 0, $"Synthetic cut/move sync failed: {moveSync.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", moveFailures.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.Title}:{item.FailureReason}:{item.ExceptionMessage}:{item.GoogleErrorMessage}"))}");
        var movedSource = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(original.Id));
        Assert.Equal("B", movedSource.CalendarId);
        Assert.False(string.IsNullOrWhiteSpace(movedSource.GoogleEventId));
        Assert.NotEqual("remote-a-cut", movedSource.GoogleEventId);

        Assert.True(await viewModel.PasteEventLabelAsync(new DateTime(2026, 8, 31)));
        var deletedSource = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(original.Id));
        Assert.Equal("B", deletedSource.CalendarId);
        Assert.True(deletedSource.IsDeleted);
        Assert.Equal(movedSource.GoogleEventId, deletedSource.GoogleEventId);
        var pasted = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(viewModel.SelectedEvent!.Id));
        Assert.Equal("B", pasted.CalendarId);
        Assert.Null(pasted.GoogleEventId);
        await viewModel.StopAndDrainForShutdownAsync();
    }

    [Fact]
    public async Task MoveRecurringSeriesWithException_SyncsOldTombstoneAndNewStandaloneException()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var master = new CalendarEvent
        {
            Id = "move-series-master",
            CalendarId = "A",
            GoogleEventId = "remote-series-master",
            LastSyncedGoogleEtag = "etag-master",
            Title = "Recurring series",
            Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]",
            IsDirty = false,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        var exception = new CalendarEvent
        {
            Id = "move-series-exception",
            CalendarId = "A",
            GoogleEventId = "remote-series-exception",
            LastSyncedGoogleEtag = "etag-exception",
            Title = "Moved occurrence",
            Start = master.Start.AddDays(1).AddHours(1),
            End = master.End.AddDays(1).AddHours(1),
            RecurringParentId = master.Id,
            RecurringEventId = master.GoogleEventId,
            OriginalStart = master.Start.AddDays(1),
            IsRecurrenceException = true,
            IsDirty = false,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        await repository.UpsertSyncedEventAsync(master);
        await repository.UpsertSyncedEventAsync(exception);
        var remoteMaster = ToGoogle(master, "remote-series-master", "etag-master");
        remoteMaster.Recurrence = ["RRULE:FREQ=DAILY;COUNT=3"];
        var remoteException = ToGoogle(exception, "remote-series-exception", "etag-exception");
        remoteException.RecurringEventId = master.GoogleEventId;
        remoteException.OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = exception.OriginalStart };
        api.Upsert("A", remoteMaster);
        api.Upsert("A", remoteException);
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        await viewModel.InitializeAsync();
        viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id)));
        viewModel.EditorCalendarId = "B";

        try
        {
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.AllEvents);
            var result = await sync.SyncAsync(settings);
            Assert.True(result.Failed == 0, $"Synthetic series move sync failed: {result.Message}; API={string.Join(",", api.Operations)}");

            Assert.Empty(api.Events["A"]);
            var destinationEvents = api.Events["B"].Values.ToArray();
            Assert.Equal(2, destinationEvents.Length);
            Assert.Contains(destinationEvents, item => item.Recurrence?.Count == 1);
            var movedException = Assert.Single(destinationEvents, item => item.Summary == "Moved occurrence");
            Assert.Null(movedException.RecurringEventId);
            Assert.Null(movedException.OriginalStartTime);
            Assert.Contains(api.Operations, item => item.StartsWith("delete-if-match:A:remote-series-exception", StringComparison.Ordinal));
            Assert.Contains(api.Operations, item => item.StartsWith("insert:B:", StringComparison.Ordinal));
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    public void Dispose() => _temporaryFiles.Dispose();

    private AppSettings CreateSettings()
    {
        var jsonPath = Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(jsonPath, "{}");
        return new AppSettings
        {
            OAuthClientJsonPath = jsonPath,
            ActiveCalendarId = "A",
            VisibleCalendarIds = ["A", "B"],
            SyncConflictPolicy = SyncConflictPolicy.PreferLocal,
            SyncAfterLocalChange = false,
            GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow)
        };
    }

    private static Event ToGoogle(CalendarEvent local, string id, string etag) => new()
    {
        Id = id,
        ETag = etag,
        Summary = local.Title,
        Start = new EventDateTime { DateTimeDateTimeOffset = local.Start, TimeZone = "Asia/Tokyo" },
        End = new EventDateTime { DateTimeDateTimeOffset = local.End, TimeZone = "Asia/Tokyo" },
        Status = "confirmed",
        Reminders = new Event.RemindersData { UseDefault = false, Overrides = [] }
    };

    private sealed class CalendarMoveApi : IGoogleCalendarApi, IConditionalGoogleCalendarClient
    {
        private int _nextId;
        private int _nextEtag;

        public Dictionary<string, Dictionary<string, Event>> Events { get; } = new(StringComparer.Ordinal)
        {
            ["A"] = new(StringComparer.Ordinal),
            ["B"] = new(StringComparer.Ordinal)
        };
        public List<string> Operations { get; } = [];

        public void Upsert(string calendarId, Event value) => Events[calendarId][value.Id] = value;

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IGoogleCalendarClient>(this);

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(new Dictionary<string, EventDisplayColors>());

        public Task ClearTokensAsync() => Task.CompletedTask;

        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>([
                new GoogleCalendarInfo("owner@example.test", "Synthetic primary", IsPrimary: true),
                new GoogleCalendarInfo("A", "A", []),
                new GoogleCalendarInfo("B", "B", [])
            ]);

        public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            Operations.Add($"insert:{calendarId}:{googleEvent.Id}");
            if (string.IsNullOrWhiteSpace(googleEvent.Id)) googleEvent.Id = $"created-{++_nextId}";
            else _nextId++;
            googleEvent.ETag = $"etag-{++_nextEtag}";
            Events[calendarId][googleEvent.Id] = googleEvent;
            return Task.FromResult(googleEvent);
        }

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            googleEvent.Id = eventId;
            googleEvent.ETag = $"etag-{++_nextEtag}";
            Events[calendarId][eventId] = googleEvent;
            return Task.FromResult(googleEvent);
        }

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken, string? ifMatchETag)
        {
            if (!Events[calendarId].TryGetValue(eventId, out var current)
                || !string.Equals(current.ETag, ifMatchETag, StringComparison.Ordinal))
                throw new InvalidOperationException("Synthetic ETag precondition failed.");
            return UpdateEventAsync(calendarId, eventId, googleEvent, cancellationToken);
        }

        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Operations.Add($"delete:{calendarId}:{eventId}:{Events[calendarId].ContainsKey(eventId)}");
            Events[calendarId].Remove(eventId);
            return Task.CompletedTask;
        }

        public Task DeleteEventConditionallyAsync(string calendarId, string eventId, string etag, CancellationToken cancellationToken = default)
        {
            Operations.Add($"delete-if-match:{calendarId}:{eventId}:{etag}:{Events[calendarId].ContainsKey(eventId)}");
            if (!Events[calendarId].TryGetValue(eventId, out var current))
                throw new KeyNotFoundException(eventId);
            if (!string.Equals(current.ETag, etag, StringComparison.Ordinal))
                throw new InvalidOperationException("Synthetic ETag precondition failed.");
            Events[calendarId].Remove(eventId);
            return Task.CompletedTask;
        }

        public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Operations.Add($"get:{calendarId}:{eventId}:{Events[calendarId].ContainsKey(eventId)}");
            if (!Events[calendarId].TryGetValue(eventId, out var value))
            {
                throw new KeyNotFoundException(eventId);
            }
            return Task.FromResult(value);
        }

        public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default)
        {
            Operations.Add($"list:{request.CalendarId}:{Events[request.CalendarId].Count}");
            return Task.FromResult(new GoogleEventPage(Events[request.CalendarId].Values.ToArray(), null, $"token-{request.CalendarId}"));
        }

        public Task<IReadOnlyList<Event>> ListInstancesAsync(
            string calendarId,
            string recurringEventId,
            DateTimeOffset timeMin,
            DateTimeOffset timeMax,
            bool showDeleted,
            int maxResults,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Event>>([]);
    }
}
