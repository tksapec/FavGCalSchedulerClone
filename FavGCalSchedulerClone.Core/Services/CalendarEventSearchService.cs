using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.App.Services;
using System.Security.Cryptography;
using System.Text;

namespace FavGCalSchedulerClone.Core.Services;

public sealed class CalendarEventSearchService
{
    public const int DatabasePageSize = 200;
    public static readonly DateTime RecurringAllRangeStart = new(1900, 1, 1);
    public static readonly DateTime RecurringAllRangeEndExclusive = new(2100, 1, 1);
    public const int AllRangeRecurrenceExpansionBudget = 50_000;
    private readonly IEventRepository _repository;
    private readonly bool _filterCalendarCandidatesInRepository;

    public CalendarEventSearchService(IEventRepository repository)
        : this(repository, filterCalendarCandidatesInRepository: true)
    {
    }

    internal CalendarEventSearchService(IEventRepository repository, bool filterCalendarCandidatesInRepository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _filterCalendarCandidatesInRepository = filterCalendarCandidatesInRepository;
    }

    public async Task<CalendarEventSearchResult> SearchAsync(
        EventListFilter filter,
        IReadOnlySet<string>? visibleCalendarIds,
        Func<CalendarEvent, bool> isDayCellDirective,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(isDayCellDirective);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyCollection<string>? calendarCandidates = _filterCalendarCandidatesInRepository
            ? !string.IsNullOrWhiteSpace(filter.CalendarId) ? [filter.CalendarId] : visibleCalendarIds
            : null;
        IReadOnlyList<CalendarEvent> expanded;
        // Search is user initiated and can span arbitrary custom ranges. Keep recurrence
        // work finite for every range; calendar rendering continues to use its own API.
        var hasBoundedRecurrenceExpansion = true;
        var wasRecurrenceExpansionTruncated = false;
        if (filter.Range == EventSearchRange.All)
        {
            var stored = await _repository.LoadAllEventsAsync(
                includeDeleted: true, cancellationToken, calendarCandidates);
            cancellationToken.ThrowIfCancellationRequested();
            var rangeStart = new DateTimeOffset(RecurringAllRangeStart);
            var rangeEnd = new DateTimeOffset(RecurringAllRangeEndExclusive);
            var expansion = RecurrenceExpansionService.ExpandForRangeDetailed(
                stored, rangeStart, rangeEnd, AllRangeRecurrenceExpansionBudget, cancellationToken);
            expanded = expansion.Events;
            wasRecurrenceExpansionTruncated = expansion.WasTruncated;

            var outsideHorizon = stored.Where(item =>
                    !item.IsDeleted
                    && !item.IsRecurringSeriesItem
                    && (item.End <= rangeStart || item.Start >= rangeEnd));
            expanded = expanded.Concat(outsideHorizon)
                .DistinctBy(item => item.Id, StringComparer.Ordinal)
                .ToArray();
        }
        else
        {
            var (start, end) = ResolveRange(filter);
            var stored = await _repository.LoadEventsAsync(
                start, end, includeDeleted: true, cancellationToken, calendarCandidates);
            cancellationToken.ThrowIfCancellationRequested();
            var expansion = RecurrenceExpansionService.ExpandForRangeDetailed(
                stored, start, end, AllRangeRecurrenceExpansionBudget, cancellationToken);
            expanded = expansion.Events;
            wasRecurrenceExpansionTruncated = expansion.WasTruncated;
        }

        var query = filter.Query.Trim();
        var results = new List<CalendarEvent>();
        foreach (var item in expanded)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(filter.CalendarId))
            {
                if (!string.Equals(item.CalendarId, filter.CalendarId, StringComparison.Ordinal)) continue;
            }
            else if (visibleCalendarIds is not null && !visibleCalendarIds.Contains(item.CalendarId))
            {
                continue;
            }

            if (isDayCellDirective(item)) continue;
            if (filter.KindFilter == EventKindFilter.Schedule && item.IsTodoLike) continue;
            if (filter.KindFilter == EventKindFilter.Todo && !item.IsTodoLike) continue;
            if (!string.IsNullOrWhiteSpace(query)
                && !item.SearchText.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            {
                continue;
            }

            results.Add(item);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var ordered = results.OrderBy(item => item.Start)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        return new CalendarEventSearchResult(ordered, hasBoundedRecurrenceExpansion, wasRecurrenceExpansionTruncated);
    }

