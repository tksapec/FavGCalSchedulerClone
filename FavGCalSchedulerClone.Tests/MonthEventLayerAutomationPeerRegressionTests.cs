using System.Windows;
using System.Threading;
using FavGCalSchedulerClone.App.Controls;
using FavGCalSchedulerClone.App.Models;

namespace FavGCalSchedulerClone.Tests;

public sealed class MonthEventLayerAutomationPeerRegressionTests
{
    [Fact]
    public void SegmentChangesBeforeAutomationProviderCreationDoNotCrashTheWpfThread()
    {
        Assert.Null(RunSta(() =>
        {
            var layer = new MonthEventLayer();
            layer.Segments =
            [
                new CalendarEventSegment
                {
                    Event = new CalendarEvent { Id = "startup-event", CalendarId = "primary", Title = "予定" },
                    Date = new DateTime(2026, 12, 2),
                    Lane = 0
                }
            ];
        }));
    }

    [Fact]
    public void GetChildren_ReusesPeerForStableSegmentAcrossTreeReads()
    {
        Assert.Null(RunSta(() =>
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
        }));
    }

    private static Exception? RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(10)))
            return new TimeoutException("WPF STA test thread did not finish.");
        return failure;
    }
}
