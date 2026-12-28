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

    string GetUnresolvedEventFilter();

    /// <summary>
    /// Runs before migrations are applied and returns true when an interrupted migration left state that was cleared.
    /// </summary>
    Task<bool> OnPreMigrateAsync(DatabaseFacade database, DbContextKind kind, CancellationToken cancellationToken);

    Task OnPostMigrateAsync(DatabaseFacade database, DbContextKind kind, CancellationToken cancellationToken);

    Task PrepareBulkWriteAsync(DatabaseFacade database, CancellationToken cancellationToken);

    Task CheckpointAsync(DatabaseFacade database, CancellationToken cancellationToken);

    string GetTimelineBucketExpr(TimelineBucketSize size);

    bool IsUniqueConstraintViolation(DbUpdateException exception);
}
