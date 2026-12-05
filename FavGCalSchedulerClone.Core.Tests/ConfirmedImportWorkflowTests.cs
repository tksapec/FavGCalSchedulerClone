using FavGCalSchedulerClone.Application.Services;
using System.Collections.Concurrent;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class ConfirmedImportWorkflowTests
{
    [Fact]
    public async Task RunAsync_RequiresExplicitAnalysisBeforeAnyImportAction()
    {
        var validationCalls = 0;
        var actionCalls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => ConfirmedImportWorkflow.RunAsync<string, int>(
            null,
            (_, _) => { validationCalls++; return Task.CompletedTask; },
            (_, _) => { actionCalls++; return Task.FromResult(1); }));

        Assert.Equal(0, validationCalls);
        Assert.Equal(0, actionCalls);
    }

    [Fact]
    public async Task RunAsync_DoesNotRunImportActionWhenSnapshotValidationFails()
    {
        var actionCalls = 0;
        var failure = new InvalidDataException("synthetic stale analysis");

        var thrown = await Assert.ThrowsAsync<InvalidDataException>(() => ConfirmedImportWorkflow.RunAsync(
            new object(),
            (_, _) => Task.FromException(failure),
            (_, _) => { actionCalls++; return Task.FromResult(1); }));

        Assert.Same(failure, thrown);
        Assert.Equal(0, actionCalls);
    }

    [Fact]
    public async Task RunAsync_RunsPreflightBeforeAnyImportAction()
    {
        var order = new List<string>();

        var result = await ConfirmedImportWorkflow.RunAsync(
            new object(),
            (_, _) => { order.Add("validate"); return Task.CompletedTask; },
            (_, _) => { order.Add("import"); return Task.FromResult(7); });

        Assert.Equal(7, result);
        Assert.Equal(["validate", "import"], order);
    }

    [Fact]
    public async Task RunAsync_HonorsCancellationBeforeImportAction()
    {
        using var cancellation = new CancellationTokenSource();
        var actionCalls = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ConfirmedImportWorkflow.RunAsync(
            new object(),
            (_, _) => { cancellation.Cancel(); return Task.CompletedTask; },
            (_, _) => { actionCalls++; return Task.FromResult(1); },
            cancellation.Token));

        Assert.Equal(0, actionCalls);
    }

    [Fact]
    public async Task RunAsync_DoesNotImportWhenConfirmedSnapshotWasAlreadyConsumed()
    {
        var analysis = new object();
        var importCalls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => ConfirmedImportWorkflow.RunAsync(
            analysis,
            (_, _) => Task.CompletedTask,
            (_, _) => { importCalls++; return Task.FromResult(1); },
            claimConfirmedAnalysis: _ => false));

        Assert.Equal(0, importCalls);
    }

    [Fact]
    public void RunAsync_ResumesImportCallbackOnCallerSynchronizationContextAfterAsyncValidation()
    {
        var originalContext = SynchronizationContext.Current;
        var callerContext = new PumpingSynchronizationContext();
        var callerThreadId = Environment.CurrentManagedThreadId;
        SynchronizationContext.SetSynchronizationContext(callerContext);
        SynchronizationContext? callbackContext = null;
        var callbackThreadId = -1;

        try
        {
            var run = ConfirmedImportWorkflow.RunAsync(
                new object(),
                (_, _) => Task.Run(async () => await Task.Delay(25)),
                (_, _) =>
                {
                    callbackContext = SynchronizationContext.Current;
                    callbackThreadId = Environment.CurrentManagedThreadId;
                    return Task.FromResult(1);
                });

            callerContext.PumpUntil(run, TimeSpan.FromSeconds(5));

            Assert.True(run.IsCompletedSuccessfully);
            Assert.Same(callerContext, callbackContext);
            Assert.Equal(callerThreadId, callbackThreadId);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
            callerContext.Dispose();
        }
    }

    private sealed class PumpingSynchronizationContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _callbacks = new();

        public override void Post(SendOrPostCallback callback, object? state) => _callbacks.Add((callback, state));

        public void PumpUntil(Task task, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (!task.IsCompleted)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    throw new TimeoutException("Synchronization-context callback did not complete in time.");
                if (!_callbacks.TryTake(out var work, remaining < TimeSpan.FromMilliseconds(25) ? remaining : TimeSpan.FromMilliseconds(25)))
                    continue;
                work.Callback(work.State);
            }
        }

        public void Dispose() => _callbacks.Dispose();
    }
}
