namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Owns cancellable background operations and drains them before shutdown.</summary>
public sealed class AsyncOperationTracker : IDisposable
{
    private readonly object _sync = new();
    private readonly HashSet<Task> _operations = [];
    private readonly CancellationTokenSource _stopping = new();
    private bool _isStopping;
    private bool _disposed;

    public bool IsStopping
    {
        get { lock (_sync) return _isStopping; }
    }

    public Task? TryStart(Func<CancellationToken, Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        TaskCompletionSource completion;
        Task trackedTask;
        CancellationToken stoppingToken;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isStopping) return null;
            stoppingToken = _stopping.Token;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            trackedTask = completion.Task;
            _operations.Add(trackedTask);
        }

        _ = ExecuteAsync(operation, completion, trackedTask, stoppingToken);
        return trackedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task[] pending;
        lock (_sync)
        {
            if (_disposed) return;
            _isStopping = true;
            pending = [.. _operations];
        }

        try { _stopping.Cancel(); }
        catch (ObjectDisposedException) { }
        try
        {
            await Task.WhenAll(pending).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _isStopping = true;
        }

        try { _stopping.Cancel(); }
        catch (ObjectDisposedException) { }
        _stopping.Dispose();
    }

    private async Task ExecuteAsync(Func<CancellationToken, Task> operation, TaskCompletionSource completion, Task trackedTask, CancellationToken stoppingToken)
    {
        try
        {
            await operation(stoppingToken).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested)
        {
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
        finally
        {
            lock (_sync) _operations.Remove(trackedTask);
        }
    }
}
