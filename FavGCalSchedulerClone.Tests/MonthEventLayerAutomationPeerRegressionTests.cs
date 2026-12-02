using System.Windows;
using FavGCalSchedulerClone.App.Controls;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Tests;

public sealed class MonthEventLayerAutomationPeerRegressionTests
{
    [Fact]
    public void GetChildren_ReusesPeerForStableSegmentAcrossTreeReads()
    {
        var layer = new MonthEventLayer
        {
            Segments =
            [
                new CalendarEventSegment
                {
                    Event = new CalendarEvent { Id = "peer-event", CalendarId = "primary", Title = "予定" },
                    Date = new DateTime(2026, 12, 2),
                    Lane = 0,
                    IsSelected = true
                }
            ]
        };
        layer.Measure(new Size(180, 48));
        layer.Arrange(new Rect(0, 0, 180, 48));
        var peer = new MonthEventLayerAutomationPeer(layer);

        var firstRead = peer.GetChildren();
        var secondRead = peer.GetChildren();

        Assert.NotNull(firstRead);
        Assert.NotNull(secondRead);
        Assert.Single(firstRead!);
        Assert.Same(firstRead[0], secondRead![0]);
    }
}
