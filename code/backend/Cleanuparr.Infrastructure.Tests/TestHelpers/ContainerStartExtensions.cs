using DotNet.Testcontainers.Containers;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public static class ContainerStartExtensions
{
    private const int Attempts = 2;
    private static readonly TimeSpan DefaultAttemptTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Starts the container and tries once more when the start stalls.
    /// </summary>
    public static async Task StartWithRetryAsync(this IContainer container, TimeSpan? attemptTimeout = null)
    {
        TimeSpan timeout = attemptTimeout ?? DefaultAttemptTimeout;

        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            using CancellationTokenSource cancellation = new(timeout);

            try
            {
                await container.StartAsync(cancellation.Token);
                return;
            }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
            {
                if (attempt == Attempts)
                {
                    throw new TimeoutException($"The container did not start within {timeout.TotalSeconds} seconds, {Attempts} times in a row.");
                }
            }
        }
    }
}
