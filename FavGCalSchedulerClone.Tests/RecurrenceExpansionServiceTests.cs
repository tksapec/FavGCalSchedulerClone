using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Tests;

public sealed class RecurrenceExpansionServiceTests
{
    [Fact]
    public void ExpandForRangeDetailed_PreservesDirtyFieldsForStoredEvents()
    {
        var start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero);
        var item = new CalendarEvent { Id = "normal", Start = start, End = start.AddHours(1), IsDirty = true, DirtyFields = "Title" };
        var result = RecurrenceExpansionService.ExpandForRangeDetailed([item], start.Date, start.Date.AddDays(1), occurrenceBudget: 10);
        Assert.Equal("Title", Assert.Single(result.Events).DirtyFields);
    }

    [Fact]
    public void ExpandForRangeDetailed_SharesWorkBudgetAcrossMastersAndCountsDuplicateRuleWork()
    {
        var start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero);
        var first = new CalendarEvent
        {
            Id = "first-series",
            Title = "First",
            Start = start,
            End = start.AddMinutes(30),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\",\"RRULE:FREQ=DAILY;COUNT=2\"]"
        };
        var second = new CalendarEvent
        {
            Id = "second-series",
            Title = "Second",
            Start = start,
            End = start.AddMinutes(30),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]"
        };

        var result = RecurrenceExpansionService.ExpandForRangeDetailed(
            [first, second], start.Date, start.Date.AddDays(3), occurrenceBudget: 5);

        Assert.True(result.WasTruncated);
        Assert.Equal(2, result.Events.Count(item => item.Id.StartsWith("first-series@", StringComparison.Ordinal)));
        Assert.Contains(result.Events, item => item.Id == "second-series" && !item.IsGeneratedOccurrence);
    }

    [Fact]
    public void ExpandForRange_ExpandsRecurringMasterIntoVisibleOccurrences()
    {
        var master = new CalendarEvent
        {
            Id = "series-1",
            Title = "Daily standup",
            Start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 9, 30, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(3, results.Count);
        Assert.All(results, item => Assert.True(item.IsGeneratedOccurrence));
        Assert.Equal(
            [new DateTime(2026, 5, 10), new DateTime(2026, 5, 11), new DateTime(2026, 5, 12)],
            results.Select(item => item.Start.Date).ToArray());
    }

    [Fact]
    public void CalendarDisplayBudget_StopsDenseSeriesAndKeepsMasterAsVisiblePartialIndicator()
    {
        var start = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero);
        var master = new CalendarEvent
        {
            Id = "dense-display", Title = "Dense series", Start = start,
            End = start.AddMinutes(1), RecurrenceJson = "[\"RRULE:FREQ=MINUTELY;COUNT=20000\"]"
        };

        var result = RecurrenceExpansionService.ExpandForRangeDetailed(
            [master], start.Date, start.Date.AddDays(14), RecurrenceExpansionService.CalendarDisplayOccurrenceBudget);

        Assert.True(result.WasTruncated);
        var visible = Assert.Single(result.Events);
        Assert.Equal(master.Id, visible.Id);
        Assert.False(visible.IsGeneratedOccurrence);
    }

    [Fact]
    public void ExpandForRange_IncludesOccurrenceOverlappingRangeStart()
    {
        var master = new CalendarEvent
        {
            Id = "overlap-series",
            Title = "Overnight series",
            Start = new DateTimeOffset(2026, 5, 10, 10, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 14, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 5, 11, 12, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 11, 13, 0, 0, TimeSpan.Zero));

        var occurrence = Assert.Single(results);
        Assert.Equal(new DateTimeOffset(2026, 5, 11, 10, 0, 0, TimeSpan.Zero), occurrence.Start);
        Assert.Equal(new DateTimeOffset(2026, 5, 11, 14, 0, 0, TimeSpan.Zero), occurrence.End);
    }

    [Fact]
    public void ExpandForRange_IncludesExceptionMovedIntoRangeFromOutsideSeriesWindow()
    {
        var master = new CalendarEvent
        {
            Id = "moved-in-series",
            GoogleEventId = "remote-moved-in-series",
            Title = "Series",
            Start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 10, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var movedException = new CalendarEvent
        {
            Id = "moved-in-exception",
            GoogleEventId = "remote-moved-in-exception",
            RecurringEventId = master.GoogleEventId,
            RecurringParentId = master.Id,
            OriginalStart = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            IsRecurrenceException = true,
            Title = "Moved into range",
            Start = new DateTimeOffset(2026, 5, 11, 15, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 16, 0, 0, TimeSpan.Zero)
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master, movedException],
            new DateTimeOffset(2026, 5, 11, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(2, results.Count);
        Assert.Contains(results, item => item.Title == "Moved into range" && item.Start == movedException.Start);
        Assert.Contains(results, item => item.Title == "Series" && item.Start == new DateTimeOffset(2026, 5, 11, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void ExpandForRange_ReplacesOccurrenceWithEditedException()
    {
        var master = new CalendarEvent
        {
            Id = "series-1",
            GoogleEventId = "remote-series",
            Title = "Daily standup",
            Start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 9, 30, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var exception = new CalendarEvent
        {
            Id = "exception-1",
            GoogleEventId = "remote-instance",
            RecurringEventId = "remote-series",
            RecurringParentId = "series-1",
            OriginalStart = new DateTimeOffset(2026, 5, 11, 9, 0, 0, TimeSpan.Zero),
            IsRecurrenceException = true,
            Title = "Moved standup",
            Start = new DateTimeOffset(2026, 5, 11, 15, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 15, 30, 0, TimeSpan.Zero)
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master, exception],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(3, results.Count);
        Assert.Contains(results, item => item.Title == "Moved standup" && item.Start.Hour == 15);
        Assert.DoesNotContain(results, item => item.Title == "Daily standup" && item.Start.Date == new DateTime(2026, 5, 11) && item.Start.Hour == 9);
    }

    [Fact]
    public void ExpandForRange_ReplacesGoogleExceptionMatchedByRemoteSeriesIdOnly()
    {
        var master = new CalendarEvent
        {
            Id = "g:primary:remote-series",
            GoogleEventId = "remote-series",
            Title = "Daily standup",
            Start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 9, 30, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var exception = new CalendarEvent
        {
            Id = "g:primary:remote-instance",
            GoogleEventId = "remote-instance",
            RecurringEventId = "remote-series",
            OriginalStart = new DateTimeOffset(2026, 5, 11, 9, 0, 0, TimeSpan.Zero),
            IsRecurrenceException = true,
            Title = "Moved standup",
            Start = new DateTimeOffset(2026, 5, 11, 15, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 15, 30, 0, TimeSpan.Zero)
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master, exception],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(3, results.Count);
        Assert.Single(results, item => item.Start.Date == new DateTime(2026, 5, 11));
        Assert.Contains(results, item => item.Title == "Moved standup" && item.Start.Hour == 15);
        Assert.DoesNotContain(results, item => item.Title == "Daily standup" && item.Start.Date == new DateTime(2026, 5, 11) && item.Start.Hour == 9);
    }

    [Fact]
    public void ExpandForRange_SuppressesDeletedOccurrenceException()
    {
        var master = new CalendarEvent
        {
            Id = "series-1",
            GoogleEventId = "remote-series",
            Title = "Workout",
            Start = new DateTimeOffset(2026, 5, 10, 6, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 7, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var deletedException = new CalendarEvent
        {
            Id = "exception-2",
            RecurringEventId = "remote-series",
            RecurringParentId = "series-1",
            OriginalStart = new DateTimeOffset(2026, 5, 11, 6, 0, 0, TimeSpan.Zero),
            IsRecurrenceException = true,
            IsDeleted = true,
            Title = "Workout",
            Start = new DateTimeOffset(2026, 5, 11, 6, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 7, 0, 0, TimeSpan.Zero)
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master, deletedException],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(2, results.Count);
        Assert.DoesNotContain(results, item => item.Start.Date == new DateTime(2026, 5, 11));
    }

    [Fact]
    public void ExpandForRange_SuppressesGoogleDeletedExceptionMatchedByRemoteSeriesIdOnly()
    {
        var master = new CalendarEvent
        {
            Id = "g:primary:remote-series",
            GoogleEventId = "remote-series",
            Title = "Workout",
            Start = new DateTimeOffset(2026, 5, 10, 6, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 7, 0, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var deletedException = new CalendarEvent
        {
            Id = "g:primary:remote-instance",
            RecurringEventId = "remote-series",
            OriginalStart = new DateTimeOffset(2026, 5, 11, 6, 0, 0, TimeSpan.Zero),
            IsRecurrenceException = true,
            IsDeleted = true,
            Title = "Workout",
            Start = new DateTimeOffset(2026, 5, 11, 6, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 7, 0, 0, TimeSpan.Zero)
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master, deletedException],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(2, results.Count);
        Assert.DoesNotContain(results, item => item.Start.Date == new DateTime(2026, 5, 11));
    }

    [Fact]
    public void ExpandForRange_ReplacesOccurrenceWithLocalParentOnlyException()
    {
        var master = new CalendarEvent
        {
            Id = "series-1",
            Title = "Daily standup",
            Start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 9, 30, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
        };
        var exception = new CalendarEvent
        {
            Id = "exception-1",
            RecurringParentId = "series-1",
            OriginalStart = new DateTimeOffset(2026, 5, 11, 9, 0, 0, TimeSpan.Zero),
            IsRecurrenceException = true,
            Title = "Moved standup",
            Start = new DateTimeOffset(2026, 5, 11, 15, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 11, 15, 30, 0, TimeSpan.Zero)
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master, exception],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(3, results.Count);
        Assert.Contains(results, item => item.Title == "Moved standup" && item.Start.Hour == 15);
        Assert.DoesNotContain(results, item => item.Title == "Daily standup" && item.Start.Date == new DateTime(2026, 5, 11) && item.Start.Hour == 9);
    }

    [Fact]
    public void ExpandForRange_EqualUpdatedAtDuplicateExceptionKeyKeepsFirstSourceRecord()
    {
        var start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero);
        var master = new CalendarEvent
        {
            Id = "tie-master-local",
            GoogleEventId = "tie-master-remote",
            CalendarId = "primary",
            Title = "Daily",
            Start = start,
            End = start.AddHours(1),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=2\"]"
        };
        var updatedAt = start.AddDays(-2);
        var first = new CalendarEvent
        {
            Id = "tie-first",
            CalendarId = "primary",
            RecurringParentId = master.Id,
            OriginalStart = start.AddDays(1),
            Start = start.AddDays(1).AddHours(2),
            End = start.AddDays(1).AddHours(3),
            UpdatedAt = updatedAt,
            IsRecurrenceException = true,
            Title = "first source record"
        };
        var second = new CalendarEvent
        {
            Id = "tie-second",
            CalendarId = "primary",
            RecurringEventId = master.GoogleEventId,
            OriginalStart = first.OriginalStart,
            Start = first.OriginalStart!.Value,
            End = first.OriginalStart.Value.AddHours(1),
            UpdatedAt = updatedAt,
            IsRecurrenceException = true,
            IsDeleted = true,
            Title = "later deleted duplicate"
        };

        var expanded = RecurrenceExpansionService.ExpandForRange(
            [master, first, second], start.Date, start.Date.AddDays(3));

        Assert.Contains(expanded, item => item.Id == first.Id && item.Title == first.Title);
        Assert.DoesNotContain(expanded, item => item.Id == second.Id);
        Assert.DoesNotContain(expanded, item => item.IsGeneratedOccurrence && item.Start == first.OriginalStart);
    }

    [Fact]
    public void ExpandForRange_DoesNotDuplicateExceptionWhenBothParentKeysAreEqual()
    {
        var start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero);
        var master = new CalendarEvent
        {
            Id = "same-parent-key",
            CalendarId = "primary",
            Title = "Malformed series",
            Start = start,
            End = start.AddHours(1),
            RecurrenceJson = "not valid recurrence"
        };
        var exception = new CalendarEvent
        {
            Id = "same-parent-exception",
            CalendarId = "primary",
            Title = "Moved exception",
            Start = start.AddDays(1),
            End = start.AddDays(1).AddHours(1),
            OriginalStart = start,
            RecurringParentId = master.Id,
            RecurringEventId = master.Id,
            IsRecurrenceException = true
        };

        var expanded = RecurrenceExpansionService.ExpandForRange(
            [master, exception], start.Date, start.Date.AddDays(3));

        Assert.Single(expanded, item => item.Id == exception.Id);
    }

    [Fact]
    public void ExpandForRange_HonorsTimedExDateOnMaster()
    {
        var master = new CalendarEvent
        {
            Id = "series-1",
            Title = "Daily standup",
            Start = new DateTimeOffset(2026, 5, 10, 9, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 5, 10, 9, 30, 0, TimeSpan.Zero),
            RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\",\"EXDATE:20260511T090000Z\"]"
        };

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 5, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 5, 13, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(2, results.Count);
        Assert.DoesNotContain(results, item => item.Start.Date == new DateTime(2026, 5, 11));
    }

    [Fact]
    public void ExpandForRange_DailyCountIsSeriesTotalBeforeRangeFilter()
    {
        var master = RecurringMaster("daily", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), "[\"RRULE:FREQ=DAILY;COUNT=3\"]");

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(results);
    }

    [Fact]
    public void ExpandForRange_WeeklyCountStopsBeforeThirdOccurrence()
    {
        var master = RecurringMaster("weekly", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), "[\"RRULE:FREQ=WEEKLY;COUNT=2\"]");

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal([new DateTime(2026, 1, 1), new DateTime(2026, 1, 8)], results.Select(item => item.Start.Date).ToArray());
    }

    [Fact]
    public void ExpandForRange_ByDayCountIsSeriesTotalBeforeRangeFilter()
    {
        var master = RecurringMaster("byday", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), "[\"RRULE:FREQ=WEEKLY;BYDAY=MO,WE;COUNT=2\"]");

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 1, 12, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(results);
    }

    [Fact]
    public void ExpandForRange_ByMonthDayCountIsSeriesTotalBeforeRangeFilter()
    {
        var master = RecurringMaster("bymonthday", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), "[\"RRULE:FREQ=MONTHLY;BYMONTHDAY=1,15;COUNT=2\"]");

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(results);
    }

    [Fact]
    public void ExpandForRange_YearlyCountIsSeriesTotalBeforeRangeFilter()
    {
        var master = RecurringMaster("yearly", new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero), "[\"RRULE:FREQ=YEARLY;COUNT=1\"]");

        var results = RecurrenceExpansionService.ExpandForRange(
            [master],
            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2028, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Empty(results);
    }

    private static CalendarEvent RecurringMaster(string id, DateTimeOffset start, string recurrenceJson)
    {
        return new CalendarEvent
        {
            Id = id,
            Title = id,
            Start = start,
            End = start.AddHours(1),
            RecurrenceJson = recurrenceJson
        };
    }
}
