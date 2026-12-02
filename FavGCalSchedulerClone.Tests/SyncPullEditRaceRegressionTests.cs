using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
#if CORE_RUNTIME_TESTS
using GoogleCalendarSyncService = FavGCalSchedulerClone.App.Services.GoogleCalendarSyncEngine;
#endif
using Google.Apis.Calendar.v3.Data;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Tests;

public sealed class SyncPullEditRaceRegressionTests : IDisposable
{
    private readonly TestTempDirectory _tempFiles = new("renewal-sync-pull-race");

    public void Dispose() => _tempFiles.Dispose();

    [Fact]
    public async Task PullAsync_PreservesEditQueuedAfterOlderReadBeforeRemoteWrite()
    {
        var repository = await CreateRepositoryAsync();
        var local = new CalendarEvent
        {
            Id = "direct-pull-race",
            CalendarId = "primary",
            GoogleEventId = "remote-direct-pull-race",
            LastSyncedGoogleEtag = "etag-1",
            Title = "Original",
            Start = new DateTimeOffset(2026, 9, 10, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 9, 10, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);
        await repository.SaveSyncTokenAsync("primary", "old-token");

        await repository.EnterEventMutationAsync();
        try
        {
            var queuedWaiterCount = 0;
            var bothMutationsQueued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            repository.EventMutationWaitQueuedForTest = () =>
            {
                if (Interlocked.Increment(ref queuedWaiterCount) == 2)
                    bothMutationsQueued.TrySetResult();
            };
            var edited = (await repository.FindEventByIdAsync(local.Id))!;
            edited.Title = "Local edit queued before remote write";
            edited.IsDirty = true;
            var saveTask = repository.SaveEventAsync(edited);
            Assert.False(saveTask.IsCompleted);

            var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var continueList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var api = new PausingGoogleCalendarApi(
                new Event
                {
                    Id = local.GoogleEventId,
                    ETag = "etag-2",
                    Summary = "Remote changed",
                    Status = "confirmed",
                    Start = new EventDateTime { DateTimeDateTimeOffset = local.Start },
                    End = new EventDateTime { DateTimeDateTimeOffset = local.End }
                },
                listStarted,
                continueList);
            var oauthPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(oauthPath, "{}");
            try
            {
                var settings = new AppSettings
                {
                    OAuthClientJsonPath = oauthPath,
                    ActiveCalendarId = "primary",
                    VisibleCalendarIds = ["primary"],
                    GoogleCalendarSyncBinding = CreateBinding(),
                    SyncConflictPolicy = SyncConflictPolicy.PreferGoogle
                };
                var pullTask = new GoogleCalendarSyncService(repository, api).PullAsync(settings);
                await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                continueList.TrySetResult();
                await bothMutationsQueued.Task.WaitAsync(TimeSpan.FromSeconds(5));

                repository.ExitEventMutation();
                await saveTask;
                var pulled = await pullTask;

                var stored = (await repository.FindEventByIdAsync(local.Id))!;
                Assert.Equal("Local edit queued before remote write", stored.Title);
                Assert.True(stored.IsDirty);
                Assert.Equal("etag-1", stored.LastSyncedGoogleEtag);
                Assert.Equal(0, pulled);
                Assert.Equal("old-token", await repository.GetSyncTokenAsync("primary"));
            }
            finally
            {
                continueList.TrySetResult();
                File.Delete(oauthPath);
            }
        }
        finally
        {
            try
            {
                repository.ExitEventMutation();
            }
            catch (SemaphoreFullException)
            {
                // The test releases the gate before awaiting the queued mutations.
            }
        }
    }

    [Fact]
    public async Task SyncAsync_PreservesLocalEditMadeAfterPullPlanSnapshot()
    {
        var repository = await CreateRepositoryAsync();
        var local = new CalendarEvent
        {
            Id = "pull-race",
            CalendarId = "primary",
            GoogleEventId = "remote-pull-race",
            LastSyncedGoogleEtag = "etag-1",
            Title = "Original",
            Start = new DateTimeOffset(2026, 9, 10, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 9, 10, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);

        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new PausingGoogleCalendarApi(
            new Event
            {
                Id = local.GoogleEventId,
                ETag = "etag-2",
                Summary = "Remote changed",
                Status = "confirmed",
                Start = new EventDateTime { DateTimeDateTimeOffset = local.Start },
                End = new EventDateTime { DateTimeDateTimeOffset = local.End }
            },
            listStarted,
            continueList);
        var oauthPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(oauthPath, "{}");
        var settings = new AppSettings
        {
            OAuthClientJsonPath = oauthPath,
            ActiveCalendarId = "primary",
            VisibleCalendarIds = ["primary"],
            GoogleCalendarSyncBinding = CreateBinding(),
            SyncConflictPolicy = SyncConflictPolicy.SkipLocalDirty
        };

        try
        {
            var service = new GoogleCalendarSyncService(repository, api);
            var syncTask = service.SyncAsync(settings);
            await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var edited = (await repository.FindEventByIdAsync(local.Id))!;
            edited.Title = "Local edit during pull";
            edited.IsDirty = true;
            await repository.SaveEventAsync(edited);

            continueList.TrySetResult();
            var result = await syncTask;

            var stored = (await repository.FindEventByIdAsync(local.Id))!;
            Assert.Equal("Local edit during pull", stored.Title);
            Assert.True(stored.IsDirty);
            Assert.Equal("etag-1", stored.LastSyncedGoogleEtag);
            Assert.Equal(0, result.Pulled);
            Assert.Equal(1, result.Skipped);
            Assert.Equal(1, result.Conflicts);
            Assert.Null(await repository.GetSyncTokenAsync("primary"));
        }
        finally
        {
            continueList.TrySetResult();
            File.Delete(oauthPath);
        }
    }

    [Fact]
    public async Task SyncAsync_LocalEditAfterUnchangedPullSnapshot_IsSkippedWithoutFalseConflict()
    {
        var repository = await CreateRepositoryAsync();
        var local = new CalendarEvent
        {
            Id = "unchanged-pull-race",
            CalendarId = "primary",
            GoogleEventId = "remote-unchanged-pull-race",
            LastSyncedGoogleEtag = "etag-1",
            Title = "Original",
            Start = new DateTimeOffset(2026, 9, 10, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 9, 10, 10, 0, 0, TimeSpan.FromHours(9)),
            IsDirty = false
        };
        await repository.UpsertSyncedEventAsync(local);

        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new PausingGoogleCalendarApi(
            new Event
            {
                Id = local.GoogleEventId,
                ETag = "etag-1",
                Summary = local.Title,
                Status = "confirmed",
                Start = new EventDateTime { DateTimeDateTimeOffset = local.Start },
                End = new EventDateTime { DateTimeDateTimeOffset = local.End }
            },
            listStarted,
            continueList);
        var oauthPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(oauthPath, "{}");
        var settings = new AppSettings
        {
            OAuthClientJsonPath = oauthPath,
            ActiveCalendarId = "primary",
            VisibleCalendarIds = ["primary"],
            GoogleCalendarSyncBinding = CreateBinding(),
            SyncConflictPolicy = SyncConflictPolicy.SkipLocalDirty
        };

        try
        {
            var service = new GoogleCalendarSyncService(repository, api);
            var syncTask = service.SyncAsync(settings);
            await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var edited = (await repository.FindEventByIdAsync(local.Id))!;
            edited.Title = "Local edit while unchanged pull is pending";
            edited.IsDirty = true;
            await repository.SaveEventAsync(edited);

            continueList.TrySetResult();
            var result = await syncTask;

            var stored = (await repository.FindEventByIdAsync(local.Id))!;
            Assert.Equal("Local edit while unchanged pull is pending", stored.Title);
            Assert.True(stored.IsDirty);
            Assert.Equal("etag-1", stored.LastSyncedGoogleEtag);
            Assert.Equal(0, result.Pulled);
            Assert.Equal(1, result.Skipped);
            Assert.Equal(0, result.Conflicts);
            Assert.Null(await repository.GetSyncTokenAsync("primary"));
        }
        finally
        {
            continueList.TrySetResult();
            File.Delete(oauthPath);
        }
    }

    private async Task<CalendarRepository> CreateRepositoryAsync()
    {
        var dbPath = Path.Combine(_tempFiles.RootPath, $"{Guid.NewGuid():N}.db");
        var repository = new CalendarRepository(dbPath);
        await repository.InitializeAsync();
        return repository;
    }

    private static GoogleCalendarSyncBinding CreateBinding() =>
        new(Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow);

    private sealed class PausingGoogleCalendarApi : IGoogleCalendarApi, IGoogleCalendarClient
    {
        private readonly Event _remoteEvent;
        private readonly TaskCompletionSource _listStarted;
        private readonly TaskCompletionSource _continueList;

        public PausingGoogleCalendarApi(
            Event remoteEvent,
            TaskCompletionSource listStarted,
            TaskCompletionSource continueList)
        {
            _remoteEvent = remoteEvent;
            _listStarted = listStarted;
            _continueList = continueList;
        }

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default)
            => Task.FromResult<IGoogleCalendarClient>(this);

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(new Dictionary<string, EventDisplayColors>());

        public Task ClearTokensAsync() => Task.CompletedTask;

        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>([new GoogleCalendarInfo("owner@example.test", "Primary", IsPrimary: true)]);

        public Task<GoogleCalendarInfo> GetPrimaryCalendarAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new GoogleCalendarInfo("owner@example.test", "Primary", IsPrimary: true));

        public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
            => Task.FromResult(_remoteEvent);

        public async Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default)
        {
            _listStarted.TrySetResult();
            await _continueList.Task.WaitAsync(cancellationToken);
            return new GoogleEventPage([_remoteEvent], null, "next-token");
        }

        public Task<IReadOnlyList<Event>> ListInstancesAsync(
            string calendarId,
            string recurringEventId,
            DateTimeOffset timeMin,
            DateTimeOffset timeMax,
            bool showDeleted,
            int maxResults,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Event>>([]);
    }
}
