using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class CalendarEventTests
{
    [Fact]
    public void RecurrenceJson_RemovesNullEntriesButPreservesMalformedLegacyJson()
    {
        var eventWithNull = new CalendarEvent { RecurrenceJson = "[\"RRULE:FREQ=DAILY\",null]" };
        var malformed = new CalendarEvent { RecurrenceJson = "not-json-null" };

        Assert.Equal("[\"RRULE:FREQ=DAILY\"]", eventWithNull.RecurrenceJson);
        Assert.Equal("not-json-null", malformed.RecurrenceJson);
    }

    [Fact]
    public void NormalizeReminderMinutes_FiltersNegativeValuesAndDeduplicatesInOrder()
    {
        var normalized = CalendarEvent.NormalizeReminderMinutes([30, -1, 10, 30, 0]);

        Assert.Equal([0, 10, 30], normalized);
    }
}