    public async Task<CalendarEventSearchPage> SearchPageAsync(
        EventListFilter filter,
        IReadOnlySet<string>? visibleCalendarIds,
        Func<string?, bool> isDayCellDirectiveDescription,
        int pageIndex,
        string? expectedSnapshot = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(isDayCellDirectiveDescription);
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        cancellationToken.ThrowIfCancellationRequested();
        var explicitCalendarId = string.IsNullOrWhiteSpace(filter.CalendarId) ? null : filter.CalendarId;
        var range = filter.Range == EventSearchRange.All ? ((DateTimeOffset Start, DateTimeOffset End)?)null : ResolveRange(filter);
        var query = filter.Query.Trim();
        var repositoryPage = await _repository.SearchEventsPageAsync(
            range?.Start,
            range?.End,
            pageIndex,
            DatabasePageSize,
            query,
            filter.KindFilter,
            explicitCalendarId,
            visibleCalendarIds,
            isDayCellDirectiveDescription,
            expectedSnapshot,
            cancellationToken);

        if (repositoryPage.HasRecurrence)
        {
            // Recurrence masters, exceptions and generated instances retain the established expansion semantics.
            var full = await SearchAsync(filter, visibleCalendarIds, item => isDayCellDirectiveDescription(item.Description), cancellationToken);
            var totalPages = Math.Max(1, (full.Events.Count + DatabasePageSize - 1) / DatabasePageSize);
            var recurrenceSnapshot = Snapshot(full.Events);
            var invalidated = expectedSnapshot is not null && !string.Equals(expectedSnapshot, recurrenceSnapshot, StringComparison.Ordinal);
            var actualIndex = invalidated ? 0 : Math.Min(pageIndex, totalPages - 1);
            return new CalendarEventSearchPage(
                full.Events.Skip(actualIndex * DatabasePageSize).Take(DatabasePageSize).ToArray(),
                full.Events.Count, actualIndex, DatabasePageSize, false, full.WasRecurrenceExpansionTruncated,
                recurrenceSnapshot, invalidated);
        }

        return new CalendarEventSearchPage(
            repositoryPage.Events,
            repositoryPage.TotalCount,
            repositoryPage.PageIndex,
            repositoryPage.PageSize,
            true,
            false,
            repositoryPage.SnapshotToken,
            repositoryPage.WasInvalidated);
    }

    private static void AppendSnapshot(IncrementalHash hash, CalendarEvent item)
    {
        var value = $"{item.Id}\0{item.UpdatedAt.UtcTicks}\0{item.Start.UtcTicks}\0{item.Title}\n";
        hash.AppendData(Encoding.UTF8.GetBytes(value));
    }

    private static string Snapshot(IEnumerable<CalendarEvent> events)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var item in events) AppendSnapshot(hash, item);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static (DateTimeOffset Start, DateTimeOffset End) ResolveRange(EventListFilter filter)
    {
        var date = filter.ReferenceDate.Date;
        if (filter.Range == EventSearchRange.Custom)
        {
            var start = (filter.StartDate ?? date).Date;
            var end = (filter.EndDate ?? start).Date;
            if (end < start) (start, end) = (end, start);
            return (new DateTimeOffset(start), EndExclusive(end));
        }

        return filter.Range switch
        {
            EventSearchRange.Day => (new DateTimeOffset(date), EndExclusive(date)),
            EventSearchRange.Month => MonthRange(date),
            EventSearchRange.All => (new DateTimeOffset(RecurringAllRangeStart), new DateTimeOffset(RecurringAllRangeEndExclusive)),
            _ => YearRange(date)
        };
    }

    private static (DateTimeOffset Start, DateTimeOffset End) MonthRange(DateTime date)
    {
        var start = new DateTime(date.Year, date.Month, 1);
        var end = date.Year == 9999 && date.Month == 12 ? DateTime.MaxValue.Date : start.AddMonths(1);
        return (new DateTimeOffset(start), end == DateTime.MaxValue.Date ? DateTimeOffset.MaxValue : new DateTimeOffset(end));
    }

    private static (DateTimeOffset Start, DateTimeOffset End) YearRange(DateTime date)
    {
        var start = new DateTime(date.Year, 1, 1);
        var end = date.Year == 9999 ? DateTime.MaxValue.Date : start.AddYears(1);
        return (new DateTimeOffset(start), end == DateTime.MaxValue.Date ? DateTimeOffset.MaxValue : new DateTimeOffset(end));
    }

    private static DateTimeOffset EndExclusive(DateTime endInclusiveDate) =>
        endInclusiveDate == DateTime.MaxValue.Date
            ? DateTimeOffset.MaxValue
            : new DateTimeOffset(endInclusiveDate.AddDays(1));

}

public sealed record CalendarEventSearchResult(
    IReadOnlyList<CalendarEvent> Events,
    bool HasBoundedRecurrenceExpansion,
    bool WasRecurrenceExpansionTruncated);

public sealed record CalendarEventSearchPage(
    IReadOnlyList<CalendarEvent> Events,
    int TotalCount,
    int PageIndex,
    int PageSize,
    bool IsDatabasePaged,
    bool WasRecurrenceExpansionTruncated,
    string SnapshotToken,
    bool WasInvalidated = false)
{
    public int PageCount => Math.Max(1, (TotalCount + PageSize - 1) / PageSize);
}
