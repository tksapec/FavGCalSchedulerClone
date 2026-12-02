using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class AsyncOperationTrackerTests
{
    [Fact]
    public async Task StopAsync_CancelsAndDrainsActiveOperationsAndRejectsNewWork()
    {
        using var tracker = new AsyncOperationTracker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = tracker.TryStart(async _ =>
        {
            entered.SetResult();
            await release.Task;
        });
        Assert.NotNull(operation);
        await entered.Task;

        var stopping = tracker.StopAsync();
        Assert.True(tracker.IsStopping);
        Assert.Null(tracker.TryStart(_ => Task.CompletedTask));
        Assert.False(stopping.IsCompleted);
        release.SetResult();
        await stopping;

        Assert.True(operation!.IsCompleted);
    }

    [Fact]
    public async Task StopAsync_PropagatesCancellationToCooperativeOperation()
    {
        using var tracker = new AsyncOperationTracker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = tracker.TryStart(async token =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { canceled.SetResult(); throw; }
        });
        await entered.Task;

        await tracker.StopAsync();

        Assert.True(canceled.Task.IsCompleted);
        Assert.True(operation!.IsCanceled);
    }

    [Fact]
    public async Task ConcurrentStopAsyncCallsShareTheSameDrainBoundary()
    {
        using var tracker = new AsyncOperationTracker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = tracker.TryStart(async _ =>
        {
            entered.SetResult();
            await release.Task;
        });
        await entered.Task;

        var firstStop = tracker.StopAsync();
        var secondStop = tracker.StopAsync();
        release.SetResult();
        await Task.WhenAll(firstStop, secondStop);
        await operation!;
    }

    [Fact]
    public async Task StopAsync_DrainsEveryOperationBeforeReportingAFault()
    {
        using var tracker = new AsyncOperationTracker();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failingOperation = tracker.TryStart(async _ =>
        {
            entered.SetResult();
            await release.Task;
            throw new InvalidOperationException("synthetic");
        });
        _ = tracker.TryStart(async _ =>
        {
            await release.Task;
        });
        await entered.Task;

        var stopping = tracker.StopAsync();
        Assert.False(stopping.IsCompleted);
        release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => stopping);
        await Assert.ThrowsAsync<InvalidOperationException>(() => failingOperation!);
    }
}
