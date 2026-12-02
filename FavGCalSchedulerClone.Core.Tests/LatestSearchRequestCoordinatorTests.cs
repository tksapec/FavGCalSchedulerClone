using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class LatestSearchRequestCoordinatorTests
{
    [Fact]
    public void Begin_CancelsPreviousRequestAndOnlyLatestRequestIsCurrent()
    {
        using var coordinator = new LatestSearchRequestCoordinator();
        using var first = coordinator.Begin();
        using var second = coordinator.Begin();

        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(first.IsCurrent);
        Assert.False(second.Token.IsCancellationRequested);
        Assert.True(second.IsCurrent);
    }

    [Fact]
    public void DisposingPreviousRequestDoesNotReleaseNewerRequest()
    {
        using var coordinator = new LatestSearchRequestCoordinator();
        var first = coordinator.Begin();
        using var second = coordinator.Begin();

        first.Dispose();

        Assert.True(second.IsCurrent);
        Assert.False(second.Token.IsCancellationRequested);
    }

    [Fact]
    public void Invalidate_CancelsCurrentRequestAndRejectsItsResult()
    {
        using var coordinator = new LatestSearchRequestCoordinator();
        using var request = coordinator.Begin();

        coordinator.Invalidate();

        Assert.True(request.Token.IsCancellationRequested);
        Assert.False(request.IsCurrent);
    }

    [Fact]
    public void Dispose_CancelsCurrentRequestAndPreventsNewRequests()
    {
        var coordinator = new LatestSearchRequestCoordinator();
        using var request = coordinator.Begin();

        coordinator.Dispose();

        Assert.True(request.Token.IsCancellationRequested);
        Assert.False(request.IsCurrent);
        Assert.Throws<ObjectDisposedException>(() => { _ = coordinator.Begin(); });
    }
}
