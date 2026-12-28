using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence.Converters;
using Cleanuparr.Shared.Enums;
using Cleanuparr.Shared.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cleanuparr.Persistence.Providers;

public sealed class SqliteDatabaseProvider : IDatabaseProvider
{
    private const string MigrationsAssembly = "Cleanuparr.Persistence.Sqlite";

    private static readonly IReadOnlyDictionary<DbContextKind, string> FileNames = new Dictionary<DbContextKind, string>
    {
        [DbContextKind.Data] = "cleanuparr.db",
        [DbContextKind.Events] = "events.db",
        [DbContextKind.Users] = "users.db",
    };

    public DatabaseProvider Kind => DatabaseProvider.Sqlite;

    public void ConfigureContext(DbContextOptionsBuilder builder, DbContextKind kind)
    {
        string dbPath = Path.Combine(ConfigurationPathProvider.GetConfigPath(), FileNames[kind]);
        builder
            .UseSqlite($"Data Source={dbPath}", options => options.MigrationsAssembly(MigrationsAssembly))
            .UseLowerCaseNamingConvention()
            .UseSnakeCaseNamingConvention();
    }

    public string? GetSchema(DbContextKind kind) => null;

    public string QualifyTable(string tableName, DbContextKind kind) => tableName;

    public void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTimeOffset>()
            .HaveConversion<UtcDateTimeOffsetConverter>();
    }

    /// <summary>
    /// Throws when a database file exists with zero bytes while another holds data.
    /// </summary>
    public void ValidateStartupFiles()
    {
        string configPath = ConfigurationPathProvider.GetConfigPath();
        bool anyPopulated = false;
        string? emptyPath = null;
        DbContextKind? emptyKind = null;

        foreach (DbContextKind kind in FileNames.Keys)
        {
            string path = Path.GetFullPath(Path.Combine(configPath, FileNames[kind]));
            FileInfo file = new(path);
            if (!file.Exists)
            {
                continue;
            }

            if (file.Length > 0)
            {
                anyPopulated = true;
                continue;
            }

            emptyPath ??= path;
            emptyKind ??= kind;
        }

        if (anyPopulated && emptyPath is not null && emptyKind is not null)
        {
            throw new EmptyDatabaseFileException(BuildEmptyFileMessage(emptyKind.Value, emptyPath));
        }
    }

    private static string BuildEmptyFileMessage(DbContextKind kind, string path)
    {
        string message = $"The database file '{path}' exists but is empty (0 bytes), which usually means an interrupted restore. "
            + "Restore a backup of it, or delete it to start with a new one.";

        return kind == DbContextKind.Users
            ? $"{message} Deleting it opens the account setup again."
            : message;
    }

    public string GetUnresolvedEventFilter() => "\"is_resolved\" = 0";

    public async Task OnPostMigrateAsync(DatabaseFacade database, DbContextKind kind, CancellationToken cancellationToken)
    {
        if (kind == DbContextKind.Events)
        {
            await database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
        }
    }

    public async Task PrepareBulkWriteAsync(DatabaseFacade database, CancellationToken cancellationToken)
    {
        await database.ExecuteSqlRawAsync("PRAGMA cache_size=-20000;", cancellationToken);
    }

    public async Task CheckpointAsync(DatabaseFacade database, CancellationToken cancellationToken)
    {
        await database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
    }

    public string GetTimelineBucketExpr(TimelineBucketSize size) => size switch
    {
        TimelineBucketSize.Hour => "substr(timestamp, 1, 13)",
        TimelineBucketSize.Day => "substr(timestamp, 1, 10)",
        TimelineBucketSize.Week => "date(substr(timestamp, 1, 19), '-' || ((strftime('%w', substr(timestamp, 1, 19)) + 6) % 7) || ' days')",
        TimelineBucketSize.Month => "strftime('%Y-%m-01', substr(timestamp, 1, 19))",
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, null),
    };

    public bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };
}
