using System.Globalization;
using System.Text.Json;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Enums;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cleanuparr.StressTests.Driver;

public sealed class DatabaseMetricsProbe
{
    private const string SqliteDateQueryFormat = "yyyy-MM-dd HH:mm:ss.fffffff";

    private readonly string _container;
    private readonly DatabaseProvider _provider;
    private readonly string _postgresConnectionString;

    public DatabaseMetricsProbe(DriverOptions options)
    {
        _container = options.AppContainer;
        _provider = options.DatabaseProvider;
        _postgresConnectionString = PostgresDatabaseProvider.BuildConnectionString(
            options.PostgresHost,
            options.PostgresPort,
            options.PostgresUser,
            options.PostgresPassword,
            options.PostgresDatabase,
            null);
    }

    public async Task<long?> ReadJobDurationMsAsync(string jobType, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        try
        {
            if (_provider is DatabaseProvider.Postgres)
            {
                return await ReadPostgresJobDurationMsAsync(jobType, since, cancellationToken);
            }

            long? fromPython = await TryReadSqliteJobDurationWithPythonAsync(jobType, since, cancellationToken);
            if (fromPython is not null)
            {
                return fromPython;
            }

            return await ReadSqliteJobDurationFromCopyAsync(jobType, since, cancellationToken);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"warning: could not read job duration from database: {ex.Message}");
            return null;
        }
    }

    public async Task<long?> ReadDatabaseSizeBytesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_provider is DatabaseProvider.Postgres)
            {
                return await ReadPostgresDatabaseSizeAsync(cancellationToken);
            }

            return await ReadSqliteDatabaseSizeAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"warning: could not read database size: {ex.Message}");
            return null;
        }
    }

    private async Task<long?> TryReadSqliteJobDurationWithPythonAsync(
        string jobType,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        const string script = """
            import sqlite3, sys, json
            db = sqlite3.connect('file:/config/events.db?mode=ro', uri=True)
            row = db.execute(
                "select started_at, completed_at from job_runs where type = ? and completed_at is not null and started_at >= ? order by started_at desc limit 1",
                (sys.argv[1], sys.argv[2])
            ).fetchone()
            print(json.dumps(row) if row else '')
            """;
        string sinceText = since.UtcDateTime.ToString(SqliteDateQueryFormat, CultureInfo.InvariantCulture);
        string output;
        try
        {
            output = await DockerCli.ExecAsync(
                _container,
                "python3",
                "-c",
                script,
                jobType.ToLowerInvariant(),
                sinceText);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        string trimmed = output.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(trimmed);
        JsonElement row = document.RootElement;
        if (row.ValueKind is not JsonValueKind.Array || row.GetArrayLength() < 2)
        {
            return null;
        }

        string? startedRaw = row[0].GetString();
        string? completedRaw = row[1].GetString();
        if (startedRaw is null || completedRaw is null)
        {
            return null;
        }

        DateTimeOffset started = DateTimeOffset.ParseExact(startedRaw, SqliteDateQueryFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        DateTimeOffset completed = DateTimeOffset.ParseExact(completedRaw, SqliteDateQueryFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        return (long)(completed - started).TotalMilliseconds;
    }

    private async Task<long?> ReadSqliteJobDurationFromCopyAsync(
        string jobType,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-stress-db-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string eventsPath = Path.Combine(tempDir, "events.db");
            await DockerCli.CopyFromContainerAsync(_container, "/config/events.db", eventsPath);
            await TryCopyOptionalAsync("/config/events.db-wal", Path.Combine(tempDir, "events.db-wal"));
            await TryCopyOptionalAsync("/config/events.db-shm", Path.Combine(tempDir, "events.db-shm"));

            ConfigurationPathProvider.SetConfigPath(tempDir);
            IDatabaseProvider provider = new SqliteDatabaseProvider();
            DbContextOptionsBuilder<EventsContext> builder = new();
            provider.ConfigureContext(builder, DbContextKind.Events);
            await using EventsContext context = new(builder.Options, provider);

            if (!Enum.TryParse<JobType>(jobType, out JobType parsedType))
            {
                return null;
            }

            DateTimeOffset threshold = since.AddSeconds(-5);
            JobRun? run = await context.JobRuns
                .AsNoTracking()
                .Where(j => j.Type == parsedType
                            && j.Status != null
                            && j.CompletedAt != null
                            && j.StartedAt >= threshold)
                .OrderByDescending(j => j.StartedAt)
                .Select(j => new JobRun
                {
                    Type = j.Type,
                    StartedAt = j.StartedAt,
                    CompletedAt = j.CompletedAt,
                })
                .FirstOrDefaultAsync(cancellationToken);

            return run?.CompletedAt is null ? null : (long)(run.CompletedAt.Value - run.StartedAt).TotalMilliseconds;
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task TryCopyOptionalAsync(string containerPath, string hostPath)
    {
        try
        {
            await DockerCli.CopyFromContainerAsync(_container, containerPath, hostPath);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async Task<long?> ReadPostgresJobDurationMsAsync(
        string jobType,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = new(_postgresConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using NpgsqlCommand command = new(
            "select started_at, completed_at from events.job_runs where type = @type and completed_at is not null and started_at >= @since order by started_at desc limit 1",
            connection);
        command.Parameters.AddWithValue("type", jobType.ToLowerInvariant());
        command.Parameters.AddWithValue("since", since.AddSeconds(-5));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        DateTime started = reader.GetDateTime(0);
        DateTime completed = reader.GetDateTime(1);
        DateTimeOffset startedOffset = new(DateTime.SpecifyKind(started, DateTimeKind.Utc));
        DateTimeOffset completedOffset = new(DateTime.SpecifyKind(completed, DateTimeKind.Utc));
        return (long)(completedOffset - startedOffset).TotalMilliseconds;
    }

    private async Task<long?> ReadSqliteDatabaseSizeAsync(CancellationToken cancellationToken)
    {
        try
        {
            string output = await DockerCli.ExecAsync(
                _container,
                "sh",
                "-c",
                "stat -c %s /config/*.db* 2>/dev/null");
            long? total = SumSizeLines(output);
            if (total is not null)
            {
                return total;
            }
        }
        catch (InvalidOperationException)
        {
        }

        try
        {
            const string script = "import glob,os; print(sum(os.path.getsize(p) for p in glob.glob('/config/*.db*')))";
            string output = await DockerCli.ExecAsync(_container, "python3", "-c", script);
            return long.TryParse(output.Trim(), out long size) ? size : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static long? SumSizeLines(string output)
    {
        long total = 0;
        bool found = false;
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(line, out long size))
            {
                total += size;
                found = true;
            }
        }

        return found ? total : null;
    }

    private async Task<long?> ReadPostgresDatabaseSizeAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = new(_postgresConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using NpgsqlCommand command = new("select pg_database_size(current_database())", connection);
        object? result = await command.ExecuteScalarAsync(cancellationToken);
        return result is null ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }
}
