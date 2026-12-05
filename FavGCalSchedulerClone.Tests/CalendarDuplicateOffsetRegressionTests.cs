using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Tests;

public sealed class CalendarDuplicateOffsetRegressionTests : IDisposable
{
    private readonly TestTempDirectory _temporaryFiles = new("renewal-calendar-duplicate-offset");

    [Fact]
    public async Task FindDuplicateEventAsync_MatchesSameTimedInstantWithDifferentOffsets()
    {
        var repository = new CalendarRepository(Path.Combine(_temporaryFiles.RootPath, "calendar.db"));
        await repository.InitializeAsync();
        var stored = new CalendarEvent
        {
            Id = "offset-duplicate-source",
            CalendarId = "work",
            Title = "Offset duplicate",
            Location = "Room A",
            Start = new DateTimeOffset(2026, 1, 2, 9, 0, 0, TimeSpan.FromHours(9)),
            End = new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.FromHours(9))
        };
        await repository.SaveEventAsync(stored);
        var candidate = new CalendarEvent
        {
            CalendarId = "work",
            Title = stored.Title,
            Location = stored.Location,
            Start = new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            End = new DateTimeOffset(2026, 1, 2, 1, 0, 0, TimeSpan.Zero)
        };

        var duplicate = await repository.FindDuplicateEventAsync(candidate);

        Assert.NotNull(duplicate);
        Assert.Equal(stored.Id, duplicate!.Id);
    }

    public void Dispose() => _temporaryFiles.Dispose();
}
