using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.App.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class TodoMarkerServiceTests
{
    [Theory]
    [InlineData("#todoB20%", "B", 20)]
    [InlineData("task #todof120%", "F", 100)]
    [InlineData("#todo0%", "", 0)]
    public void GetTodoMetadata_ParsesAndBoundsProgress(string text, string priority, int progress)
    {
        var metadata = TodoMarkerService.GetTodoMetadata(new CalendarEvent { Description = text });

        Assert.NotNull(metadata);
        Assert.Equal(priority, metadata.Priority);
        Assert.Equal(progress, metadata.Progress);
    }

    [Fact]
    public void UpdateTodoMarker_ReplacesMarkerAndPreservesMultilineBody()
    {
        const string body = "first line\r\n\r\nsecond line";

        var updated = TodoMarkerService.UpdateTodoMarker($"#todoC20%{Environment.NewLine}{body}", "A", 56);

        Assert.Equal($"#todoA56%{Environment.NewLine}{body}", updated);
        Assert.Equal(body, TodoMarkerService.GetTodoBodyForEditing(updated));
    }

    [Fact]
    public void CalendarEventTodoProjectionUsesCoreMarkerParser()
    {
        var calendarEvent = new CalendarEvent { Title = "#todoD100%", IsTodoLike = true };

        Assert.True(calendarEvent.IsTodoDone);
        Assert.Equal("D", calendarEvent.TodoPriority);
        Assert.Equal(100, calendarEvent.TodoProgress);
        Assert.Equal("100%", calendarEvent.TodoProgressText);
    }
}
