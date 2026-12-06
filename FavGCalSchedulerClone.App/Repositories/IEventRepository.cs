using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Repositories;

public interface IEventRepository
{
    Task InitializeAsync();
    Task<IReadOnlyList<CalendarEvent>> LoadEventsAsync(
        DateTimeOffset start,
        DateTimeOffset end,
        bool includeDeleted = false,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? calendarIds = null);
    Task<IReadOnlyList<CalendarEvent>> LoadAllEventsAsync(
        bool includeDeleted = false,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? calendarIds = null);
    async Task<EventRepositorySearchPage> SearchEventsPageAsync(
        DateTimeOffset? start,
        DateTimeOffset? end,
        int pageIndex,
        int pageSize,
        string query,
        EventKindFilter kindFilter,
        string? explicitCalendarId,
        IReadOnlySet<string>? visibleCalendarIds,
        Func<string?, bool> isDayCellDirectiveDescription,
        string? expectedSnapshot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isDayCellDirectiveDescription);
        IReadOnlyCollection<string>? calendars = explicitCalendarId is not null
            ? [explicitCalendarId]
            : visibleCalendarIds?.ToArray();
        var candidates = start is { } rangeStart && end is { } rangeEnd
            ? await LoadEventsAsync(rangeStart, rangeEnd, includeDeleted: true, cancellationToken, calendars)
            : await LoadAllEventsAsync(includeDeleted: true, cancellationToken, calendars);
        if (candidates.Any(item => item.IsRecurringSeriesItem))
            return new EventRepositorySearchPage([], 0, 0, pageSize, string.Empty, false, true);
        var matches = candidates.Where(item =>
                (explicitCalendarId is not null
                    ? string.Equals(item.CalendarId, explicitCalendarId, StringComparison.Ordinal)
                    : visibleCalendarIds is null || visibleCalendarIds.Contains(item.CalendarId))
                && !isDayCellDirectiveDescription(item.Description)
                && (kindFilter == EventKindFilter.All || item.IsTodoLike == (kindFilter == EventKindFilter.Todo))
                && (string.IsNullOrWhiteSpace(query) || item.SearchText.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .OrderBy(item => item.Start)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var item in matches)
        {
            var value = $"{item.Id}\0{item.UpdatedAt.UtcTicks}\0{item.Start.UtcTicks}\0{item.Title}\n";
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(value));
        }
        var snapshot = Convert.ToHexString(hash.GetHashAndReset());
        var invalidated = expectedSnapshot is not null && !string.Equals(snapshot, expectedSnapshot, StringComparison.Ordinal);
        var pageCount = Math.Max(1, (matches.Length + pageSize - 1) / pageSize);
        var actualIndex = invalidated ? 0 : Math.Min(pageIndex, pageCount - 1);
        return new EventRepositorySearchPage(matches.Skip(actualIndex * pageSize).Take(pageSize).ToArray(), matches.Length,
            actualIndex, pageSize, snapshot, invalidated, false);
    }
    Task<IReadOnlyList<CalendarEvent>> LoadTodoEventsAsync();
    Task<IReadOnlyList<CalendarEvent>> LoadDirtyEventsAsync();
    Task<CalendarEvent?> FindEventByGoogleEventIdAsync(string calendarId, string? googleEventId);
    Task<CalendarEvent?> FindDuplicateEventAsync(CalendarEvent calendarEvent);
    Task<CalendarEvent?> FindMasterByIdAsync(string? id);
    Task<IReadOnlyList<CalendarEvent>> LoadSeriesEventsAsync(string? recurringParentId, string? recurringEventId, string? calendarId = null);
    Task SaveEventAsync(CalendarEvent calendarEvent);
    Task UpsertSyncedEventAsync(CalendarEvent calendarEvent);
    Task MarkSyncedAsync(CalendarEvent calendarEvent, string? googleEventId = null, string? lastSyncedGoogleEtag = null);
    Task ApplyTodoReminderCleanupStateAsync(string localId, bool preserveDirtyState, string? cleanedGoogleEtag = null);
    Task DeleteEventAsync(CalendarEvent calendarEvent);
}

public sealed record EventRepositorySearchPage(
    IReadOnlyList<CalendarEvent> Events,
    int TotalCount,
    int PageIndex,
    int PageSize,
    string SnapshotToken,
    bool WasInvalidated,
    bool HasRecurrence);
