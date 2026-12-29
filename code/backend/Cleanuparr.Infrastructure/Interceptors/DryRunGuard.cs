using System.Runtime.CompilerServices;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;

namespace Cleanuparr.Infrastructure.Interceptors;

/// <summary>
/// Refuses a write while the run is pinned to dry run.
/// </summary>
public static class DryRunGuard
{
    /// <summary>
    /// Throws when the current run is pinned to dry run.
    /// </summary>
    /// <param name="operation">The refused operation, filled in by the compiler.</param>
    public static void ThrowIfDryRun([CallerMemberName] string? operation = null)
    {
        if (!ContextProvider.IsDryRunSticky())
        {
            return;
        }

        throw new DryRunViolationException($"{operation} was refused because this run is a dry run");
    }
}
