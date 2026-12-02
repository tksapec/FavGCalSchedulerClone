using FavGCalSchedulerClone.App.Models;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class QuickSearchPageStateTests
{
    [Fact]
    public void Apply_ReportsRangesAndNavigationForDatabasePages()
    {
        var state = new QuickSearchPageState();

        state.Apply(new CalendarEventSearchPage([], 430, 0, 200, true, false, "snapshot-1"));
        Assert.True(state.CanNextPage);
        Assert.False(state.CanPreviousPage);
        Assert.Equal("1–200 / 430件", state.RangeText);

        state.Apply(new CalendarEventSearchPage([], 430, 1, 200, true, false, "snapshot-1"));
        Assert.True(state.CanNextPage);
        Assert.True(state.CanPreviousPage);
        Assert.Equal("201–400 / 430件", state.RangeText);

        state.Apply(new CalendarEventSearchPage([], 430, 2, 200, true, false, "snapshot-1"));
        Assert.False(state.CanNextPage);
        Assert.True(state.CanPreviousPage);
        Assert.Equal("401–430 / 430件", state.RangeText);
    }

    [Fact]
    public void Apply_ResetsAfterSnapshotInvalidationAndLabelsPartialRecurrenceResults()
    {
        var state = new QuickSearchPageState();
        state.Apply(new CalendarEventSearchPage([], 430, 2, 200, true, false, "old"));

        state.Apply(new CalendarEventSearchPage([], 12, 0, 200, true, false, "new", WasInvalidated: true));
        Assert.Equal(0, state.PageIndex);
        Assert.Equal("1–12 / 12件", state.RangeText);
        Assert.Contains("データ更新のため先頭ページへ戻りました", state.StatusText);

        state.Apply(new CalendarEventSearchPage([], 50_000, 1, 200, false, true, "recurrence"));
        Assert.Contains("一部のみ表示", state.StatusText);
        Assert.Equal("201–400 / 50,000件", state.RangeText);
    }

    [Fact]
    public void Reset_ClearsNavigationAndSnapshot()
    {
        var state = new QuickSearchPageState();
        state.Apply(new CalendarEventSearchPage([], 201, 1, 200, true, false, "snapshot"));

        state.Reset();

        Assert.Equal(0, state.PageIndex);
        Assert.Equal(0, state.TotalCount);
        Assert.Null(state.SnapshotToken);
        Assert.False(state.CanPreviousPage);
        Assert.False(state.CanNextPage);
    }
}
