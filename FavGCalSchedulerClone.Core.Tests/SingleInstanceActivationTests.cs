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
    public async Task StopClosesServerAndMissingServerReturnsWithinTimeout()
    {
        var name = CreatePipeName();
        var server = new SingleInstanceActivationServer(name, _ => Task.FromResult(true));
        server.Start();
        await server.StopAsync();

        Assert.False(await SingleInstanceActivationClient.TryActivateAsync(name, TimeSpan.FromMilliseconds(250)));
    }

    private static string CreatePipeName() => $"FavGCalSchedulerClone.Tests.{Guid.NewGuid():N}";
}
