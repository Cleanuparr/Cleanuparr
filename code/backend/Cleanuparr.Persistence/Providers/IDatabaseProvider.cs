using Cleanuparr.Domain.Enums;
using Cleanuparr.Shared.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cleanuparr.Persistence.Providers;

public interface IDatabaseProvider
{
    DatabaseProvider Kind { get; }

    void ConfigureContext(DbContextOptionsBuilder builder, DbContextKind kind);

    string? GetSchema(DbContextKind kind);

    string QualifyTable(string tableName, DbContextKind kind);

    void ConfigureConventions(ModelConfigurationBuilder builder);

    /// <summary>
    /// Refuses damaged database files before any context opens them.
    /// </summary>
    void ValidateStartupFiles();

    string GetUnresolvedEventFilter();

    /// <summary>
    /// Acquires the lock that serializes upgrades of the databases behind this provider.
    /// </summary>
    Task<IUpgradeLock> AcquireUpgradeLockAsync(TimeProvider timeProvider, CancellationToken cancellationToken);

    /// <summary>
    /// Runs before migrations are applied and returns true when an interrupted migration left state that was cleared.
    /// Requires the lock acquired from <see cref="AcquireUpgradeLockAsync"/>.
    /// </summary>
    Task<bool> OnPreMigrateAsync(DatabaseFacade database, DbContextKind kind, IUpgradeLock upgradeLock, CancellationToken cancellationToken);

    Task OnPostMigrateAsync(DatabaseFacade database, DbContextKind kind, CancellationToken cancellationToken);

    Task PrepareBulkWriteAsync(DatabaseFacade database, CancellationToken cancellationToken);

    Task CheckpointAsync(DatabaseFacade database, CancellationToken cancellationToken);

    string GetTimelineBucketExpr(TimelineBucketSize size);

    bool IsUniqueConstraintViolation(DbUpdateException exception);
}
