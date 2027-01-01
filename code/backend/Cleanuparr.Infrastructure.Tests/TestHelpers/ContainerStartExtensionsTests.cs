using DotNet.Testcontainers.Containers;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public sealed class ContainerStartExtensionsTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(50);

    [Fact]
    public async Task StartWithRetryAsync_WhenTheFirstStartStalls_StartsAgain()
    {
        IContainer container = Substitute.For<IContainer>();
        container.StartAsync(Arg.Any<CancellationToken>()).Returns(
            call => StallAsync(call.Arg<CancellationToken>()),
            _ => Task.CompletedTask);

        await container.StartWithRetryAsync(ShortTimeout).WaitAsync(TimeSpan.FromSeconds(30));

        await container.Received(2).StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartWithRetryAsync_WhenTheReadinessCheckStalls_StartsAgain()
    {
        IContainer container = Substitute.For<IContainer>();
        container.StartAsync(Arg.Any<CancellationToken>()).Returns(
            call => StallReadinessAsync(call.Arg<CancellationToken>()),
            _ => Task.CompletedTask);

        await container.StartWithRetryAsync(ShortTimeout).WaitAsync(TimeSpan.FromSeconds(30));

        await container.Received(2).StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartWithRetryAsync_WhenEveryStartStalls_ThrowsTimeout()
    {
        IContainer container = Substitute.For<IContainer>();
        container.StartAsync(Arg.Any<CancellationToken>()).Returns(call => StallAsync(call.Arg<CancellationToken>()));

        await Should.ThrowAsync<TimeoutException>(
            () => container.StartWithRetryAsync(ShortTimeout).WaitAsync(TimeSpan.FromSeconds(30)));

        await container.Received(2).StartAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task StartWithRetryAsync_WhenDockerFails_DoesNotTryAgain()
    {
        IContainer container = Substitute.For<IContainer>();
        container.StartAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("no docker")));

        await Should.ThrowAsync<InvalidOperationException>(() => container.StartWithRetryAsync(ShortTimeout));

        await container.Received(1).StartAsync(Arg.Any<CancellationToken>());
    }

    // Testcontainers reports a canceled readiness check as a timeout.
    private static async Task StallReadinessAsync(CancellationToken cancellationToken)
    {
        try
        {
            await StallAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException();
        }
    }

    private static Task StallAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);
}
