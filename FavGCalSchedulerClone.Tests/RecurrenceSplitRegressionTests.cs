using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Tests;

public sealed class RecurrenceSplitRegressionTests
{
    [Fact]
    public void BuildSplitSourceRecurrenceJson_PreservesUnsupportedRulePartsAndOnlyAdjustsCount()
    {
        var master = CreateMaster("[\"RRULE:FREQ=MONTHLY;BYDAY=MO;BYSETPOS=1;WKST=MO;COUNT=6\"]");
        var splitStart = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);

        var result = RecurrenceRuleHelper.BuildSplitSourceRecurrenceJson(master, splitStart);

        Assert.Contains("BYDAY=MO", result);
        Assert.Contains("BYSETPOS=1", result);
        Assert.Contains("WKST=MO", result);
        Assert.Contains("COUNT=2", result);
        Assert.DoesNotContain("COUNT=6", result);
    }

    [Fact]
    public void BuildSplitFutureRecurrenceJson_PreservesOrdinalByDayAndOtherRuleParts()
    {
        var master = CreateMaster("[\"RRULE:FREQ=MONTHLY;BYDAY=-1MO;BYSETPOS=-1;WKST=MO;COUNT=6\"]", day: 26);
        var splitStart = new DateTimeOffset(2026, 3, 30, 9, 0, 0, TimeSpan.Zero);

        var result = RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(master, splitStart);

        Assert.Contains("BYDAY=-1MO", result);
        Assert.Contains("BYSETPOS=-1", result);
        Assert.Contains("WKST=MO", result);
        Assert.Contains("COUNT=4", result);
    }

    [Fact]
    public void SplitCount_IncludesExcludedRRuleOccurrencesBeforeSplitPoint()
    {
        var master = CreateMaster(
            "[\"RRULE:FREQ=DAILY;COUNT=5\",\"EXDATE:20260102T090000Z\"]",
            day: 1);
        var splitStart = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero);

        var source = RecurrenceRuleHelper.BuildSplitSourceRecurrenceJson(master, splitStart);
        var future = RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(master, splitStart);

        Assert.Contains("COUNT=3", source);
        Assert.Contains("EXDATE:20260102T090000Z", source);
        Assert.Contains("COUNT=2", future);
        Assert.Contains("EXDATE:20260102T090000Z", future);
    }

    [Fact]
    public void SplitPartitionsRDatesByAbsoluteTimeAndPreservesValueAndTimeZoneHeaders()
    {
        var master = CreateMaster(
            "[\"RRULE:FREQ=DAILY;COUNT=5\",\"RDATE;TZID=Asia/Tokyo:20260102T180000,20260105T180000,20260109T180000\",\"RDATE;VALUE=DATE:20260103,20260107\"]",
            day: 1);
        master.Start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.FromHours(9));
        master.End = master.Start.AddHours(1);
        master.StartTimeZoneId = "Asia/Tokyo";
        var splitStart = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.FromHours(9));

        var source = RecurrenceRuleHelper.BuildSplitSourceRecurrenceJson(master, splitStart);
        var future = RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(master, splitStart);

        Assert.Contains("RDATE;TZID=Asia/Tokyo:20260102T180000", source);
        Assert.DoesNotContain("20260105T180000", source);
        Assert.DoesNotContain("20260109T180000", source);
        Assert.Contains("RDATE;TZID=Asia/Tokyo:20260105T180000,20260109T180000", future);
        Assert.DoesNotContain("20260102T180000", future);
        Assert.Contains("RDATE;VALUE=DATE:20260103", source);
        Assert.Contains("RDATE;VALUE=DATE:20260107", future);
    }

    [Fact]
    public void SplitPartitionsRDateOnlySeriesAndRejectsUnparseableRDateValues()
    {
        var rDateOnly = CreateMaster("[\"RDATE:20260102T090000Z,20260105T090000Z\"]", day: 1);
        var splitStart = new DateTimeOffset(2026, 1, 4, 9, 0, 0, TimeSpan.Zero);

        var source = RecurrenceRuleHelper.BuildSplitSourceRecurrenceJson(rDateOnly, splitStart);
        var future = RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(rDateOnly, splitStart);

        Assert.Contains("20260102T090000Z", source);
        Assert.DoesNotContain("20260105T090000Z", source);
        Assert.Contains("20260105T090000Z", future);
        Assert.DoesNotContain("20260102T090000Z", future);

        var unsupported = CreateMaster("[\"RRULE:FREQ=DAILY;COUNT=5\",\"RDATE:20260105T090000Z/PT1H\"]", day: 1);
        Assert.Throws<InvalidDataException>(() => RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(unsupported, splitStart));
    }

    [Fact]
    public void SplitAtRDateNotGeneratedByRRuleFailsClosed()
    {
        var master = CreateMaster(
            "[\"RRULE:FREQ=WEEKLY;COUNT=3\",\"RDATE:20260103T090000Z\"]",
            day: 1);
        var splitStart = new DateTimeOffset(2026, 1, 3, 9, 0, 0, TimeSpan.Zero);

        Assert.Throws<InvalidOperationException>(() =>
            RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(master, splitStart));
    }

    [Fact]
    public void SplitAtRDateDoesNotKeepSplitOccurrenceAsASeparateFutureRDate()
    {
        var master = CreateMaster("[\"RDATE:20260102T090000Z,20260105T090000Z,20260108T090000Z\"]", day: 1);
        var splitStart = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);

        var future = RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(master, splitStart);

        Assert.DoesNotContain("20260105T090000Z", future);
        Assert.Contains("20260102T090000Z", RecurrenceRuleHelper.BuildSplitSourceRecurrenceJson(master, splitStart));

        var editedFuture = CreateMaster(future!, day: 6);
        var expanded = RecurrenceSetExpander.ExpandOccurrences(
            editedFuture,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero),
            out _);

        Assert.Equal(
            [new DateTimeOffset(2026, 1, 6, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 1, 8, 9, 0, 0, TimeSpan.Zero)],
            expanded);
    }

    [Fact]
    public void ValueDateAtSplitBoundaryIsComparedAsLocalDateAcrossDaylightSavingOffsets()
    {
        var master = CreateMaster("[\"RDATE;VALUE=DATE:20261201\"]", day: 1);
        master.Start = new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.FromHours(-4));
        master.End = master.Start.AddHours(1);
        master.StartTimeZoneId = "America/New_York";
        var splitStart = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(-5));

        var source = RecurrenceRuleHelper.BuildSplitSourceRecurrenceJson(master, splitStart);
        var future = RecurrenceRuleHelper.BuildSplitFutureRecurrenceJson(master, splitStart);

        Assert.DoesNotContain("20261201", source ?? string.Empty);
        Assert.DoesNotContain("20261201", future ?? string.Empty);
    }

    private static CalendarEvent CreateMaster(string recurrenceJson, int day = 5) => new()
    {
        Id = "split-master",
        CalendarId = "primary",
        Title = "Split series",
        Start = new DateTimeOffset(2026, 1, day, 9, 0, 0, TimeSpan.Zero),
        End = new DateTimeOffset(2026, 1, day, 10, 0, 0, TimeSpan.Zero),
        RecurrenceJson = recurrenceJson
    };
}
