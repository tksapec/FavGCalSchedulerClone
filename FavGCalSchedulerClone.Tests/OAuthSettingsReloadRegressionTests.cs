using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using FavGCalSchedulerClone.App.ViewModels;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Tests;

public sealed class OAuthSettingsReloadRegressionTests
{
    [Fact]
    public async Task SaveApplicationSettingsAsync_WhenOAuthPathChanges_ReloadsAvailableCalendarsAfterPersistence()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, "calendar.db");
        var oauthPath = Path.Combine(directory, "client.json");
        await File.WriteAllTextAsync(oauthPath, "synthetic client fixture");
        CalendarRepository? repository = null;
        try
        {
            repository = new CalendarRepository(databasePath);
            await repository.InitializeAsync();
            var api = new PersistenceObservingCalendarApi(repository);
            var viewModel = new MainViewModel(repository, new GoogleCalendarSyncService(repository, api));
            await viewModel.InitializeAsync();
            viewModel.AvailableCalendars.Add(new GoogleCalendarSelectionItem
            {
                Id = "stale-calendar",
                Summary = "Stale",
                IsSelected = false
            });
            Assert.Contains(viewModel.AvailableCalendars, item => item.Id == "stale-calendar");

            var changed = viewModel.CreateSettingsSnapshot();
            changed.OAuthClientJsonPath = oauthPath;

            await viewModel.SaveApplicationSettingsAsync(changed);

            Assert.DoesNotContain(viewModel.AvailableCalendars, item => item.Id == "stale-calendar");
            Assert.Contains(viewModel.AvailableCalendars, item => item.Id == "refreshed-calendar");
            Assert.Equal(changed.OAuthClientJsonPath, viewModel.OAuthClientJsonPath);
            var reload = Assert.Single(api.ReloadRequests);
            Assert.Equal(oauthPath, reload.ClientJsonPath);
            Assert.Equal(oauthPath, reload.PersistedOAuthClientJsonPath);
        }
        finally
        {
            if (repository is not null)
            {
                // Initialize/refresh can leave delayed calendar prefetch work alive after
                // the assertion completes. Maintenance waits for current connections and
                // prevents that abandoned ViewModel from opening the temp database again.
                await repository.BeginMaintenanceAsync();
            }

            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class PersistenceObservingCalendarApi(CalendarRepository repository) : IGoogleCalendarApi
    {
        public List<(string ClientJsonPath, string? PersistedOAuthClientJsonPath)> ReloadRequests { get; } = [];

        public async Task<IGoogleCalendarClient> CreateClientAsync(
            string clientJsonPath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var persisted = await repository.LoadSettingsAsync();
            ReloadRequests.Add((clientJsonPath, persisted.OAuthClientJsonPath));
            return new CalendarListClient();
        }

        public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, EventDisplayColors>>(
                new Dictionary<string, EventDisplayColors>(StringComparer.Ordinal));

        public Task ClearTokensAsync() => Task.CompletedTask;

        private sealed class CalendarListClient : IGoogleCalendarClient
        {
            public string? OAuthClientId => "synthetic-client-id";

            public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>(
                    [new GoogleCalendarInfo("refreshed-calendar", "Refreshed", [])]);
            }

            public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default) =>
                Task.FromException<Event>(new NotSupportedException());
            public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default) =>
                Task.FromException<Event>(new NotSupportedException());
            public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
                Task.FromException(new NotSupportedException());
            public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
                Task.FromException<Event>(new NotSupportedException());
            public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default) =>
                Task.FromException<GoogleEventPage>(new NotSupportedException());
            public Task<IReadOnlyList<Event>> ListInstancesAsync(
                string calendarId,
                string recurringEventId,
                DateTimeOffset timeMin,
                DateTimeOffset timeMax,
                bool showDeleted,
                int maxResults,
                CancellationToken cancellationToken = default) =>
                Task.FromException<IReadOnlyList<Event>>(new NotSupportedException());
        }
    }
}
