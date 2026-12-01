using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Google.Apis.Calendar.v3.Data;
using Microsoft.Data.Sqlite;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class GoogleCalendarBindingGuardTests
{
    [Theory]
    [InlineData(false, GoogleCalendarBindingIssue.ConfirmationRequired)]
    [InlineData(true, GoogleCalendarBindingIssue.Mismatch)]
    public async Task SyncAsync_UnconfirmedOrDifferentPrimaryStopsBeforeEventOperations(bool useDifferentBinding, GoogleCalendarBindingIssue expectedIssue)
    {
        var (directory, repository, settings) = await CreateFixtureAsync();
        var api = new FakeGoogleCalendarApi("new-owner@example.test");
        try
        {
            await repository.SaveEventAsync(CreateDirtyEvent());
            await repository.SaveSyncTokenAsync("work-calendar", "preserve-token");
            if (useDifferentBinding)
            {
                settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                    Guid.NewGuid().ToString("N"), "old-owner@example.test", DateTimeOffset.UtcNow);
            }

            var exception = await Assert.ThrowsAsync<GoogleCalendarBindingException>(
                () => new GoogleCalendarSyncEngine(repository, api).SyncAsync(settings));

            Assert.Equal(expectedIssue, exception.Issue);
            Assert.Equal(0, api.Client.EventOperationCount);
            Assert.Equal("preserve-token", await repository.GetSyncTokenAsync("work-calendar"));
            Assert.True((await repository.FindEventByIdAsync("binding-event"))!.IsDirty);
        }
        finally
        {
            await DeleteFixtureAsync(directory, settings.OAuthClientJsonPath!);
        }
    }

    [Fact]
    public async Task SyncAsync_ConfirmedPrimaryUsesTheSameClientForGuardAndEventSync()
    {
        var (directory, repository, settings) = await CreateFixtureAsync();
        var api = new FakeGoogleCalendarApi("owner@example.test");
        try
        {
            await repository.SaveEventAsync(CreateDirtyEvent(isDirty: false));
            await repository.SaveSyncTokenAsync("work-calendar", "before-sync");
            settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow);

            var result = await new GoogleCalendarSyncEngine(repository, api).SyncAsync(settings);

            Assert.Equal(0, result.Failed);
            Assert.True(api.Client.EventOperationCount > 0);
            Assert.NotEqual("before-sync", await repository.GetSyncTokenAsync("work-calendar"));
        }
        finally
        {
            await DeleteFixtureAsync(directory, settings.OAuthClientJsonPath!);
        }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("primary", true)]
    [InlineData("owner@example.test", false)]
    public async Task SyncAsync_UnverifiablePrimaryStopsBeforeEventOperations(string primaryId, bool isPrimary)
    {
        var (directory, repository, settings) = await CreateFixtureAsync();
        var api = new FakeGoogleCalendarApi("owner@example.test");
        api.Client.PrimaryCalendar = new GoogleCalendarInfo(primaryId, "Synthetic primary", IsPrimary: isPrimary);
        try
        {
            await repository.SaveEventAsync(CreateDirtyEvent());
            await repository.SaveSyncTokenAsync("work-calendar", "preserve-token");
            settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<GoogleCalendarBindingException>(
                () => new GoogleCalendarSyncEngine(repository, api).SyncAsync(settings));

            Assert.Equal(GoogleCalendarBindingIssue.Unverifiable, exception.Issue);
            Assert.Equal(0, api.Client.EventOperationCount);
            Assert.Equal("preserve-token", await repository.GetSyncTokenAsync("work-calendar"));
            Assert.True((await repository.FindEventByIdAsync("binding-event"))!.IsDirty);
        }
        finally
        {
            await DeleteFixtureAsync(directory, settings.OAuthClientJsonPath!);
        }
    }

    [Fact]
    public async Task SyncAsync_PrimaryLookupFailureStopsBeforeEventOperations()
    {
        var (directory, repository, settings) = await CreateFixtureAsync();
        var api = new FakeGoogleCalendarApi("owner@example.test");
        api.Client.PrimaryLookupException = new IOException("synthetic primary lookup failure");
        try
        {
            await repository.SaveEventAsync(CreateDirtyEvent());
            await repository.SaveSyncTokenAsync("work-calendar", "preserve-token");
            settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<GoogleCalendarBindingException>(
                () => new GoogleCalendarSyncEngine(repository, api).SyncAsync(settings));

            Assert.Equal(GoogleCalendarBindingIssue.Unverifiable, exception.Issue);
            Assert.Equal(0, api.Client.EventOperationCount);
            Assert.Equal("preserve-token", await repository.GetSyncTokenAsync("work-calendar"));
            Assert.True((await repository.FindEventByIdAsync("binding-event"))!.IsDirty);
        }
        finally
        {
            await DeleteFixtureAsync(directory, settings.OAuthClientJsonPath!);
        }
    }

    [Fact]
    public async Task SyncAndPreview_AmbiguousUnlinkedDirtyEventHoldsCalendarAndPreservesToken()
    {
        var (directory, repository, settings) = await CreateFixtureAsync();
        var api = new FakeGoogleCalendarApi("owner@example.test");
        try
        {
            await repository.SaveEventAsync(CreateDirtyEvent());
            await repository.SaveSyncTokenAsync("work-calendar", "preserve-token");
            settings.GoogleCalendarSyncBinding = new GoogleCalendarSyncBinding(
                Guid.NewGuid().ToString("N"), "owner@example.test", DateTimeOffset.UtcNow);
            var engine = new GoogleCalendarSyncEngine(repository, api);

            var result = await engine.SyncAsync(settings);
            var preview = await engine.PreviewAsync(settings);

            Assert.Equal(1, result.Failed);
            Assert.Equal(0, result.Pushed);
            Assert.Equal(0, result.Pulled);
            Assert.Equal(0, api.Client.EventOperationCount);
            Assert.Equal("preserve-token", await repository.GetSyncTokenAsync("work-calendar"));
            Assert.True((await repository.FindEventByIdAsync("binding-event"))!.IsDirty);
            Assert.Contains(preview.ErrorItems, item => item.Kind == "held" && item.Title == "新規登録の確認待ち");
            var diagnostics = await engine.LoadDiagnosticsAsync(settings);
            Assert.Contains(diagnostics.Failures, item => item.FailureCategory == "AmbiguousCreate");
        }
        finally
        {
            await DeleteFixtureAsync(directory, settings.OAuthClientJsonPath!);
        }
    }

    private static CalendarEvent CreateDirtyEvent(bool isDirty = true) => new()
    {
        Id = "binding-event",
        CalendarId = "work-calendar",
        Title = "Synthetic event",
        Start = DateTimeOffset.UtcNow.AddDays(1),
        End = DateTimeOffset.UtcNow.AddDays(1).AddHours(1),
        IsDirty = isDirty
    };

    private static async Task<(string Directory, CalendarRepository Repository, AppSettings Settings)> CreateFixtureAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"calendar-binding-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        var oauthPath = Path.Combine(directory, "oauth.json");
        await File.WriteAllTextAsync(oauthPath, "synthetic");
        var repository = new CalendarRepository(databasePath);
        await repository.InitializeAsync();
        var settings = new AppSettings
        {
            OAuthClientJsonPath = oauthPath,
            ActiveCalendarId = "work-calendar",
            VisibleCalendarIds = ["work-calendar"]
        };
        return (directory, repository, settings);
    }

    private static async Task DeleteFixtureAsync(string directory, string oauthPath)
    {
        SqliteConnection.ClearAllPools();
        if (File.Exists(oauthPath)) File.Delete(oauthPath);
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        await Task.CompletedTask;
    }

    private sealed class FakeGoogleCalendarApi(string primaryCalendarId) : IGoogleCalendarApi
    {
        public FakeGoogleCalendarClient Client { get; } = new(primaryCalendarId);

        public Task<IGoogleCalendarClient> CreateClientAsync(string clientJsonPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IGoogleCalendarClient>(Client);
        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(DefaultEventColorPalette.All);
        public Task ClearTokensAsync() => Task.CompletedTask;
    }

    private sealed class FakeGoogleCalendarClient(string primaryCalendarId) : IGoogleCalendarClient
    {
        private int _eventOperationCount;
        public int EventOperationCount => Volatile.Read(ref _eventOperationCount);
        public GoogleCalendarInfo PrimaryCalendar { get; set; } = new(primaryCalendarId, "Synthetic primary", IsPrimary: true);
        public Exception? PrimaryLookupException { get; set; }

        public Task<GoogleCalendarInfo> GetPrimaryCalendarAsync(CancellationToken cancellationToken = default) =>
            PrimaryLookupException is { } exception
                ? Task.FromException<GoogleCalendarInfo>(exception)
                : Task.FromResult(PrimaryCalendar);
        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>([new("work-calendar", "Synthetic work")]);
        public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _eventOperationCount);
            return Task.FromResult(new GoogleEventPage([], null, "after-sync"));
        }
        public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _eventOperationCount);
            throw new NotSupportedException();
        }
        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _eventOperationCount);
            throw new NotSupportedException();
        }
        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _eventOperationCount);
            throw new NotSupportedException();
        }
        public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _eventOperationCount);
            throw new NotSupportedException();
        }
        public Task<IReadOnlyList<Event>> ListInstancesAsync(string calendarId, string recurringEventId, DateTimeOffset timeMin,
            DateTimeOffset timeMax, bool showDeleted, int maxResults, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _eventOperationCount);
            return Task.FromResult<IReadOnlyList<Event>>([]);
        }
    }
}
