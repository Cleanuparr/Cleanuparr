namespace Cleanuparr.Persistence.Providers;

/// <summary>
/// Serializes database upgrades across processes. Disposing releases the lock.
/// </summary>
public interface IUpgradeLock : IDisposable
{
}
