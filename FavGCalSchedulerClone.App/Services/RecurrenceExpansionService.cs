using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.App.Services;

public static class RecurrenceExpansionService
{
    // Calendar grids need a bounded worst-case workload. Truncation is surfaced to the user.
    public const int CalendarDisplayOccurrenceBudget = 10_000;

    public static IReadOnlyList<CalendarEvent> ExpandForRange(
        IEnumerable<CalendarEvent> storedEvents,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        CancellationToken cancellationToken = default) =>
        ExpandForRangeDetailed(storedEvents, rangeStart, rangeEnd, int.MaxValue, cancellationToken, null).Events;

    internal static IReadOnlyList<CalendarEvent> ExpandForRange(
        IEnumerable<CalendarEvent> storedEvents,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        CancellationToken cancellationToken,
        Action? onOccurrenceExpanded) =>
        ExpandForRangeDetailed(storedEvents, rangeStart, rangeEnd, int.MaxValue, cancellationToken, null, onOccurrenceExpanded).Events;

    public static RecurrenceExpansionResult ExpandForRangeDetailed(
        IEnumerable<CalendarEvent> storedEvents,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        int occurrenceBudget,
        CancellationToken cancellationToken = default,
        Func<CalendarEvent, bool>? includeEvent = null) =>
        ExpandForRangeDetailed(storedEvents, rangeStart, rangeEnd, occurrenceBudget, cancellationToken, includeEvent, null);

    internal static RecurrenceExpansionResult ExpandForRangeDetailed(
        IEnumerable<CalendarEvent> storedEvents,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        int occurrenceBudget,
        CancellationToken cancellationToken,
        Func<CalendarEvent, bool>? includeEvent,
        Action? onOccurrenceExpanded)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(occurrenceBudget);
        cancellationToken.ThrowIfCancellationRequested();
        var source = storedEvents.ToArray();
        var recurringMasters = source.Where(item => item.IsRecurringMaster && !item.IsDeleted).ToArray();
        var exceptionIndicesByMasterKey = IndexExceptionsByMasterKey(source);

        var results = new List<CalendarEvent>();
        var wasTruncated = false;
        var remainingBudget = occurrenceBudget;

