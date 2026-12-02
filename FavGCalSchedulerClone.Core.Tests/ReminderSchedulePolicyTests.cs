using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ReminderSchedulePolicyTests
{
    [Fact]
    public void EventReminderTime_PreservesTimedAndAllDayDefaults()
    {
        var timed = new DateTimeOffset(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        Assert.Equal(timed.AddMinutes(-15), ReminderSchedulePolicy.GetEventReminderTime(timed, false, 15, TimeZoneInfo.Utc));
        Assert.Equal(new DateTimeOffset(2026, 3, 4, 9, 0, 0, TimeSpan.Zero),
            ReminderSchedulePolicy.GetEventReminderTime(timed, true, 0, TimeZoneInfo.Utc));
    }

    [Fact]
    public void TodoReminderTime_Is0815InTheSelectedTimezone()
    {
        var tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        Assert.Equal(new DateTimeOffset(2026, 3, 4, 8, 15, 0, TimeSpan.FromHours(9)),
            ReminderSchedulePolicy.GetTodoReminderTime(new DateTime(2026, 3, 4), tokyo));
    }

    [Fact]
    public void IsPast_PreservesTimedZeroMinuteGraceAndAllDayEndBoundary()
    {
        var current = new DateTimeOffset(2026, 3, 4, 10, 0, 0, TimeSpan.Zero);
        Assert.False(ReminderSchedulePolicy.IsPast(current.AddMinutes(-1), current.AddMinutes(30), false, current, 0, TimeSpan.FromMinutes(1)));
        Assert.True(ReminderSchedulePolicy.IsPast(current.AddMinutes(-1), current.AddMinutes(30), false, current, 5, TimeSpan.FromMinutes(1)));
        Assert.True(ReminderSchedulePolicy.IsPast(current.AddDays(-1), current, true, current, 0, TimeSpan.FromMinutes(1)));
    }
}
