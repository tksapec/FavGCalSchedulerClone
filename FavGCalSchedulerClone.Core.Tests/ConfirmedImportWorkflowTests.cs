using FavGCalSchedulerClone.Application.Services;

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
}