        foreach (var item in source.Where(item => !item.IsRecurringSeriesItem))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!item.IsDeleted && item.Start < rangeEnd && item.End > rangeStart
                && (includeEvent is null || includeEvent(item)))
            {
                results.Add(Clone(item));
            }
        }

        foreach (var master in recurringMasters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var includeGeneratedOccurrences = includeEvent is null || includeEvent(master);
            var seriesExceptions = FindSeriesExceptions(source, exceptionIndicesByMasterKey, master);
            var exceptionsByOriginalStart = IndexExceptionsByOriginalStart(seriesExceptions, master.IsAllDay);
            IReadOnlyList<DateTimeOffset>? occurrenceStarts;
            if (remainingBudget <= 0)
            {
                wasTruncated = true;
                occurrenceStarts = null;
            }
            else
            try
            {
                occurrenceStarts = RecurrenceSetExpander.ExpandOccurrences(
                    master, rangeStart, rangeEnd, out var masterWorkCount, cancellationToken, remainingBudget, onOccurrenceExpanded);
                remainingBudget = Math.Max(0, remainingBudget - masterWorkCount);
            }
            catch (RecurrenceExpansionLimitException)
            {
                occurrenceStarts = null;
                wasTruncated = true;
                remainingBudget = 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                occurrenceStarts = null;
            }
            if (occurrenceStarts is null)
            {
                // Preserve malformed persisted data in the visible calendar so the user
                // can inspect and repair it instead of silently losing the whole series.
                if (master.Start < rangeEnd && master.End > rangeStart && includeGeneratedOccurrences)
                {
                    results.Add(Clone(master));
                }

                foreach (var exception in seriesExceptions.Where(item => !item.IsDeleted
                             && item.Start < rangeEnd && item.End > rangeStart
                             && (includeEvent is null || includeEvent(item))))
                {
                    results.Add(Clone(exception));
                }

                continue;
            }
            var matchedExceptionIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var occurrenceStart in occurrenceStarts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var exceptionKey = OriginalStartKey(occurrenceStart, master.IsAllDay);
                exceptionsByOriginalStart.TryGetValue(exceptionKey, out var exception);
                if (exception is not null)
                {
                    matchedExceptionIds.Add(exception.Id);
                    if (!exception.IsDeleted && exception.Start < rangeEnd && exception.End > rangeStart
                        && (includeEvent is null || includeEvent(exception)))
                    {
                        results.Add(Clone(exception));
                    }

                    continue;
                }

                if (!includeGeneratedOccurrences)
                {
                    continue;
                }

                var duration = master.End - master.Start;
                var generated = Clone(master);
                generated.Id = $"{master.Id}@{occurrenceStart.UtcTicks}";
                generated.GoogleEventId = null;
                generated.LastSyncedGoogleEtag = null;
                generated.Start = occurrenceStart;
                generated.End = occurrenceStart + duration;
                generated.OriginalStart = occurrenceStart;
                generated.RecurringParentId = master.Id;
                generated.RecurringEventId = master.GoogleEventId;
                generated.RecurrenceJson = null;
                generated.IsGeneratedOccurrence = true;
                generated.IsRecurrenceException = false;
                results.Add(generated);
            }

            foreach (var movedIntoRange in seriesExceptions.Where(item =>
                         !item.IsDeleted
                         && !matchedExceptionIds.Contains(item.Id)
                         && item.Start < rangeEnd
                         && item.End > rangeStart))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (includeEvent is null || includeEvent(movedIntoRange))
                {
                    results.Add(Clone(movedIntoRange));
                }
            }
        }

        foreach (var orphanException in source.Where(item => item.IsRecurrenceException && item.RecurringParentId is null && item.RecurringEventId is null && !item.IsDeleted))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (orphanException.Start < rangeEnd && orphanException.End > rangeStart
                && (includeEvent is null || includeEvent(orphanException)))
            {
                results.Add(Clone(orphanException));
            }
        }

        var events = results
            .OrderBy(item => item.Start)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        return new RecurrenceExpansionResult(events, wasTruncated);
    }

    private static Dictionary<(string CalendarId, string MasterKey), List<int>> IndexExceptionsByMasterKey(
        IReadOnlyList<CalendarEvent> source)
    {
        var index = new Dictionary<(string CalendarId, string MasterKey), List<int>>();
        for (var sourceIndex = 0; sourceIndex < source.Count; sourceIndex++)
        {
            var exception = source[sourceIndex];
            if (!exception.IsRecurrenceException) continue;
            Add(exception.RecurringParentId);
            if (!string.Equals(exception.RecurringParentId, exception.RecurringEventId, StringComparison.Ordinal))
            {
                Add(exception.RecurringEventId);
            }

            void Add(string? masterKey)
            {
                if (string.IsNullOrWhiteSpace(masterKey)) return;
                var key = (exception.CalendarId, masterKey);
                if (!index.TryGetValue(key, out var sourceIndices))
                {
                    sourceIndices = [];
                    index.Add(key, sourceIndices);
                }

                sourceIndices.Add(sourceIndex);
            }
        }

        return index;
    }

    private static CalendarEvent[] FindSeriesExceptions(
        IReadOnlyList<CalendarEvent> source,
        IReadOnlyDictionary<(string CalendarId, string MasterKey), List<int>> index,
        CalendarEvent master)
    {
        List<int>? localIndices = null;
        List<int>? remoteIndices = null;
        var hasLocal = !string.IsNullOrWhiteSpace(master.Id)
            && index.TryGetValue((master.CalendarId, master.Id), out localIndices);
        var hasRemote = !string.IsNullOrWhiteSpace(master.GoogleEventId)
            && index.TryGetValue((master.CalendarId, master.GoogleEventId!), out remoteIndices);
        if (!hasLocal && !hasRemote) return [];
        if (!hasRemote || hasLocal && ReferenceEquals(localIndices, remoteIndices))
        {
            return Materialize(source, hasLocal ? localIndices! : remoteIndices!);
        }
        if (!hasLocal) return Materialize(source, remoteIndices!);

        var local = localIndices!;
        var remote = remoteIndices!;
        var uniqueCount = CountUniqueIndices(local, remote);
        var result = new CalendarEvent[uniqueCount];
        MergeIndices(source, local, remote, result);
        return result;
    }

    private static CalendarEvent[] Materialize(IReadOnlyList<CalendarEvent> source, IReadOnlyList<int> sourceIndices)
    {
        var result = new CalendarEvent[sourceIndices.Count];
        for (var index = 0; index < sourceIndices.Count; index++)
        {
            result[index] = source[sourceIndices[index]];
        }

        return result;
    }

    private static int CountUniqueIndices(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        var leftIndex = 0;
        var rightIndex = 0;
        var count = 0;
        while (leftIndex < left.Count && rightIndex < right.Count)
        {
            var leftValue = left[leftIndex];
            var rightValue = right[rightIndex];
            count++;
            if (leftValue <= rightValue) leftIndex++;
            if (rightValue <= leftValue) rightIndex++;
        }

        return count + left.Count - leftIndex + right.Count - rightIndex;
    }

    private static void MergeIndices(
        IReadOnlyList<CalendarEvent> source,
        IReadOnlyList<int> left,
        IReadOnlyList<int> right,
        CalendarEvent[] result)
    {
        var leftIndex = 0;
        var rightIndex = 0;
        var resultIndex = 0;
        while (leftIndex < left.Count && rightIndex < right.Count)
        {
            var leftValue = left[leftIndex];
            var rightValue = right[rightIndex];
            result[resultIndex++] = source[leftValue <= rightValue ? leftValue : rightValue];
            if (leftValue <= rightValue) leftIndex++;
            if (rightValue <= leftValue) rightIndex++;
        }

        while (leftIndex < left.Count) result[resultIndex++] = source[left[leftIndex++]];
        while (rightIndex < right.Count) result[resultIndex++] = source[right[rightIndex++]];
    }

    private static CalendarEvent Clone(CalendarEvent source)
    {
        return new CalendarEvent
        {
            Id = source.Id,
            GoogleEventId = source.GoogleEventId,
            LastSyncedGoogleEtag = source.LastSyncedGoogleEtag,
            RecurringEventId = source.RecurringEventId,
            RecurringParentId = source.RecurringParentId,
            OriginalStart = source.OriginalStart,
            IsRecurrenceException = source.IsRecurrenceException,
            CalendarId = source.CalendarId,
            Title = source.Title,
            Description = source.Description,
            Location = source.Location,
            Start = source.Start,
            End = source.End,
            StartTimeZoneId = source.StartTimeZoneId,
            EndTimeZoneId = source.EndTimeZoneId,
            IsAllDay = source.IsAllDay,
            ColorId = source.ColorId,
            RecurrenceJson = source.RecurrenceJson,
            IsDeleted = source.IsDeleted,
            UpdatedAt = source.UpdatedAt,
            LastSyncedAt = source.LastSyncedAt,
            IsDirty = source.IsDirty,
            DirtyFields = source.DirtyFields,
            IsTodoLike = source.IsTodoLike,
            ReminderMinutesBeforeStart = source.ReminderMinutesBeforeStart,
            AppReminderMinutesBeforeStart = [.. source.AppReminderMinutesBeforeStart],
            GoogleEmailReminderMinutesBeforeStart = [.. source.GoogleEmailReminderMinutesBeforeStart],
            AppReminderEnabled = source.AppReminderEnabled,
            GoogleEmailReminderEnabled = source.GoogleEmailReminderEnabled,
            GoogleReminderMetadata = source.GoogleReminderMetadata?.Clone(),
            DisplayColor = source.DisplayColor,
            DisplayForegroundColor = source.DisplayForegroundColor,
            IsGeneratedOccurrence = source.IsGeneratedOccurrence
        };
    }

    private static Dictionary<long, CalendarEvent> IndexExceptionsByOriginalStart(
        IEnumerable<CalendarEvent> exceptions,
        bool isAllDay)
    {
        var index = new Dictionary<long, CalendarEvent>();
        foreach (var exception in exceptions)
        {
            if (exception.OriginalStart is not { } originalStart) continue;
            var key = OriginalStartKey(originalStart, isAllDay);
            if (!index.TryGetValue(key, out var current)
                || exception.UpdatedAt > current.UpdatedAt)
            {
                // The previous stable descending sort picked the first source record on ties.
                index[key] = exception;
            }
        }

        return index;
    }

    private static long OriginalStartKey(DateTimeOffset value, bool isAllDay) =>
        isAllDay ? value.Date.Ticks : value.UtcTicks;
}

public sealed record RecurrenceExpansionResult(IReadOnlyList<CalendarEvent> Events, bool WasTruncated);

internal sealed class RecurrenceExpansionLimitException : Exception;
