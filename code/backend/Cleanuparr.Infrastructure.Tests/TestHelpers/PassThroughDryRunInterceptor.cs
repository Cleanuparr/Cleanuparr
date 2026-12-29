using Cleanuparr.Infrastructure.Interceptors;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

/// <summary>
/// Lets intercepted writes run, as if the caller had bypassed the dry-run gate.
/// </summary>
public sealed class PassThroughDryRunInterceptor : IDryRunInterceptor
{
    public void Intercept(Action action, string? expression = null)
    {
        action();
    }

    public Task InterceptAsync(Func<Task> action, string? expression = null)
    {
        return action();
    }

    public async Task<T?> InterceptAsync<T>(Func<Task<T>> action, string? expression = null)
    {
        return await action();
    }

    public Task<bool> IsDryRunEnabled()
    {
        return Task.FromResult(false);
    }
}
