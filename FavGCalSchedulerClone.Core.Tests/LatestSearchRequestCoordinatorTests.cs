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
    public void TokenRemainsSafeToReadAfterRequestDisposal()
    {
        using var coordinator = new LatestSearchRequestCoordinator();
        var request = coordinator.Begin();
        var token = request.Token;

        request.Dispose();

        Assert.Equal(token, request.Token);
        Assert.False(request.IsCurrent);
        request.Dispose();
    }

    [Fact]
    public async Task ConcurrentTokenAccessAndReleaseIsSafe()
    {
        using var coordinator = new LatestSearchRequestCoordinator();
        var request = coordinator.Begin();
        using var start = new Barrier(2);
        var reading = Task.Run(() =>
        {
            start.SignalAndWait();
            for (var index = 0; index < 1000; index++) _ = request.Token;
        });
        var releasing = Task.Run(() =>
        {
            start.SignalAndWait();
            request.Dispose();
        });

        await Task.WhenAll(reading, releasing);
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
