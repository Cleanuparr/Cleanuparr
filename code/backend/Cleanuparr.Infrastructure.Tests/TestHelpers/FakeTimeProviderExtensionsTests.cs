using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public class FakeTimeProviderExtensionsTests
{
    [Fact]
    public async Task AdvanceUntilCompleted_HandlerReachesItsDelayLate_StillCompletes()
    {
        FakeTimeProvider timeProvider = new();

        async Task HandleAsync()
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            await Task.Delay(TimeSpan.FromSeconds(10), timeProvider);
        }

        Task execution = HandleAsync();
        await timeProvider.AdvanceUntilCompleted(execution);

        execution.IsCompletedSuccessfully.ShouldBeTrue();
    }
}
