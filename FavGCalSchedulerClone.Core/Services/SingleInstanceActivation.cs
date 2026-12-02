using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace FavGCalSchedulerClone.Core.Services;

/// <summary>Accepts only a fixed, bounded request to activate the current process.</summary>
public sealed class SingleInstanceActivationServer : IAsyncDisposable
{
    private static readonly byte[] ActivationPayload = Encoding.ASCII.GetBytes("FGCA");
    private const byte Accepted = 1;
    private const int MaximumPipeNameLength = 200;
    private readonly Func<CancellationToken, Task<bool>> _activate;
    private readonly TimeSpan _requestTimeout;
    private readonly Action<Exception>? _listenerFailure;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleLock = new();
    private Task? _runTask;
    private Task? _disposeTask;
    private bool _started;
    private bool _disposed;

    public SingleInstanceActivationServer(
        string pipeName,
        Func<CancellationToken, Task<bool>> activate,
        TimeSpan? requestTimeout = null,
        Action<Exception>? listenerFailure = null)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > MaximumPipeNameLength
            || pipeName.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
        {
            throw new ArgumentException("Pipe name contains unsupported characters or is too long.", nameof(pipeName));
        }
        PipeName = pipeName;
        _activate = activate ?? throw new ArgumentNullException(nameof(activate));
        _listenerFailure = listenerFailure;
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(2);
        if (_requestTimeout <= TimeSpan.Zero || _requestTimeout > TimeSpan.FromSeconds(10))
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }
    }

    public string PipeName { get; }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SingleInstanceActivationServer));
            if (_started) throw new InvalidOperationException("The activation server has already been started.");
            _started = true;
            _runTask = Task.Run(RunAsync);
        }
    }

    public void RequestStop()
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
        }
        try { _stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        RequestStop();
        Task? runTask;
        lock (_lifecycleLock) runTask = _runTask;
        if (runTask is null) return;
        try
        {
            await runTask.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The listener owns no application data. Its bounded callback is canceled on stop.
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
        {
            if (_disposeTask is not null) return new ValueTask(_disposeTask);
            _disposed = true;
            _disposeTask = DisposeCoreAsync(_runTask);
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync(Task? runTask)
    {
        try
        {
            _stop.Cancel();
            if (runTask is not null)
            {
                try { await runTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
        }
        finally
        {
            _stop.Dispose();
        }
    }

    private async Task RunAsync()
    {
        var retryDelay = TimeSpan.FromMilliseconds(50);
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    inBufferSize: ActivationPayload.Length,
                    outBufferSize: 1);
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                retryDelay = TimeSpan.FromMilliseconds(50);
                await HandleConnectionAsync(pipe, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (IOException)
            {
                // Malformed or disconnected clients cannot terminate the primary app listener.
                try { await Task.Delay(retryDelay, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
                retryDelay = TimeSpan.FromMilliseconds(Math.Min(1000, retryDelay.TotalMilliseconds * 2));
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (!_stop.IsCancellationRequested)
                {
                    try { _listenerFailure?.Invoke(ex); }
                    catch { }
                }
                return;
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken stopToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
        timeout.CancelAfter(_requestTimeout);
        var payload = new byte[ActivationPayload.Length];
        var accepted = false;
        try
        {
            await pipe.ReadExactlyAsync(payload, timeout.Token).ConfigureAwait(false);
            if (payload.AsSpan().SequenceEqual(ActivationPayload))
            {
                accepted = await _activate(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (stopToken.IsCancellationRequested) return;
        }
        catch (IOException)
        {
            return;
        }
        catch
        {
            accepted = false;
        }

        if (pipe.IsConnected && !stopToken.IsCancellationRequested)
        {
            await pipe.WriteAsync(new[] { accepted ? Accepted : (byte)0 }, stopToken).ConfigureAwait(false);
            await pipe.FlushAsync(stopToken).ConfigureAwait(false);
        }
    }
}

public static class SingleInstanceActivationClient
{
    private static readonly byte[] ActivationPayload = Encoding.ASCII.GetBytes("FGCA");

    public static async Task<bool> TryActivateAsync(
        string pipeName,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromSeconds(10))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var stopwatch = Stopwatch.StartNew();
        while (!deadline.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
                await pipe.WriteAsync(ActivationPayload, deadline.Token).ConfigureAwait(false);
                await pipe.FlushAsync(deadline.Token).ConfigureAwait(false);
                var response = new byte[1];
                await pipe.ReadExactlyAsync(response, deadline.Token).ConfigureAwait(false);
                return response[0] == 1;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (IOException)
            {
                if (stopwatch.Elapsed >= timeout) return false;
                await Task.Delay(TimeSpan.FromMilliseconds(40), deadline.Token).ConfigureAwait(false);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return false;
    }
}
