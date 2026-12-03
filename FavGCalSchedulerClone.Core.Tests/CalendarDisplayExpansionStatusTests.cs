using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class CalendarDisplayExpansionStatusTests
{
    [Fact]
    public void Update_ExposesPartialDisplayUntilACompleteCalendarSnapshotArrives()
    {
        var status = new CalendarDisplayExpansionStatus();

        Assert.True(status.Update(wasTruncated: true));
        Assert.True(status.IsPartial);
        Assert.Equal(CalendarDisplayExpansionStatus.PartialDisplayMessage, status.WarningText);

        Assert.False(status.Update(wasTruncated: true));
        Assert.Equal(CalendarDisplayExpansionStatus.PartialDisplayMessage, status.WarningText);

        Assert.True(status.Update(wasTruncated: false));
        Assert.False(status.IsPartial);
        Assert.Empty(status.WarningText);
    }
}
