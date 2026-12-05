using System.Diagnostics;
using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;
using Xunit.Abstractions;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class RecurrenceExpansionPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void ExpandForRange_ReportsStableLargeSeriesAllocationAndLatencyBaseline()
    {
        const int seriesCount = 3_000;
        var rangeStart = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var rangeEnd = rangeStart.AddDays(5);
        var events = CreateData(seriesCount, rangeStart);

        // Warm the JIT and recurrence parser before collecting comparable steady-state samples.
        for (var i = 0; i < 2; i++)
        {
            _ = RecurrenceExpansionService.ExpandForRangeDetailed(events, rangeStart, rangeEnd, 50_000);
        }

        var milliseconds = new List<double>();
        var allocations = new List<long>();
        for (var iteration = 0; iteration < 5; iteration++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            var result = RecurrenceExpansionService.ExpandForRangeDetailed(events, rangeStart, rangeEnd, 50_000);
            timer.Stop();
            allocations.Add(GC.GetAllocatedBytesForCurrentThread() - before);
            milliseconds.Add(timer.Elapsed.TotalMilliseconds);
            Assert.False(result.WasTruncated);
            Assert.Equal(seriesCount * 3, result.Events.Count);
            Assert.Equal(result.Events.OrderBy(item => item.Start), result.Events);
            Assert.Equal(seriesCount, result.Events.Count(item => item.Title == "winning exception"));
            Assert.DoesNotContain(result.Events, item => item.Title == "deleted older exception");
        }

        milliseconds.Sort();
        allocations.Sort();
        output.WriteLine($"series={seriesCount}; events_in={events.Count}; result={seriesCount * 3}; iterations=5; elapsed_ms_min_median_max={milliseconds[0]:F2}/{milliseconds[2]:F2}/{milliseconds[4]:F2}; allocated_bytes_median={allocations[2]}");
    }

    private static List<CalendarEvent> CreateData(int seriesCount, DateTimeOffset start)
    {
        var events = new List<CalendarEvent>(seriesCount * 3);
        for (var index = 0; index < seriesCount; index++)
        {
            var localId = $"series-{index:D5}";
            var remoteId = $"remote-{index:D5}";
            var calendarId = $"calendar-{index % 7}";
            var seriesStart = start.AddMinutes(index % 720);
            var exceptionStart = seriesStart.AddDays(1);
            events.Add(new CalendarEvent
            {
                Id = localId,
                GoogleEventId = remoteId,
                CalendarId = calendarId,
                Title = "master",
                Start = seriesStart,
                End = seriesStart.AddHours(1),
                RecurrenceJson = "[\"RRULE:FREQ=DAILY;COUNT=3\"]"
            });
            events.Add(new CalendarEvent
            {
                Id = $"exception-old-{index:D5}",
                CalendarId = calendarId,
                Title = "deleted older exception",
                Start = exceptionStart,
                End = exceptionStart.AddHours(1),
                OriginalStart = exceptionStart,
                RecurringParentId = localId,
                IsRecurrenceException = true,
                IsDeleted = true,
                UpdatedAt = seriesStart
            });
            events.Add(new CalendarEvent
            {
                Id = $"exception-new-{index:D5}",
                CalendarId = calendarId,
                Title = "winning exception",
                Start = exceptionStart.AddHours(2),
                End = exceptionStart.AddHours(3),
                OriginalStart = exceptionStart,
                RecurringEventId = remoteId,
                IsRecurrenceException = true,
                UpdatedAt = seriesStart.AddSeconds(1)
            });
        }

        return events;
    }
}
