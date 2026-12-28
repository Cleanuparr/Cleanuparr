namespace Cleanuparr.Persistence.Providers;

internal sealed class NoOpUpgradeLock : IUpgradeLock
{
    public static NoOpUpgradeLock Instance { get; } = new();

    private NoOpUpgradeLock()
    {
    }

    public void Dispose()
    {
    }
}
