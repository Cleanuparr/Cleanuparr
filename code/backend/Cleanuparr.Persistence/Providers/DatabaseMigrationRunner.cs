using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cleanuparr.Persistence.Providers;

/// <summary>
/// Applies pending migrations and clears state left by an interrupted previous run.
/// </summary>
public static class DatabaseMigrationRunner
{
    /// <summary>
    /// Lets the provider recover from an interrupted migration, warns when it did,
    /// and applies pending migrations.
    /// </summary>
    public static async Task MigrateAsync(
        IDatabaseProvider provider,
        DatabaseFacade database,
        DbContextKind kind,
        IUpgradeLock upgradeLock,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        if (await provider.OnPreMigrateAsync(database, kind, upgradeLock, cancellationToken))
        {
            warn($"The previous {kind.ToString().ToLowerInvariant()} upgrade was interrupted; cleared the leftover migration lock.");
        }

        if ((await database.GetPendingMigrationsAsync(cancellationToken)).Any())
        {
            await database.MigrateAsync(cancellationToken);
        }
    }
}
