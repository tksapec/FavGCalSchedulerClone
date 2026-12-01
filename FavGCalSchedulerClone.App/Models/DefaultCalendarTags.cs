namespace FavGCalSchedulerClone.App.Models;

public static class DefaultCalendarTags
{
    public static IReadOnlyList<CalendarTag> All { get; } =
    [
        new() { Name = "#holiday", Color = "#FCA5A5", Priority = 100 },
        new() { Name = "#workday", Color = "#FFFFFF", Priority = 95 }
    ];
}
