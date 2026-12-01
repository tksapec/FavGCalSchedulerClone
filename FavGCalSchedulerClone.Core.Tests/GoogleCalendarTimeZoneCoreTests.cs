using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class GoogleCalendarTimeZoneCoreTests
{
    [Fact]
    public void TryCreateDateTimeOffset_RejectsInvalidDstWallClock()
    {
        var wallClock = new DateTime(2026, 3, 8, 2, 30, 0, DateTimeKind.Unspecified);

        var success = GoogleCalendarTimeZone.TryCreateDateTimeOffset(
            wallClock,
            "America/New_York",
            TimeSpan.FromHours(-5),
            out _);

        Assert.False(success);
    }

    [Fact]
    public void TryCreateDateTimeOffset_UsesPreferredOffsetInAmbiguousDstHour()
    {
        var wallClock = new DateTime(2026, 11, 1, 1, 30, 0, DateTimeKind.Unspecified);

        var success = GoogleCalendarTimeZone.TryCreateDateTimeOffset(
            wallClock,
            "America/New_York",
            TimeSpan.FromHours(-5),
            out var result);

        Assert.True(success);
        Assert.Equal(TimeSpan.FromHours(-5), result.Offset);
        Assert.Equal(wallClock, result.DateTime);
    }
}
