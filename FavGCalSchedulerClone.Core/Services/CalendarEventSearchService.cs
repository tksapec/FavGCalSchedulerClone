using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Repositories;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Services;

public sealed class CalendarEventSearchService
{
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
