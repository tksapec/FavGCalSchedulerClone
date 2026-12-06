using FavGCalSchedulerClone.App.Models;
using Google.Apis.Calendar.v3.Data;

namespace FavGCalSchedulerClone.App.Services;

internal sealed class AcceptanceReadOnlyGoogleCalendarClient(IGoogleCalendarClient inner)
    : IConditionalGoogleCalendarClient
{
    public string? OAuthClientId => inner.OAuthClientId;

    public Task<IReadOnlyList<GoogleCalendarInfo>> ListCalendarsAsync(CancellationToken cancellationToken = default) =>
        inner.ListCalendarsAsync(cancellationToken);

    public Task<GoogleCalendarInfo> GetPrimaryCalendarAsync(CancellationToken cancellationToken = default) =>
        inner.GetPrimaryCalendarAsync(cancellationToken);

    public Task<Event> GetEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
        inner.GetEventAsync(calendarId, eventId, cancellationToken);

    public Task<GoogleEventPage> ListEventsAsync(GoogleEventListRequest request, CancellationToken cancellationToken = default) =>
        inner.ListEventsAsync(request, cancellationToken);

    public Task<IReadOnlyList<Event>> ListInstancesAsync(
        string calendarId,
        string recurringEventId,
        DateTimeOffset timeMin,
        DateTimeOffset timeMax,
        bool showDeleted,
        int maxResults,
        CancellationToken cancellationToken = default) =>
        inner.ListInstancesAsync(calendarId, recurringEventId, timeMin, timeMax, showDeleted, maxResults, cancellationToken);

    public Task<Event> InsertEventAsync(string calendarId, Event googleEvent, CancellationToken cancellationToken = default) =>
        Task.FromException<Event>(CreateReadOnlyException());

    public Task<Event> UpdateEventAsync(string calendarId, string eventId, Event googleEvent, CancellationToken cancellationToken = default) =>
        Task.FromException<Event>(CreateReadOnlyException());

    public Task<Event> UpdateEventAsync(
        string calendarId,
        string eventId,
        Event googleEvent,
        CancellationToken cancellationToken,
        string? ifMatchETag) =>
        Task.FromException<Event>(CreateReadOnlyException());

    public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken cancellationToken = default) =>
        Task.FromException(CreateReadOnlyException());

    public Task DeleteEventConditionallyAsync(
        string calendarId,
        string eventId,
        string ifMatchETag,
        CancellationToken cancellationToken = default) =>
        Task.FromException(CreateReadOnlyException());

    private static InvalidOperationException CreateReadOnlyException() =>
        new("Google Calendar write operations are disabled in Windows acceptance mode.");
}

internal sealed class AcceptanceReadOnlyGoogleCalendarApi(IGoogleCalendarApi inner) : IGoogleCalendarApi
{
    public async Task<IGoogleCalendarClient> CreateClientAsync(
        string clientJsonPath,
        CancellationToken cancellationToken = default) =>
        new AcceptanceReadOnlyGoogleCalendarClient(await inner.CreateClientAsync(clientJsonPath, cancellationToken));

    public Task<IReadOnlyDictionary<string, EventDisplayColors>> LoadEventColorPaletteAsync(
        CancellationToken cancellationToken = default) =>
        inner.LoadEventColorPaletteAsync(cancellationToken);

    public Task ClearTokensAsync() => inner.ClearTokensAsync();
}
