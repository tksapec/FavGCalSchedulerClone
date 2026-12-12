using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Google.Apis.Calendar.v3.Data;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class CalendarMoveUndoRegressionTests : IDisposable
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolveRemoteOccurrenceId_AmbiguousMatches_AreNotSelected(bool reverse)
    {
        var start = new DateTimeOffset(2026, 8, 25, 9, 0, 0, TimeSpan.Zero);
        var instances = new[]
        {
            new Event { Id = "first", OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = start } },
            new Event { Id = "second", OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = start } }
        };
        var api = new CalendarMoveApi { InstanceOverride = reverse ? instances.Reverse().ToArray() : instances };
        var method = typeof(GoogleCalendarSyncEngine)
            .GetMethod("ResolveRemoteOccurrenceIdAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var call = (Task<string?>)method.Invoke(null, [api, "A", "parent", new CalendarEvent { OriginalStart = start }, CancellationToken.None])!;
        Assert.Null(await call);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolveRemoteOccurrenceId_EmptyOrSingleCancelled_UsesOnlyMatchingCandidate(bool cancelled)
    {
        var start = new DateTimeOffset(2026, 8, 25, 9, 0, 0, TimeSpan.Zero);
        var api = new CalendarMoveApi
        {
            InstanceOverride = cancelled
                ? [new Event { Id = "cancelled", Status = "cancelled", OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = start } }]
                : []
        };
        var method = typeof(GoogleCalendarSyncEngine).GetMethod("ResolveRemoteOccurrenceIdAsync",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var call = (Task<string?>)method.Invoke(null, [api, "A", "parent", new CalendarEvent { OriginalStart = start }, CancellationToken.None])!;
        Assert.Equal(cancelled ? "cancelled" : null, await call);
    }
    private readonly TestTempDirectory _temporaryFiles = new("renewal-calendar-move-undo");

    [Fact]
    public async Task ResolveSeriesMasterAsync_DoesNotSelectSameRemoteIdFromAnotherCalendar()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var api = new CalendarMoveApi();
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));
        var foreignMaster = new CalendarEvent
        {
            Id = "foreign-master", CalendarId = "B", GoogleEventId = "shared-remote-series",
            Title = "Foreign calendar", Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var localMaster = new CalendarEvent
        {
            Id = "local-master", CalendarId = "A", GoogleEventId = foreignMaster.GoogleEventId,
            Title = "Selected calendar", Start = foreignMaster.Start, End = foreignMaster.End,
            RecurrenceJson = foreignMaster.RecurrenceJson
        };
        var selectedException = new CalendarEvent
        {
            Id = "selected-exception", CalendarId = "A", GoogleEventId = "exception-id",
            RecurringEventId = "shared-remote-series", IsRecurrenceException = true,
            OriginalStart = localMaster.Start.AddDays(1), Start = localMaster.Start.AddDays(1), End = localMaster.End.AddDays(1)
        };
        var resolver = typeof(MainViewModel).GetMethod("ResolveSeriesMasterAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        try
        {
            await viewModel.InitializeAsync();
            typeof(MainViewModel).GetField("_storedEvents", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(viewModel, new[] { foreignMaster, localMaster });

            var task = (Task<CalendarEvent?>)resolver.Invoke(viewModel, [selectedException])!;
            var resolved = await task;

            Assert.Equal(localMaster.Id, resolved?.Id);
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }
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
    public async Task NewEvent_CanMoveAcrossCalendarsMoreThanOnceBeforeFirstSync()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        settings.SyncAfterLocalChange = false;
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);

        try
        {
            await viewModel.InitializeAsync();
            viewModel.BeginNewEvent(new DateTime(2026, 8, 24), new DateTime(2026, 8, 24, 9, 0, 0));
            viewModel.Title = "Synthetic pre-sync move";
            await viewModel.SaveCurrentEventAsync();
            var created = Assert.IsType<CalendarEvent>(viewModel.SelectedEvent);
            var originalIntent = Assert.Single(await repository.LoadSyncCreateOperationsAsync(created.Id));

            foreach (var destination in new[] { "B", "A" })
            {
                viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(created.Id)));
                viewModel.EditorCalendarId = destination;
                await viewModel.SaveCurrentEventAsync();
            }

            var moved = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(created.Id));
            var operations = await repository.LoadSyncCreateOperationsAsync(created.Id);
            Assert.Equal("A", moved.CalendarId);
            var operation = Assert.Single(operations);
            Assert.Equal(SyncCreateOperationState.PendingBinding, operation.State);
            Assert.Equal("A", operation.LocalCalendarId);
            Assert.Equal(originalIntent.OperationId, operation.OperationId);
            Assert.Equal(originalIntent.Marker, operation.Marker);

            var result = await sync.SyncAsync(settings);

            Assert.Equal(0, result.Failed);
            Assert.Empty(api.Events["B"]);
            Assert.Single(api.Events["A"]);
            Assert.Contains(api.Operations, item => item.StartsWith("insert:A:", StringComparison.Ordinal));
            Assert.DoesNotContain(api.Operations, item => item.StartsWith("insert:B:", StringComparison.Ordinal));
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Fact]
    public async Task NewEvent_MoveThenUndoBeforeSync_RetargetsOriginalCreateIntent()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        settings.SyncAfterLocalChange = false;
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);

        try
        {
            await viewModel.InitializeAsync();
            viewModel.BeginNewEvent(new DateTime(2026, 8, 24), new DateTime(2026, 8, 24, 9, 0, 0));
            viewModel.Title = "Synthetic pre-sync undo";
            await viewModel.SaveCurrentEventAsync();
            var created = Assert.IsType<CalendarEvent>(viewModel.SelectedEvent);
            var originalIntent = Assert.Single(await repository.LoadSyncCreateOperationsAsync(created.Id));

            viewModel.EditorCalendarId = "B";
            await viewModel.SaveCurrentEventAsync();
            Assert.Equal("B", (await repository.FindEventByIdAsync(created.Id))!.CalendarId);
            Assert.True(await viewModel.UndoLastChangeAsync());

            var restored = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(created.Id));
            var operation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(created.Id));
            Assert.Equal("A", restored.CalendarId);
            Assert.Equal("A", operation.LocalCalendarId);
            Assert.Equal(originalIntent.OperationId, operation.OperationId);
            Assert.Equal(originalIntent.Marker, operation.Marker);

            var result = await sync.SyncAsync(settings);
            Assert.Equal(0, result.Failed);
            Assert.Single(api.Events["A"]);
            Assert.Empty(api.Events["B"]);
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Fact]
    public async Task GeneratedOccurrence_MovedToAnotherCalendar_IsExcludedAtSourceAndCreatedStandalone()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        settings.SyncAfterLocalChange = false;
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        var start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9));
        var master = new CalendarEvent
        {
            Id = "generated-move-master", CalendarId = "A", Title = "Recurring synthetic",
            Start = start, End = start.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        await repository.SaveEventAsync(master);

        try
        {
            await viewModel.InitializeAsync();
            await viewModel.NavigateToDateAsync(start.Date.AddDays(1));
            var generated = Assert.Single(viewModel.CalendarDays.SelectMany(day => day.Events),
                item => item.IsGeneratedOccurrence && item.Start.Date == start.Date.AddDays(1));
            viewModel.SelectEvent(generated);
            viewModel.EditorCalendarId = "B";
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.ThisOccurrence);

            var updatedMaster = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id));
            Assert.Contains("EXDATE", updatedMaster.RecurrenceJson, StringComparison.Ordinal);
            var destination = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(viewModel.SelectedEvent!.Id));
            Assert.Equal("B", destination.CalendarId);
            Assert.False(destination.IsRecurrenceException);
            Assert.Null(destination.RecurringParentId);
            Assert.Equal(SyncCreateOperationState.PendingBinding,
                Assert.Single(await repository.LoadSyncCreateOperationsAsync(destination.Id)).State);
            Assert.Empty(RecurrenceExpansionService.ExpandForRange([updatedMaster], start.Date.AddDays(1), start.Date.AddDays(2)));

            Assert.True(await viewModel.UndoLastChangeAsync());
            var restoredMaster = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id));
            Assert.DoesNotContain("EXDATE", restoredMaster.RecurrenceJson ?? "", StringComparison.Ordinal);
            Assert.Null(await repository.FindEventByIdAsync(destination.Id));
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync(destination.Id));
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task SingleOccurrenceCalendarMove_SyncUndoResync_RestoresOnlySourceOccurrence(bool generatedOccurrence, bool ambiguous, bool reverse)
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9));
        var master = new CalendarEvent
        {
            Id = $"single-occurrence-master-{Guid.NewGuid():N}", CalendarId = "A", GoogleEventId = "remote-single-master",
            LastSyncedGoogleEtag = "etag-single-master", Title = "Synthetic recurring source", Start = start,
            End = start.AddHours(1), RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]",
            LastSyncedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
        };
        CalendarEvent? exception = null;
        if (!generatedOccurrence)
        {
            exception = new CalendarEvent
            {
                Id = $"single-occurrence-exception-{Guid.NewGuid():N}", CalendarId = "A", GoogleEventId = "remote-single-exception",
                LastSyncedGoogleEtag = "etag-single-exception", Title = "Synthetic edited occurrence",
                Start = start.AddDays(1).AddHours(1), End = start.AddDays(1).AddHours(2),
                RecurringParentId = master.Id, RecurringEventId = master.GoogleEventId,
                OriginalStart = start.AddDays(1), IsRecurrenceException = true,
                LastSyncedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
            };
        }

        await repository.UpsertSyncedEventAsync(master);
        api.Upsert("A", ToGoogle(master, master.GoogleEventId!, master.LastSyncedGoogleEtag!));
        api.Events["A"][master.GoogleEventId!].Recurrence = ["RRULE:FREQ=DAILY;COUNT=3"];
        if (exception is not null)
        {
            await repository.UpsertSyncedEventAsync(exception);
            var remoteException = ToGoogle(exception, exception.GoogleEventId!, exception.LastSyncedGoogleEtag!);
            remoteException.RecurringEventId = master.GoogleEventId;
            remoteException.OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = exception.OriginalStart };
            api.Upsert("A", remoteException);
        }

        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        var rangeStart = start.AddDays(-1);
        var rangeEnd = start.AddDays(4);
        var beforeEvents = await repository.LoadEventsAsync(rangeStart, rangeEnd, calendarIds: ["A"]);
        var beforeExpansion = RecurrenceExpansionService.ExpandForRange(beforeEvents, rangeStart, rangeEnd)
            .Select(item => (item.Start, item.End, item.Title)).OrderBy(item => item.Start).ToArray();

        try
        {
            await viewModel.InitializeAsync();
            if (generatedOccurrence)
            {
                await viewModel.NavigateToDateAsync(start.Date.AddDays(1));
                viewModel.SelectEvent(Assert.Single(viewModel.CalendarDays.SelectMany(day => day.Events),
                    item => item.IsGeneratedOccurrence && item.Start.Date == start.Date.AddDays(1)));
            }
            else
            {
                viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(exception!.Id)));
            }

            viewModel.EditorCalendarId = "B";
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.ThisOccurrence);

            var movedSync = await sync.SyncAsync(settings);
            var movedDiagnostics = await sync.LoadDiagnosticsAsync(settings);
            Assert.True(movedSync.Failed == 0,
                $"Synthetic single-occurrence move sync failed: {movedSync.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", movedDiagnostics.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.FailureReason}:{item.ExceptionMessage}"))}");
            var movedMaster = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id));
            Assert.Contains("EXDATE", movedMaster.RecurrenceJson, StringComparison.Ordinal);
            if (exception is not null)
            {
                Assert.DoesNotContain("remote-single-exception", api.Events["A"].Keys);
                var sourceTombstone = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(exception.Id));
                Assert.True(sourceTombstone.IsDeleted);
                Assert.False(sourceTombstone.IsDirty);
            }
            var destinationRemote = Assert.Single(api.Events["B"].Values);
            Assert.Null(destinationRemote.RecurringEventId);
            Assert.Null(destinationRemote.OriginalStartTime);
            var expectedMovedOccurrence = Assert.Single(beforeExpansion, item => item.Start.Date == start.Date.AddDays(1));
            Assert.Equal(expectedMovedOccurrence.Title, destinationRemote.Summary);
            Assert.Equal(expectedMovedOccurrence.Start.UtcTicks, destinationRemote.Start.DateTimeDateTimeOffset?.UtcTicks);
            Assert.Equal(expectedMovedOccurrence.End.UtcTicks, destinationRemote.End.DateTimeDateTimeOffset?.UtcTicks);
            var movedSourceEvents = await repository.LoadEventsAsync(rangeStart, rangeEnd, calendarIds: ["A"]);
            var movedSourceExpansion = RecurrenceExpansionService.ExpandForRange(movedSourceEvents, rangeStart, rangeEnd);
            var movedDate = start.Date.AddDays(1);
            Assert.DoesNotContain(movedSourceExpansion, item => item.Start.Date == movedDate);
            var destinationEvents = await repository.LoadEventsAsync(rangeStart, rangeEnd, calendarIds: ["B"]);
            var destinationExpansion = RecurrenceExpansionService.ExpandForRange(destinationEvents, rangeStart, rangeEnd)
                .Select(item => (item.Start, item.End, item.Title)).ToArray();
            Assert.Equal([expectedMovedOccurrence], destinationExpansion);
            if (exception is not null)
            {
                var confirmedTombstone = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(exception.Id));
                Assert.True(confirmedTombstone.IsDeleted);
                Assert.False(confirmedTombstone.IsDirty);
                Assert.NotNull(confirmedTombstone.LastSyncedAt);
                confirmedTombstone.GoogleEventId = "different-remote-exception";
                await repository.UpsertSyncedEventAsync(confirmedTombstone);
                await Assert.ThrowsAsync<InvalidOperationException>(() => viewModel.UndoLastChangeAsync());
                var unchanged = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(exception.Id));
                Assert.Equal("different-remote-exception", unchanged.GoogleEventId);
                unchanged.GoogleEventId = exception.GoogleEventId;
                await repository.UpsertSyncedEventAsync(unchanged);
            }

            Assert.True(await viewModel.UndoLastChangeAsync());
            if (exception is not null)
                Assert.Null((await repository.FindEventByIdAsync(exception.Id))?.GoogleEventId);
            if (ambiguous)
            {
                var originalStart = exception!.OriginalStart!.Value;
                var candidates = new[]
                {
                    new Event { Id = "candidate-one", OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = originalStart } },
                    new Event { Id = "candidate-two", OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = originalStart } }
                };
                api.InstanceOverride = reverse ? candidates.Reverse().ToArray() : candidates;
                api.Events["C"] = new Dictionary<string, Event>
                {
                    ["unrelated"] = new Event { Id = "unrelated", Summary = "Unrelated calendar", ETag = "unrelated-etag" }
                };
            }
            var undoSync = await sync.SyncAsync(settings);
            if (ambiguous)
            {
                Assert.True(undoSync.Failed > 0);
                var pending = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(exception!.Id));
                Assert.True(pending.IsDirty);
                Assert.Null(pending.GoogleEventId);
                Assert.DoesNotContain(api.Operations, op => op.Contains("candidate-one", StringComparison.Ordinal) || op.Contains("candidate-two", StringComparison.Ordinal));
                var unrelated = Assert.Single(api.Events["C"]).Value;
                Assert.Equal("Unrelated calendar", unrelated.Summary);
                Assert.Equal("unrelated-etag", unrelated.ETag);
                Assert.DoesNotContain(api.Operations, op => op.Contains(":C:", StringComparison.Ordinal));
                return;
            }
            var undoDiagnostics = await sync.LoadDiagnosticsAsync(settings);
            Assert.True(undoSync.Failed == 0,
                $"Synthetic single-occurrence undo sync failed: {undoSync.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", undoDiagnostics.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.FailureReason}:{item.ExceptionMessage}"))}");
            Assert.Empty(api.Events["B"]);
            Assert.DoesNotContain("EXDATE", Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id)).RecurrenceJson ?? "", StringComparison.Ordinal);
            if (exception is not null)
            {
                var restoredLocalException = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(exception.Id));
                Assert.False(restoredLocalException.IsDeleted);
                Assert.False(string.IsNullOrWhiteSpace(restoredLocalException.GoogleEventId));
                Assert.NotEqual("remote-single-exception", restoredLocalException.GoogleEventId);
                Assert.Equal(master.Id, restoredLocalException.RecurringParentId);
                Assert.DoesNotContain("remote-single-exception", api.Events["A"].Keys);
                var restoredRemoteException = Assert.Single(api.Events["A"].Values,
                    item => string.Equals(item.RecurringEventId, master.GoogleEventId, StringComparison.Ordinal));
                Assert.Equal("Synthetic edited occurrence", restoredRemoteException.Summary);
                Assert.Equal(exception.OriginalStart?.UtcTicks, restoredRemoteException.OriginalStartTime?.DateTimeDateTimeOffset?.UtcTicks);
                Assert.Equal(exception.Start.UtcTicks, restoredRemoteException.Start.DateTimeDateTimeOffset?.UtcTicks);
                Assert.Equal(exception.End.UtcTicks, restoredRemoteException.End.DateTimeDateTimeOffset?.UtcTicks);
                Assert.DoesNotContain("get:A:remote-single-exception:False", api.Operations);
            }

            var restoredEvents = await repository.LoadEventsAsync(rangeStart, rangeEnd, calendarIds: ["A"]);
            var restoredExpansion = RecurrenceExpansionService.ExpandForRange(restoredEvents, rangeStart, rangeEnd)
                .Select(item => (item.Start, item.End, item.Title)).OrderBy(item => item.Start).ToArray();
            Assert.Equal(beforeExpansion, restoredExpansion);
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Fact]
    public async Task HardDelete_WithMultipleConfirmedCreateHistory_RetainsRemoteDeleteTombstone()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var calendarEvent = new CalendarEvent
        {
            Id = "confirmed-history-event", CalendarId = "A", GoogleEventId = "latest-remote-id",
            Title = "Synthetic history", Start = DateTimeOffset.UtcNow.AddDays(1), End = DateTimeOffset.UtcNow.AddDays(1).AddHours(1)
        };
        await repository.SaveEventAsync(calendarEvent);
        await InsertCreateHistoryAsync(repository, calendarEvent, SyncCreateOperationState.Confirmed, 1);
        await InsertCreateHistoryAsync(repository, calendarEvent, SyncCreateOperationState.Confirmed, 2);

        await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [], hardDeleteIds: [calendarEvent.Id]);

        var retained = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(calendarEvent.Id));
        Assert.True(retained.IsDeleted);
        Assert.Equal(2, (await repository.LoadSyncCreateOperationsAsync(calendarEvent.Id)).Count);
        Assert.All(await repository.LoadSyncCreateOperationsAsync(calendarEvent.Id), operation =>
            Assert.Equal(SyncCreateOperationState.Confirmed, operation.State));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingOccurrenceMovedAcrossCalendars_ExcludesSourceAndUndoRestores(bool isSynced)
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        settings.SyncAfterLocalChange = false;
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9));
        var master = new CalendarEvent
        {
            Id = "saved-occurrence-master", CalendarId = "A", GoogleEventId = isSynced ? "remote-saved-master" : null,
            Title = "Saved recurring synthetic", Start = start, End = start.AddHours(1),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]", IsDirty = !isSynced
        };
        var occurrence = new CalendarEvent
        {
            Id = "saved-occurrence-exception", CalendarId = "A", GoogleEventId = isSynced ? "remote-saved-exception" : null,
            RecurringParentId = master.Id, RecurringEventId = master.GoogleEventId,
            IsRecurrenceException = true, OriginalStart = start.AddDays(1),
            Title = "Saved exception synthetic", Start = start.AddDays(1).AddHours(1), End = start.AddDays(1).AddHours(2),
            IsDirty = !isSynced
        };
        if (isSynced)
        {
            await repository.UpsertSyncedEventAsync(master);
            await repository.UpsertSyncedEventAsync(occurrence);
        }
        else
        {
            await repository.SaveEventAsync(master);
            await repository.SaveEventAsync(occurrence);
        }
        var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));

        try
        {
            await viewModel.InitializeAsync();
            viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(occurrence.Id)));
            viewModel.EditorCalendarId = "B";
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.ThisOccurrence);

            var changedMaster = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id));
            Assert.Contains("EXDATE", changedMaster.RecurrenceJson, StringComparison.Ordinal);
            var sourceException = await repository.FindEventByIdAsync(occurrence.Id);
            if (isSynced) Assert.True(sourceException!.IsDeleted);
            else Assert.Null(sourceException);
            var destination = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(viewModel.SelectedEvent!.Id));
            Assert.Equal("B", destination.CalendarId);
            Assert.False(destination.IsRecurrenceException);
            Assert.Equal(SyncCreateOperationState.PendingBinding,
                Assert.Single(await repository.LoadSyncCreateOperationsAsync(destination.Id)).State);

            Assert.True(await viewModel.UndoLastChangeAsync());
            Assert.DoesNotContain("EXDATE", (await repository.FindEventByIdAsync(master.Id))!.RecurrenceJson ?? "", StringComparison.Ordinal);
            Assert.False(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(occurrence.Id)).IsDeleted);
            Assert.Null(await repository.FindEventByIdAsync(destination.Id));
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync(destination.Id));
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Fact]
    public async Task HardDelete_WithHistoricalAndOutcomeUnknownCreate_RetainsUncertainIntent()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var calendarEvent = new CalendarEvent
        {
            Id = "uncertain-history-event", CalendarId = "A", GoogleEventId = "remote-id",
            Title = "Synthetic uncertain history", Start = DateTimeOffset.UtcNow.AddDays(1), End = DateTimeOffset.UtcNow.AddDays(1).AddHours(1)
        };
        await repository.SaveEventAsync(calendarEvent);
        await InsertCreateHistoryAsync(repository, calendarEvent, SyncCreateOperationState.Confirmed, 1);
        await InsertCreateHistoryAsync(repository, calendarEvent, SyncCreateOperationState.OutcomeUnknown, 2);

        await CalendarRepositoryAtomicWriter.SaveEventsAsync(repository, [], hardDeleteIds: [calendarEvent.Id]);

        Assert.True(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(calendarEvent.Id)).IsDeleted);
        Assert.Contains(await repository.LoadSyncCreateOperationsAsync(calendarEvent.Id), operation =>
            operation.State == SyncCreateOperationState.OutcomeUnknown);
    }

    private static async Task InsertCreateHistoryAsync(
        CalendarRepository repository,
        CalendarEvent calendarEvent,
        SyncCreateOperationState state,
        int sequence)
    {
        var now = DateTimeOffset.UtcNow.UtcTicks + sequence;
        var operationId = Guid.NewGuid().ToString("N");
        await using var connection = repository.OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sync_create_operations(
                operation_id, marker, account_binding_id, calendar_id, local_calendar_id,
                local_event_id, local_revision_utc_ticks, remote_event_id, operation_type,
                state, reason_code, payload_json, diagnostic, created_at_utc_ticks, updated_at_utc_ticks)
            VALUES($operation_id, $marker, 'synthetic-binding', 'A', 'A', $event_id,
                $revision, $remote_id, 'Create', $state, NULL, '{}', NULL, $created, $updated)
            """;
        command.Parameters.AddWithValue("$operation_id", operationId);
        command.Parameters.AddWithValue("$marker", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$event_id", calendarEvent.Id);
        command.Parameters.AddWithValue("$revision", calendarEvent.UpdatedAt.UtcTicks);
        command.Parameters.AddWithValue("$remote_id", operationId);
        command.Parameters.AddWithValue("$state", state.ToString());
        command.Parameters.AddWithValue("$created", now);
        command.Parameters.AddWithValue("$updated", now);
        await command.ExecuteNonQueryAsync();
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
            var moveDiagnostics = await sync.LoadDiagnosticsAsync(settings);
            Assert.True(result.Failed == 0, $"Synthetic series move sync failed: {result.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", moveDiagnostics.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.Title}:{item.FailureReason}:{item.ExceptionMessage}:{item.GoogleErrorMessage}"))}");

            Assert.Empty(api.Events["A"]);
            var destinationEvents = api.Events["B"].Values.ToArray();
            Assert.Equal(2, destinationEvents.Length);
            Assert.Contains(destinationEvents, item => item.Recurrence?.Any(line => line.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)) == true);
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

    [Fact]
    public async Task MoveRecurringSeries_PreservesExceptionsAndDeletedOccurrenceAcrossRetry()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var api = new CalendarMoveApi();
        var master = new CalendarEvent
        {
            Id = "series-with-cancelled-instance",
            CalendarId = "A",
            GoogleEventId = "remote-series-with-cancelled-instance",
            LastSyncedGoogleEtag = "etag-series-with-cancelled-instance",
            Title = "Series",
            Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=4\"]",
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        var movedException = new CalendarEvent
        {
            Id = "series-active-exception",
            CalendarId = "A",
            GoogleEventId = "remote-series-active-exception",
            LastSyncedGoogleEtag = "etag-series-active-exception",
            Title = "Moved occurrence",
            Start = master.Start.AddDays(1).AddHours(1),
            End = master.End.AddDays(1).AddHours(1),
            RecurringParentId = master.Id,
            RecurringEventId = master.GoogleEventId,
            OriginalStart = master.Start.AddDays(1),
            IsRecurrenceException = true,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        var deletedException = new CalendarEvent
        {
            Id = "series-deleted-exception",
            CalendarId = "A",
            GoogleEventId = "remote-series-deleted-exception",
            LastSyncedGoogleEtag = "etag-series-deleted-exception",
            Title = "Cancelled occurrence",
            Start = master.Start.AddDays(2),
            End = master.End.AddDays(2),
            RecurringParentId = master.Id,
            RecurringEventId = master.GoogleEventId,
            OriginalStart = master.Start.AddDays(2),
            IsRecurrenceException = true,
            IsDeleted = true,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        await repository.UpsertSyncedEventAsync(master);
        await repository.UpsertSyncedEventAsync(movedException);
        await repository.UpsertSyncedEventAsync(deletedException);
        var sourceRangeStart = master.Start.AddDays(-1);
        var sourceRangeEnd = master.Start.AddDays(5);
        var sourceExpanded = RecurrenceExpansionService.ExpandForRange(
            [master, movedException, deletedException], sourceRangeStart, sourceRangeEnd)
            .Select(item => (item.Start, item.End, item.Title))
            .OrderBy(item => item.Start)
            .ToArray();

        var remoteMaster = ToGoogle(master, master.GoogleEventId!, master.LastSyncedGoogleEtag!);
        remoteMaster.Recurrence = ["RRULE:FREQ=DAILY;COUNT=4"];
        var remoteMovedException = ToGoogle(movedException, movedException.GoogleEventId!, movedException.LastSyncedGoogleEtag!);
        remoteMovedException.RecurringEventId = master.GoogleEventId;
        remoteMovedException.OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = movedException.OriginalStart };
        var remoteDeletedException = ToGoogle(deletedException, deletedException.GoogleEventId!, deletedException.LastSyncedGoogleEtag!);
        remoteDeletedException.RecurringEventId = master.GoogleEventId;
        remoteDeletedException.OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = deletedException.OriginalStart };
        api.Upsert("A", remoteMaster);
        api.Upsert("A", remoteMovedException);
        api.Upsert("A", remoteDeletedException);
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        await viewModel.InitializeAsync();
        viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id)));
        viewModel.EditorCalendarId = "B";

        try
        {
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.AllEvents);
            api.FailInsertSummary = "Moved occurrence";
            var interrupted = await sync.SyncAsync(settings);
            Assert.True(interrupted.Failed > 0, "The synthetic first destination insert should fail to exercise durable retry.");

            var localAfterInterruption = await repository.LoadAllEventsAsync(includeDeleted: true);
            Assert.Contains(localAfterInterruption, item => item.CalendarId == "B" && item.IsRecurringMaster && !item.IsDeleted);
            Assert.Contains(localAfterInterruption, item => item.CalendarId == "B" && item.Title == "Moved occurrence" && !item.IsDeleted);
            Assert.DoesNotContain(localAfterInterruption, item => item.CalendarId == "B" && item.Title == "Cancelled occurrence" && !item.IsDeleted);

            var unknownOperation = Assert.Single(await repository.LoadSyncCreateOperationsAsync(),
                item => item.State == SyncCreateOperationState.OutcomeUnknown);
            var acceptedBeforeResponse = System.Text.Json.JsonSerializer.Deserialize<Event>(unknownOperation.PayloadJson,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.NotNull(acceptedBeforeResponse);
            acceptedBeforeResponse!.Id = unknownOperation.OperationId;
            acceptedBeforeResponse.ETag = "etag-recovered-after-lost-response";
            api.Upsert(unknownOperation.CalendarId!, acceptedBeforeResponse);

            var retry = await sync.SyncAsync(settings);
            var retryDiagnostics = await sync.LoadDiagnosticsAsync(settings);
            Assert.True(retry.Failed == 0,
                $"Synthetic retry after create reconciliation failed: {retry.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", retryDiagnostics.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.Title}:{item.FailureReason}:{item.ExceptionMessage}:{item.GoogleErrorMessage}"))}");
            Assert.Empty(api.Events["A"]);
            var destinationEvents = api.Events["B"].Values.ToArray();
            var destinationMaster = Assert.Single(destinationEvents, item => item.Recurrence?.Any(line => line.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)) == true);
            Assert.Contains(destinationMaster.Recurrence!, line => line.StartsWith("EXDATE", StringComparison.OrdinalIgnoreCase)
                && line.Contains("20260825T000000Z", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(destinationMaster.Recurrence!, line => line.StartsWith("EXDATE", StringComparison.OrdinalIgnoreCase)
                && line.Contains("20260826T000000Z", StringComparison.OrdinalIgnoreCase));
            Assert.Single(destinationEvents, item => item.Summary == "Moved occurrence");
            Assert.DoesNotContain(destinationEvents, item => item.Summary == "Cancelled occurrence");

            var destinationLocal = await repository.LoadEventsAsync(sourceRangeStart, sourceRangeEnd,
                calendarIds: ["B"]);
            var destinationExpanded = RecurrenceExpansionService.ExpandForRange(
                destinationLocal, sourceRangeStart, sourceRangeEnd)
                .Select(item => (item.Start, item.End, item.Title))
                .OrderBy(item => item.Start)
                .ToArray();
            Assert.Equal(sourceExpanded, destinationExpanded);

            Assert.True(await viewModel.UndoLastChangeAsync());
            var undoSync = await sync.SyncAsync(settings);
            var undoDiagnostics = await sync.LoadDiagnosticsAsync(settings);
            Assert.True(undoSync.Failed == 0,
                $"Synthetic series move undo failed: {undoSync.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", undoDiagnostics.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.Title}:{item.FailureReason}:{item.ExceptionMessage}:{item.GoogleErrorMessage}"))}");
            Assert.Empty(api.Events["B"]);
            Assert.Equal(2, api.Events["A"].Count);
            var restoredSource = await repository.LoadEventsAsync(sourceRangeStart, sourceRangeEnd,
                calendarIds: ["A"]);
            var restoredExpanded = RecurrenceExpansionService.ExpandForRange(
                restoredSource, sourceRangeStart, sourceRangeEnd)
                .Select(item => (item.Start, item.End, item.Title))
                .OrderBy(item => item.Start)
                .ToArray();
            Assert.Equal(sourceExpanded, restoredExpanded);
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
            await viewModel.FlushDisplayMonthPersistenceAsync();
        }
    }

    [Fact]
    public async Task LoadSeriesEventsAsync_CalendarScopePreventsRemoteIdCollisionAcrossCalendars()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "local-exception-A", CalendarId = "A", RecurringParentId = "local-master-A",
            RecurringEventId = "same-remote-id", IsRecurrenceException = true
        });
        await repository.SaveEventAsync(new CalendarEvent
        {
            Id = "local-exception-B", CalendarId = "B", RecurringParentId = "local-master-B",
            RecurringEventId = "same-remote-id", IsRecurrenceException = true
        });

        var events = await repository.LoadSeriesEventsAsync("local-master-A", "same-remote-id", "A");

        Assert.Equal(["local-exception-A"], events.Select(item => item.Id));
    }

    [Fact]
    public async Task MoveRecurringSeriesWithException_RejectsConcurrentStartChangeWithoutMutation()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var master = new CalendarEvent
        {
            Id = "series-anchor-guard", CalendarId = "A", GoogleEventId = "remote-series-anchor-guard",
            LastSyncedGoogleEtag = "etag-anchor-guard", Title = "Anchored series",
            Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]",
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        var exception = new CalendarEvent
        {
            Id = "series-anchor-exception", CalendarId = "A", GoogleEventId = "remote-series-anchor-exception",
            LastSyncedGoogleEtag = "etag-anchor-exception", Title = "Override",
            Start = master.Start.AddDays(1).AddHours(1), End = master.End.AddDays(1).AddHours(1),
            RecurringParentId = master.Id, RecurringEventId = master.GoogleEventId,
            OriginalStart = master.Start.AddDays(1), IsRecurrenceException = true,
            LastSyncedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        await repository.UpsertSyncedEventAsync(master);
        await repository.UpsertSyncedEventAsync(exception);
        var api = new CalendarMoveApi();
        api.Upsert("A", ToGoogle(master, master.GoogleEventId!, master.LastSyncedGoogleEtag!));
        var remoteMaster = api.Events["A"][master.GoogleEventId!];
        remoteMaster.Recurrence = ["RRULE:FREQ=DAILY;COUNT=3"];
        var remoteException = ToGoogle(exception, exception.GoogleEventId!, exception.LastSyncedGoogleEtag!);
        remoteException.RecurringEventId = master.GoogleEventId;
        remoteException.OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = exception.OriginalStart };
        api.Upsert("A", remoteException);
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        await viewModel.InitializeAsync();
        viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id)));
        viewModel.EditorCalendarId = "B";
        viewModel.StartDate = viewModel.StartDate.AddDays(1);
        viewModel.EndDate = viewModel.EndDate.AddDays(1);

        try
        {
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.AllEvents);

            Assert.Contains("元カレンダーに保存したまま", viewModel.Status, StringComparison.Ordinal);
            Assert.Equal("A", (await repository.FindEventByIdAsync(master.Id))!.CalendarId);
            Assert.Equal("A", (await repository.FindEventByIdAsync(exception.Id))!.CalendarId);
            Assert.Empty(await repository.LoadSyncCreateOperationsAsync());
            Assert.Empty(api.Events["B"]);
            Assert.Equal(2, api.Events["A"].Count);
        }
        finally
        {
            await viewModel.StopAndDrainForShutdownAsync();
        }
    }

    [Fact]
    public void MoveRecurringSeriesWithException_PreservesDateAndDstRecurrenceSets()
    {
        var allDay = new CalendarEvent
        {
            Id = "all-day-series", Title = "All day", IsAllDay = true,
            Start = new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=4\",\"EXDATE;VALUE=DATE:20260511\"]"
        };
        var allDayMoved = new CalendarEvent
        {
            Id = allDay.Id, Title = allDay.Title, IsAllDay = true,
            Start = allDay.Start, End = allDay.End, RecurrenceJson = allDay.RecurrenceJson
        };
        allDayMoved.RecurrenceJson = RecurrenceRuleHelper.AddExDate(
            allDayMoved.RecurrenceJson, new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero), true);
        var allDayLines = RecurrenceRuleHelper.ParseLines(allDayMoved.RecurrenceJson);
        Assert.Contains("RRULE:FREQ=DAILY;COUNT=4", allDayLines);
        Assert.Contains("EXDATE;VALUE=DATE:20260511,20260512", allDayLines);
        var allDayDates = RecurrenceExpansionService.ExpandForRange([allDayMoved],
                new DateTimeOffset(2026, 5, 9, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 5, 22, 0, 0, 0, TimeSpan.Zero))
            .Select(value => value.Start.Date).ToArray();
        Assert.DoesNotContain(new DateTime(2026, 5, 11), allDayDates);
        Assert.DoesNotContain(new DateTime(2026, 5, 12), allDayDates);

        var dst = new CalendarEvent
        {
            Id = "dst-series", Title = "DST", StartTimeZoneId = "America/New_York", EndTimeZoneId = "America/New_York",
            Start = new DateTimeOffset(2026, 3, 7, 9, 0, 0, TimeSpan.FromHours(-5)),
            End = new DateTimeOffset(2026, 3, 7, 10, 0, 0, TimeSpan.FromHours(-5)),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;UNTIL=20260311T130000Z\",\"RDATE:20260312T130000Z\",\"EXDATE;TZID=America/New_York:20260308T090000\"]"
        };
        dst.RecurrenceJson = RecurrenceRuleHelper.AddExDate(dst.RecurrenceJson,
            new DateTimeOffset(2026, 3, 9, 9, 0, 0, TimeSpan.FromHours(-4)), false);
        var recurrenceWithExceptionDate = dst.RecurrenceJson;
        dst.RecurrenceJson = RecurrenceRuleHelper.AddExDate(dst.RecurrenceJson,
            new DateTimeOffset(2026, 3, 9, 9, 0, 0, TimeSpan.FromHours(-4)), false);
        Assert.Equal(recurrenceWithExceptionDate, dst.RecurrenceJson);
        var dstLines = RecurrenceRuleHelper.ParseLines(dst.RecurrenceJson);
        Assert.Contains("RRULE:FREQ=DAILY;UNTIL=20260311T130000Z", dstLines);
        Assert.Contains("RDATE:20260312T130000Z", dstLines);
        Assert.Contains("EXDATE;TZID=America/New_York:20260308T090000,20260309T090000", dstLines);
        var splitExDates = "[\"RRULE:FREQ=DAILY;COUNT=4\",\"EXDATE;TZID=America/New_York:20260308T090000\",\"EXDATE;TZID=America/New_York:20260309T090000\"]";
        Assert.Equal(splitExDates, RecurrenceRuleHelper.AddExDate(splitExDates,
            new DateTimeOffset(2026, 3, 9, 9, 0, 0, TimeSpan.FromHours(-4)), false));
        var dstOccurrences = RecurrenceExpansionService.ExpandForRange([dst],
                new DateTimeOffset(2026, 3, 6, 0, 0, 0, TimeSpan.FromHours(-5)),
                new DateTimeOffset(2026, 3, 14, 0, 0, 0, TimeSpan.FromHours(-4)))
            .ToArray();
        Assert.DoesNotContain(dstOccurrences, value => value.Start.DateTime == new DateTime(2026, 3, 8, 9, 0, 0));
        Assert.DoesNotContain(dstOccurrences, value => value.Start.DateTime == new DateTime(2026, 3, 9, 9, 0, 0));
        Assert.Contains(dstOccurrences, value => value.Start.DateTime == new DateTime(2026, 3, 12, 9, 0, 0));
    }

    [Fact]
    public async Task MoveUnsyncedRecurringSeriesWithException_CreatesDestinationMasterAndUndoRestoresSchedule()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, $"{Guid.NewGuid():N}.db"));
        await repository.InitializeAsync();
        var settings = CreateSettings();
        await repository.SaveSettingsAsync(settings);
        var master = new CalendarEvent
        {
            Id = "unsynced-series-master", CalendarId = "A", Title = "Local series",
            Start = new DateTimeOffset(2026, 8, 24, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 8, 24, 10, 0, 0, TimeSpan.FromHours(9)),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]", IsDirty = true
        };
        var exception = new CalendarEvent
        {
            Id = "unsynced-series-exception", CalendarId = "A", Title = "Local override",
            Start = master.Start.AddDays(1).AddHours(1), End = master.End.AddDays(1).AddHours(1),
            RecurringParentId = master.Id, OriginalStart = master.Start.AddDays(1),
            IsRecurrenceException = true, IsDirty = true
        };
        await repository.SaveEventAsync(master);
        await repository.SaveEventAsync(exception);
        var rangeStart = master.Start.AddDays(-1);
        var rangeEnd = master.Start.AddDays(5);
        var expected = RecurrenceExpansionService.ExpandForRange([master, exception], rangeStart, rangeEnd)
            .Select(item => (item.Start, item.End, item.Title)).OrderBy(item => item.Start).ToArray();
        var api = new CalendarMoveApi();
        var sync = new GoogleCalendarSyncService(repository, api);
        var viewModel = new MainViewModel(repository, sync);
        await viewModel.InitializeAsync();
        viewModel.SelectEvent(Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id)));
        viewModel.EditorCalendarId = "B";

        try
        {
            await viewModel.SaveCurrentEventAsync(RecurrenceEditScope.AllEvents);
            Assert.Equal(2, (await repository.LoadSyncCreateOperationsAsync()).Count);
            var moved = await sync.SyncAsync(settings);
            var movedDiagnostics = await sync.LoadDiagnosticsAsync(settings);
            Assert.True(moved.Failed == 0,
                $"Unsynced series move failed: {moved.Message}; API={string.Join(",", api.Operations)}; {string.Join(" | ", movedDiagnostics.Failures.Select(item => $"{item.LocalId}:{item.CalendarId}:{item.Operation}:{item.Direction}:{item.FailureCategory}:{item.Title}:{item.FailureReason}:{item.ExceptionMessage}:{item.GoogleErrorMessage}"))}");
            Assert.Empty(api.Events["A"]);
            Assert.Equal(2, api.Events["B"].Count);
            var movedEvents = await repository.LoadEventsAsync(rangeStart, rangeEnd, calendarIds: ["B"]);
            var actual = RecurrenceExpansionService.ExpandForRange(movedEvents, rangeStart, rangeEnd)
                .Select(item => (item.Start, item.End, item.Title)).OrderBy(item => item.Start).ToArray();
            Assert.Equal(expected, actual);

            Assert.True(await viewModel.UndoLastChangeAsync());
            var undo = await sync.SyncAsync(settings);
            Assert.Equal(0, undo.Failed);
            Assert.Empty(api.Events["B"]);
            Assert.Equal(2, api.Events["A"].Count);
            var restoredEvents = await repository.LoadEventsAsync(rangeStart, rangeEnd, calendarIds: ["A"]);
            var restoredException = Assert.Single(restoredEvents, item => item.IsRecurrenceException && !item.IsDeleted);
            Assert.Equal(master.Id, restoredException.RecurringParentId);
            var restoredMaster = Assert.IsType<CalendarEvent>(await repository.FindEventByIdAsync(master.Id));
            Assert.Contains(api.Events["A"].Values, item => string.Equals(
                item.RecurringEventId,
                restoredMaster.GoogleEventId,
                StringComparison.Ordinal));
            var restored = RecurrenceExpansionService.ExpandForRange(restoredEvents, rangeStart, rangeEnd)
                .Select(item => (item.Start, item.End, item.Title)).OrderBy(item => item.Start).ToArray();
            Assert.Equal(expected, restored);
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
        public IReadOnlyList<Event>? InstanceOverride { get; set; }
        private int _nextId;
        private int _nextEtag;

        public Dictionary<string, Dictionary<string, Event>> Events { get; } = new(StringComparer.Ordinal)
        {
            ["A"] = new(StringComparer.Ordinal),
            ["B"] = new(StringComparer.Ordinal)
        };
        public List<string> Operations { get; } = [];
        public string? FailInsertSummary { get; set; }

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
            if (string.Equals(FailInsertSummary, googleEvent.Summary, StringComparison.Ordinal))
            {
                FailInsertSummary = null;
                throw new IOException("Synthetic destination insert failure.");
            }
            if (string.IsNullOrWhiteSpace(googleEvent.Id)) googleEvent.Id = $"created-{++_nextId}";
            else _nextId++;
            googleEvent.ETag = $"etag-{++_nextEtag}";
            Events[calendarId][googleEvent.Id] = googleEvent;
            return Task.FromResult(googleEvent);
        }

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            Operations.Add($"update:{calendarId}:{eventId}");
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
            DeleteRemoteEventAndInstances(calendarId, eventId);
            return Task.CompletedTask;
        }

        public Task DeleteEventConditionallyAsync(string calendarId, string eventId, string etag, CancellationToken cancellationToken = default)
        {
            Operations.Add($"delete-if-match:{calendarId}:{eventId}:{etag}:{Events[calendarId].ContainsKey(eventId)}");
            if (!Events[calendarId].TryGetValue(eventId, out var current))
                throw new KeyNotFoundException(eventId);
            if (!string.Equals(current.ETag, etag, StringComparison.Ordinal))
                throw new InvalidOperationException("Synthetic ETag precondition failed.");
            DeleteRemoteEventAndInstances(calendarId, eventId);
            return Task.CompletedTask;
        }

        private void DeleteRemoteEventAndInstances(string calendarId, string eventId)
        {
            Events[calendarId].Remove(eventId);
            foreach (var childId in Events[calendarId].Values
                .Where(item => string.Equals(item.RecurringEventId, eventId, StringComparison.Ordinal))
                .Select(item => item.Id)
                .ToArray())
            {
                Events[calendarId].Remove(childId);
            }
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
            CancellationToken cancellationToken = default)
        {
            if (InstanceOverride is not null) return Task.FromResult(InstanceOverride);
            if (!Events[calendarId].TryGetValue(recurringEventId, out var remoteMaster))
            {
                return Task.FromResult<IReadOnlyList<Event>>([]);
            }

            var localMaster = GoogleEventMapper.FromGoogleEvent(remoteMaster, calendarId);
            var targetOriginalStart = timeMin + TimeSpan.FromTicks((timeMax - timeMin).Ticks / 2);
            var occurrences = RecurrenceExpansionService.ExpandForRange(
                [localMaster], timeMin.AddDays(-1), timeMax.AddDays(1));
            var instances = occurrences
                .Where(item => item.Start.UtcTicks == targetOriginalStart.UtcTicks)
                .Select(item =>
                {
                    var instance = ToGoogle(item, $"{recurringEventId}-instance-{item.Start.UtcTicks}", $"instance-etag-{++_nextEtag}");
                    instance.RecurringEventId = recurringEventId;
                    instance.OriginalStartTime = new EventDateTime { DateTimeDateTimeOffset = item.Start, TimeZone = item.StartTimeZoneId };
                    Events[calendarId][instance.Id] = instance;
                    return instance;
                })
                .ToArray();
            return Task.FromResult<IReadOnlyList<Event>>(instances);
        }
    }
}
