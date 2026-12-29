using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Interceptors;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Interceptors;

public sealed class DryRunGuardTests
{
    [Fact]
    public void ThrowIfDryRun_PinnedDryRun_ThrowsWithOperationName()
    {
        try
        {
            ContextProvider.SetDryRun(true);

            DryRunViolationException exception = Should.Throw<DryRunViolationException>(
                () => DryRunGuard.ThrowIfDryRun("DeleteThing"));

            exception.Message.ShouldBe("DeleteThing was refused because this run is a dry run");
        }
        finally
        {
            ContextProvider.SetDryRun(false);
        }
    }

    [Fact]
    public void ThrowIfDryRun_LiveRun_DoesNothing()
    {
        try
        {
            ContextProvider.SetDryRun(false);

            Should.NotThrow(() => DryRunGuard.ThrowIfDryRun("DeleteThing"));
        }
        finally
        {
            ContextProvider.SetDryRun(false);
        }
    }

    [Fact]
    public void ThrowIfDryRun_NoPinnedFlag_DoesNothing()
    {
        try
        {
            Should.NotThrow(() => DryRunGuard.ThrowIfDryRun("DeleteThing"));
        }
        finally
        {
            ContextProvider.SetDryRun(false);
        }
    }
}
