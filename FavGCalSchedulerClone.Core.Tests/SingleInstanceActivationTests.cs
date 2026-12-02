using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using FavGCalSchedulerClone.Core.Services;

namespace FavGCalSchedulerClone.Core.Tests;

public sealed class SingleInstanceActivationTests
{
    [Fact]
    public async Task ClientActivatesExistingProcessUsingFixedMessage()
    {
        var calls = 0;
        await using var server = new SingleInstanceActivationServer(
            CreatePipeName(),
            _ => { Interlocked.Increment(ref calls); return Task.FromResult(true); });
        server.Start();

        var accepted = await SingleInstanceActivationClient.TryActivateAsync(server.PipeName, TimeSpan.FromSeconds(2));

        Assert.True(accepted);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task InvalidPipePayloadIsRejectedWithoutActivation()
    {
        var calls = 0;
        await using var server = new SingleInstanceActivationServer(
            CreatePipeName(),
            _ => { Interlocked.Increment(ref calls); return Task.FromResult(true); });
        server.Start();
        await using var client = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Impersonation);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await client.ConnectAsync(timeout.Token);
        await client.WriteAsync("NOPE"u8.ToArray(), timeout.Token);
        await client.FlushAsync(timeout.Token);
        var response = new byte[1];
        await client.ReadExactlyAsync(response, timeout.Token);

        Assert.Equal(0, response[0]);
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task DisconnectedMalformedClientDoesNotStopListener()
    {
        await using var server = new SingleInstanceActivationServer(CreatePipeName(), _ => Task.FromResult(true));
        server.Start();
        await using (var malformed = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await malformed.ConnectAsync(timeout.Token);
            await malformed.WriteAsync("F"u8.ToArray(), timeout.Token);
        }

        Assert.True(await SingleInstanceActivationClient.TryActivateAsync(server.PipeName, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task StopCancelsAnInFlightActivationCallback()
    {
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new SingleInstanceActivationServer(CreatePipeName(), async token =>
        {
            callbackStarted.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return true;
        });
        server.Start();
        var request = SingleInstanceActivationClient.TryActivateAsync(server.PipeName, TimeSpan.FromSeconds(3));
        await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await server.StopAsync().WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(await request.WaitAsync(TimeSpan.FromSeconds(4)));
    }

    [Fact]
    public async Task StopClosesServerAndMissingServerReturnsWithinTimeout()
    {
        var name = CreatePipeName();
        var server = new SingleInstanceActivationServer(name, _ => Task.FromResult(true));
        server.Start();
        await server.StopAsync();

        Assert.False(await SingleInstanceActivationClient.TryActivateAsync(name, TimeSpan.FromMilliseconds(250)));
    }

    [Fact]
    public async Task StopCompletesWhenStartedFromAContextThatDoesNotPumpCallbacks()
    {
        var server = new SingleInstanceActivationServer(CreatePipeName(), _ => Task.FromResult(true));
        var stopping = Task.Run(async () =>
        {
            SynchronizationContext.SetSynchronizationContext(new QueuedSynchronizationContext());
            server.Start();
            await server.StopAsync().ConfigureAwait(false);
        });

        try
        {
            await stopping.WaitAsync(TimeSpan.FromSeconds(1));
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    private static string CreatePipeName() => $"FavGCalSchedulerClone.Tests.{Guid.NewGuid():N}";

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }
}
