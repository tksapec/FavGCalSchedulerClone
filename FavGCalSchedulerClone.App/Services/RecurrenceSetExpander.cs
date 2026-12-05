using System.Globalization;
using FavGCalSchedulerClone.App.Models;
using Ical.Net.DataTypes;
using IcalCalendarEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace FavGCalSchedulerClone.App.Services;

internal static class RecurrenceSetExpander
{
    public static IReadOnlyList<DateTimeOffset> ExpandOccurrences(
        CalendarEvent masterEvent,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        out int workCount,
        CancellationToken cancellationToken = default,
        int maxOccurrenceCount = int.MaxValue,
        Action? onOccurrenceExpanded = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxOccurrenceCount);
        cancellationToken.ThrowIfCancellationRequested();
        workCount = 0;
        var lines = RecurrenceRuleHelper.ParseLines(masterEvent.RecurrenceJson);
        var inclusionRules = lines.Where(line => line.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)).ToArray();
        var exclusionRules = lines.Where(line => line.StartsWith("EXRULE:", StringComparison.OrdinalIgnoreCase)).ToArray();
        var rDates = ParseDateLines(lines, "RDATE", masterEvent, cancellationToken, maxOccurrenceCount, ref workCount);
        var exDates = ParseDateLines(lines, "EXDATE", masterEvent, cancellationToken, maxOccurrenceCount, ref workCount);
        var duration = masterEvent.End - masterEvent.Start;
        var occurrenceSearchStart = SubtractDurationSafely(rangeStart, duration);

        if (inclusionRules.Length == 0 && rDates.Count == 0)
        {
            throw new InvalidDataException("Recurring event does not contain RRULE or RDATE data.");
        }

        var included = new HashSet<DateTimeOffset>();
        foreach (var ruleLine in inclusionRules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var occurrence in ExpandRule(masterEvent, ruleLine, occurrenceSearchStart, rangeEnd, cancellationToken, onOccurrenceExpanded))
            {
                ConsumeWork(ref workCount, maxOccurrenceCount);
                included.Add(occurrence);
                EnsureWithinBudget(included.Count, maxOccurrenceCount);
            }
        }

        if (inclusionRules.Length == 0 && masterEvent.Start >= rangeStart && masterEvent.Start < rangeEnd)
        {
            included.Add(masterEvent.Start);
        }

        foreach (var rDate in rDates.Where(value => value < rangeEnd && AddDurationSafely(value, duration) > rangeStart))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConsumeWork(ref workCount, maxOccurrenceCount);
            included.Add(rDate);
            EnsureWithinBudget(included.Count, maxOccurrenceCount);
        }

        var excluded = new HashSet<DateTimeOffset>(exDates);
        foreach (var ruleLine in exclusionRules)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var occurrence in ExpandRule(masterEvent, ruleLine, occurrenceSearchStart, rangeEnd, cancellationToken, null))
            {
                ConsumeWork(ref workCount, maxOccurrenceCount);
                excluded.Add(occurrence);
            }
        }

        return included
            .Where(value => !excluded.Contains(value) && value < rangeEnd && AddDurationSafely(value, duration) > rangeStart)
            .OrderBy(value => value)
            .ToArray();
    }

    private static void EnsureWithinBudget(int occurrenceCount, int maxOccurrenceCount)
    {
        if (occurrenceCount > maxOccurrenceCount)
        {
            throw new RecurrenceExpansionLimitException();
        }
    }

    private static void ConsumeWork(ref int workCount, int maxOccurrenceCount)
    {
        if (workCount == int.MaxValue || ++workCount > maxOccurrenceCount)
        {
            throw new RecurrenceExpansionLimitException();
        }
    }

    private static DateTimeOffset SubtractDurationSafely(DateTimeOffset value, TimeSpan duration)
    {
        try { return value - duration; }
        catch (ArgumentOutOfRangeException)
        {
            return duration >= TimeSpan.Zero ? DateTimeOffset.MinValue : DateTimeOffset.MaxValue;
        }
    }

    private static DateTimeOffset AddDurationSafely(DateTimeOffset value, TimeSpan duration)
    {
        try { return value + duration; }
        catch (ArgumentOutOfRangeException) { return duration >= TimeSpan.Zero ? DateTimeOffset.MaxValue : DateTimeOffset.MinValue; }
    }

    private static IEnumerable<DateTimeOffset> ExpandRule(
        CalendarEvent masterEvent,
        string ruleLine,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd,
        CancellationToken cancellationToken,
        Action? onOccurrenceExpanded)
    {
        var separatorIndex = ruleLine.IndexOf(':');
        if (separatorIndex < 0 || separatorIndex >= ruleLine.Length - 1)
        {
            throw new InvalidDataException("Recurrence rule is malformed.");
        }

        var recurrenceEvent = new IcalCalendarEvent
        {
            DtStart = ToCalDateTime(masterEvent.Start, masterEvent.IsAllDay, masterEvent.StartTimeZoneId),
            RecurrenceRule = new RecurrenceRule(ruleLine[(separatorIndex + 1)..])
        };
        var evaluationStart = ToEvaluationBoundary(rangeStart, masterEvent.IsAllDay);
        var evaluationEnd = ToEvaluationBoundary(rangeEnd, masterEvent.IsAllDay);

        foreach (var occurrence in recurrenceEvent
                     .GetOccurrences(evaluationStart)
                     .TakeWhile(item =>
                     {
                         cancellationToken.ThrowIfCancellationRequested();
                         return item.Period.StartTime < evaluationEnd;
                     }))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = FromCalDateTime(occurrence.Period.StartTime, masterEvent.Start.Offset);
            if (candidate < rangeEnd && AddDurationSafely(candidate, masterEvent.End - masterEvent.Start) > rangeStart)
            {
                onOccurrenceExpanded?.Invoke();
                yield return candidate;
            }
        }
    }

    private static IReadOnlySet<DateTimeOffset> ParseDateLines(
        IReadOnlyList<string> lines,
        string propertyName,
        CalendarEvent masterEvent,
        CancellationToken cancellationToken,
        int maxOccurrenceCount,
        ref int workCount)
    {
        var results = new HashSet<DateTimeOffset>();
        foreach (var line in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!line.StartsWith(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var separatorIndex = line.IndexOf(':');
            if (separatorIndex < 0 || separatorIndex >= line.Length - 1)
            {
                throw new InvalidDataException($"{propertyName} is malformed.");
            }

            var header = line[..separatorIndex];
            var timeZoneId = TryGetPropertyParameter(header, "TZID") ?? masterEvent.StartTimeZoneId;
            foreach (var token in line[(separatorIndex + 1)..]
                         .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ConsumeWork(ref workCount, maxOccurrenceCount);
                if (!TryParseRecurrenceDate(token, masterEvent.Start.Offset, timeZoneId, out var recurrenceDate))
                {
                    throw new InvalidDataException($"{propertyName} contains an invalid date: {token}");
                }

                results.Add(recurrenceDate);
            }
        }

        return results;
    }

    private static string? TryGetPropertyParameter(string header, string key)
    {
        return header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Skip(1)
            .Select(part => part.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .Where(parts => string.Equals(parts[0], key, StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[1])
            .FirstOrDefault();
    }

    private static bool TryParseRecurrenceDate(
        string value,
        TimeSpan defaultOffset,
        string? timeZoneId,
        out DateTimeOffset dateTime)
    {
        if (!string.IsNullOrWhiteSpace(timeZoneId)
            && DateTime.TryParseExact(
                value,
                "yyyyMMdd'T'HHmmss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var localDateTime))
        {
            dateTime = FromCalDateTime(
                new CalDateTime(DateTime.SpecifyKind(localDateTime, DateTimeKind.Unspecified), timeZoneId, hasTime: true),
                defaultOffset);
            return true;
        }

        if (DateTimeOffset.TryParseExact(
            value,
            ["yyyyMMdd'T'HHmmss'Z'", "yyyyMMdd'T'HHmmss", "yyyyMMdd"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out dateTime))
        {
            if (value.Length == 8)
            {
                dateTime = new DateTimeOffset(dateTime.Date, defaultOffset);
            }
            else if (value.EndsWith('Z') && !string.IsNullOrWhiteSpace(timeZoneId))
            {
                dateTime = GoogleCalendarTimeZone.ConvertInstantToTimeZone(dateTime, timeZoneId);
            }

            return true;
        }

        dateTime = default;
        return false;
    }

    private static CalDateTime ToCalDateTime(DateTimeOffset value, bool isAllDay, string? timeZoneId)
    {
        if (isAllDay)
        {
            return new CalDateTime(DateOnly.FromDateTime(value.Date));
        }

        var wallClock = DateTime.SpecifyKind(value.DateTime, DateTimeKind.Unspecified);
        return string.IsNullOrWhiteSpace(timeZoneId)
            ? new CalDateTime(wallClock, hasTime: true)
            : new CalDateTime(wallClock, timeZoneId, hasTime: true);
    }

    private static CalDateTime ToEvaluationBoundary(DateTimeOffset value, bool isAllDay)
    {
        return isAllDay
            ? new CalDateTime(DateOnly.FromDateTime(value.Date))
            : new CalDateTime(value.UtcDateTime, CalDateTime.UtcTzId, hasTime: true);
    }

    private static DateTimeOffset FromCalDateTime(CalDateTime value, TimeSpan fallbackOffset)
    {
        var wallClock = DateTime.SpecifyKind(value.Value, DateTimeKind.Unspecified);
        if (value.IsFloating || !value.HasTime)
        {
            return new DateTimeOffset(wallClock, fallbackOffset);
        }

        var utcUnspecified = DateTime.SpecifyKind(value.AsUtc, DateTimeKind.Unspecified);
        var offset = wallClock - utcUnspecified;
        return new DateTimeOffset(wallClock, offset);
    }
}
