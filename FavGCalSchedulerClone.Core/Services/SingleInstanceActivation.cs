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
    private readonly CancellationTokenSource _stop = new();
    private Task? _runTask;

    public SingleInstanceActivationServer(
        string pipeName,
        Func<CancellationToken, Task<bool>> activate,
        TimeSpan? requestTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(pipeName) || pipeName.Length > MaximumPipeNameLength
            || pipeName.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-')))
        {
            throw new ArgumentException("Pipe name contains unsupported characters or is too long.", nameof(pipeName));
        }
        PipeName = pipeName;
        _activate = activate ?? throw new ArgumentNullException(nameof(activate));
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(2);
        if (_requestTimeout <= TimeSpan.Zero || _requestTimeout > TimeSpan.FromSeconds(10))
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }
    }

    public string PipeName { get; }

    public void Start()
    {
        if (_runTask is not null) throw new InvalidOperationException("The activation server has already been started.");
        _runTask = RunAsync();
    }

    public async Task StopAsync()
    {
        _stop.Cancel();
        if (_runTask is null) return;
        try
        {
            await _runTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (TimeoutException)
        {
            // The listener owns no application data. Its bounded callback is canceled on stop.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }

    private async Task RunAsync()
    {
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
                await pipe.WaitForConnectionAsync(_stop.Token);
                await HandleConnectionAsync(pipe, _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (IOException)
            {
                // Malformed or disconnected clients cannot terminate the primary app listener.
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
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
            await pipe.ReadExactlyAsync(payload, timeout.Token);
            if (payload.AsSpan().SequenceEqual(ActivationPayload))
            {
                accepted = await _activate(timeout.Token).WaitAsync(timeout.Token);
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
            await pipe.WriteAsync(new[] { accepted ? Accepted : (byte)0 }, stopToken);
            await pipe.FlushAsync(stopToken);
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
                await pipe.ConnectAsync(deadline.Token);
                await pipe.WriteAsync(ActivationPayload, deadline.Token);
                await pipe.FlushAsync(deadline.Token);
                var response = new byte[1];
                await pipe.ReadExactlyAsync(response, deadline.Token);
                return response[0] == 1;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (IOException)
            {
                if (stopwatch.Elapsed >= timeout) return false;
                await Task.Delay(TimeSpan.FromMilliseconds(40), deadline.Token);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return false;
    }
}
