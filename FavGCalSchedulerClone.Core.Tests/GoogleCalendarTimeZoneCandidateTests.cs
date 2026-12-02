using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class GoogleCalendarTimeZoneCandidateTests
{
    [Fact]
    public void AmbiguousWallClock_OffersBothInstantsInChronologicalOrderAndRetainsChoice()
    {
        var wallClock = new DateTime(2026, 11, 1, 1, 30, 0);

        var candidates = GoogleCalendarTimeZone.GetDateTimeOffsetCandidates(wallClock, "America/Los_Angeles");

        Assert.Equal(2, candidates.Count);
        Assert.Equal(TimeSpan.FromHours(-7), candidates[0].Offset);
        Assert.Equal(TimeSpan.FromHours(-8), candidates[1].Offset);
        Assert.True(candidates[0] < candidates[1]);
        Assert.True(GoogleCalendarTimeZone.TryCreateDateTimeOffset(
            wallClock, "America/Los_Angeles", candidates[1].Offset, out var selected));
        Assert.Equal(candidates[1], selected);
    }

    [Fact]
    public void InvalidAndOrdinaryWallClock_ReturnNoCandidateOrOneCandidate()
    {
        Assert.Empty(GoogleCalendarTimeZone.GetDateTimeOffsetCandidates(
            new DateTime(2026, 3, 8, 2, 30, 0), "America/Los_Angeles"));
        Assert.Single(GoogleCalendarTimeZone.GetDateTimeOffsetCandidates(
            new DateTime(2026, 3, 8, 3, 30, 0), "America/Los_Angeles"));
    }
}
