using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class EventSearchPagingTests
{
    [Theory]
    [InlineData(0, 200, 1, 0, 0)]
    [InlineData(1, 200, 1, 1, 1)]
    [InlineData(400, 200, 2, 200, 201)]
    [InlineData(401, 200, 3, 200, 201)]
    public void Paging_ProvidesStablePageBoundariesAndReset(int count, int size, int expectedPages, int expectedLast, int expectedSecondFirst)
    {
        var paging = new EventSearchPaging<int>(size);
        paging.Reset(Enumerable.Range(1, count));

        Assert.Equal(expectedPages, paging.PageCount);
        Assert.Equal(count, paging.TotalCount);
        Assert.Equal(count == 0 ? 0 : 1, paging.FirstItemNumber);
        Assert.Equal(expectedLast, paging.LastItemNumber);
        Assert.False(paging.MovePrevious());
        if (expectedPages > 1)
        {
            Assert.True(paging.MoveNext());
            Assert.Equal(expectedSecondFirst, paging.FirstItemNumber);
        }
        paging.Reset([99]);
        Assert.Equal(0, paging.PageIndex);
        Assert.Equal([99], paging.CurrentItems);
    }
}
