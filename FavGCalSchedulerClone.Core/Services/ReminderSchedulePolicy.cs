namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Pure reminder time calculations that can be exercised without WPF.</summary>
public static class ReminderSchedulePolicy
{
    public static DateTimeOffset GetEventReminderTime(DateTimeOffset eventStart, bool isAllDay, int reminderMinutes, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        var baseTime = isAllDay ? AtLocalTime(eventStart.Date, new TimeSpan(9, 0, 0), timeZone) : eventStart;
        return baseTime.AddMinutes(-reminderMinutes);
    }

    public static DateTimeOffset GetTodoReminderTime(DateTime dueDate, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return AtLocalTime(dueDate.Date, new TimeSpan(8, 15, 0), timeZone);
    }

    public static bool IsPast(DateTimeOffset eventStart, DateTimeOffset eventEnd, bool isAllDay,
        DateTimeOffset current, int reminderMinutes, TimeSpan zeroMinuteGracePeriod)
    {
        if (isAllDay) return eventEnd <= current;
        return eventStart < current.Subtract(reminderMinutes == 0 ? zeroMinuteGracePeriod : TimeSpan.Zero);
    }

    private static DateTimeOffset AtLocalTime(DateTime date, TimeSpan localTime, TimeZoneInfo timeZone)
    {
        var local = DateTime.SpecifyKind(date.Date.Add(localTime), DateTimeKind.Unspecified);
        for (var minute = 0; timeZone.IsInvalidTime(local) && minute < 180; minute++) local = local.AddMinutes(1);
        if (timeZone.IsInvalidTime(local)) throw new ArgumentException("The selected local reminder time falls in a timezone gap.", nameof(date));
        if (timeZone.IsAmbiguousTime(local)) return new DateTimeOffset(local, timeZone.GetAmbiguousTimeOffsets(local).Max());
        return new DateTimeOffset(local, timeZone.GetUtcOffset(local));
    }
}
