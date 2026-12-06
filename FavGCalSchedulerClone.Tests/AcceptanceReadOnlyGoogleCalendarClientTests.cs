using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.Tests;

public sealed class AcceptanceReadOnlyGoogleCalendarClientTests
{
    [Fact]
    public void AcceptanceOAuthScopesAreReadOnlyWhileNormalScopesKeepWriteAccess()
    {
        Assert.Contains(GoogleCalendarDefaults.CalendarReadonlyScope, GoogleCalendarDefaults.AcceptanceCalendarScopes);
        Assert.DoesNotContain(GoogleCalendarDefaults.CalendarEventsScope, GoogleCalendarDefaults.AcceptanceCalendarScopes);
        Assert.Contains(GoogleCalendarDefaults.CalendarEventsScope, GoogleCalendarDefaults.CalendarScopes);
    }

    [Fact]
    public async Task ReadMethodsAreForwardedWhileEveryWriteMethodFailsClosed()
    {
        var inner = new RecordingClient();
        var client = new AcceptanceReadOnlyGoogleCalendarClient(inner);

        Assert.Equal("synthetic@example.test", (await client.ListCalendarsAsync()).Single().Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.InsertEventAsync("cal", new Event()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.UpdateEventAsync("cal", "event", new Event()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IConditionalGoogleCalendarClient)client).UpdateEventAsync("cal", "event", new Event(), default, "etag"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.DeleteEventAsync("cal", "event"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ((IConditionalGoogleCalendarClient)client).DeleteEventConditionallyAsync("cal", "event", "etag"));

        Assert.Equal(0, inner.WriteCallCount);
    }

    private sealed class RecordingClient : IGoogleCalendarClient
    {
        public int WriteCallCount { get; private set; }

        public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GoogleCalendarInfo>>([new("synthetic@example.test", "Synthetic", IsPrimary: true)]);

        public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            WriteCallCount++;
            return Task.FromResult(googleEvent);
        }

        public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default)
        {
            WriteCallCount++;
            return Task.FromResult(googleEvent);
        }

        public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default)
        {
            WriteCallCount++;
            return Task.CompletedTask;
        }

        public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Event { Id = eventId });

        public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GoogleEventPage([], null, null));

        public Task<IReadOnlyList<Event>> ListInstancesAsync(string calendarId, string recurringEventId, DateTimeOffset timeMin,
            DateTimeOffset timeMax, bool showDeleted, int maxResults, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Event>>([]);
    }
}
