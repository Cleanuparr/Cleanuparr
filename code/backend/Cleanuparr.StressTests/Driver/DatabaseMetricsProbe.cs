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

    public async Task<JobRunSnapshot?> ReadLatestJobRunAsync(string jobType, CancellationToken cancellationToken = default)
    {
        if (_provider is DatabaseProvider.Postgres)
        {
            return await ReadPostgresLatestJobRunAsync(jobType, cancellationToken);
        }

        return await ReadSqliteLatestJobRunAsync(jobType);
    }

    private async Task<JobRunSnapshot?> ReadSqliteLatestJobRunAsync(string jobType)
    {
        const string script = """
            import sqlite3, sys, json
            db = sqlite3.connect('file:/config/events.db?mode=ro', uri=True)
            row = db.execute(
                "select id, started_at, completed_at, status, error_message from job_runs where type = ? order by started_at desc, id desc limit 1",
                (sys.argv[1],)
            ).fetchone()
            print(json.dumps(list(row)) if row else '')
            """;
        string output = await DockerCli.ExecAsync(
            _container,
            "python3",
            "-c",
            script,
            jobType.ToLowerInvariant());
        string trimmed = output.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(trimmed);
        JsonElement row = document.RootElement;
        if (row.ValueKind is not JsonValueKind.Array || row.GetArrayLength() < 5)
        {
            return null;
        }

        Guid id = Guid.Parse(row[0].GetString()!);
        DateTimeOffset startedAt = ParseSqliteTimestamp(row[1].GetString()!);
        DateTimeOffset? completedAt = row[2].ValueKind is JsonValueKind.Null
            ? null
            : ParseSqliteTimestamp(row[2].GetString()!);
        string? status = row[3].ValueKind is JsonValueKind.Null ? null : row[3].GetString();
        string? errorMessage = row[4].ValueKind is JsonValueKind.Null ? null : row[4].GetString();
        return new JobRunSnapshot(id, startedAt, completedAt, status, errorMessage);
    }

    private async Task<JobRunSnapshot?> ReadPostgresLatestJobRunAsync(string jobType, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = new(_postgresConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using NpgsqlCommand command = new(
            "select id, started_at, completed_at, status, error_message from events.job_runs where type = @type order by started_at desc, id desc limit 1",
            connection);
        command.Parameters.AddWithValue("type", jobType.ToLowerInvariant());

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        Guid id = reader.GetGuid(0);
        DateTime started = reader.GetDateTime(1);
        DateTime? completed = reader.IsDBNull(2) ? null : reader.GetDateTime(2);
        string? status = reader.IsDBNull(3) ? null : reader.GetString(3);
        string? errorMessage = reader.IsDBNull(4) ? null : reader.GetString(4);
        DateTimeOffset startedOffset = new(DateTime.SpecifyKind(started, DateTimeKind.Utc));
        DateTimeOffset? completedOffset = completed is null
            ? null
            : new DateTimeOffset(DateTime.SpecifyKind(completed.Value, DateTimeKind.Utc));
        return new JobRunSnapshot(id, startedOffset, completedOffset, status, errorMessage);
    }

    private static DateTimeOffset ParseSqliteTimestamp(string raw)
    {
        return DateTimeOffset.ParseExact(
            raw,
            SqliteDateQueryFormat,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    public async Task<long?> ReadJobDurationMsAsync(string jobType, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        try
        {
            if (_provider is DatabaseProvider.Postgres)
            {
                return await ReadPostgresJobDurationMsAsync(jobType, since, cancellationToken);
            }

            long? fromPython = await TryReadSqliteJobDurationWithPythonAsync(jobType, since);
            if (fromPython is not null)
            {
                return fromPython;
            }

            return await ReadSqliteJobDurationFromCopyAsync(jobType, since, cancellationToken);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"warning: could not read job duration from database: {ex.Message}");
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

            return await ReadSqliteDatabaseSizeAsync();
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"warning: could not read database size: {ex.Message}");
            return null;
        }
    }

    private async Task<long?> TryReadSqliteJobDurationWithPythonAsync(
        string jobType,
        DateTimeOffset since)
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
                // temp directory cleanup is best effort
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
            // optional sqlite companion file may not exist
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

    private async Task<long?> ReadSqliteDatabaseSizeAsync()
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
            // stat may be unavailable, fall back to python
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

    public Task<long> CountEventsAsync(
        string? eventType,
        DateTimeOffset? since,
        DateTimeOffset? before,
        CancellationToken cancellationToken = default)
    {
        List<string> conditions = [];
        List<object?> parameters = [];
        if (eventType is not null)
        {
            conditions.Add("event_type = ?");
            parameters.Add(eventType.ToLowerInvariant());
        }

        if (since is not null)
        {
            conditions.Add("\"timestamp\" >= ?");
            parameters.Add(since.Value);
        }

        if (before is not null)
        {
            conditions.Add("\"timestamp\" < ?");
            parameters.Add(before.Value);
        }

        string where = conditions.Count > 0 ? " WHERE " + string.Join(" AND ", conditions) : string.Empty;
        return ScalarAsync($"SELECT COUNT(*) FROM {EventsTable("events")}{where}", parameters, cancellationToken);
    }

    public Task<long> CountEventsByTypeAsync(string eventType, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        return CountEventsAsync(eventType, since, null, cancellationToken);
    }

    public Task<long> CountEventsOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        return CountEventsAsync(null, null, cutoff, cancellationToken);
    }

    /// <summary>
    /// Leaves out dry-run events, because the app purges those on startup whatever their age.
    /// </summary>
    public Task<long> CountRealEventsSinceAsync(DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        return ScalarAsync(
            $"SELECT COUNT(*) FROM {EventsTable("events")} WHERE \"timestamp\" >= ? AND NOT is_dry_run",
            [since],
            cancellationToken);
    }

    public Task<long> CountEventsTotalAsync(CancellationToken cancellationToken = default)
    {
        return CountEventsAsync(null, null, null, cancellationToken);
    }

    public Task<long> CountStrikesAsync(string? strikeType, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        if (strikeType is null)
        {
            return ScalarAsync(
                $"SELECT COUNT(*) FROM {EventsTable("strikes")} WHERE created_at >= ?",
                [since],
                cancellationToken);
        }

        return ScalarAsync(
            $"SELECT COUNT(*) FROM {EventsTable("strikes")} WHERE type = ? AND created_at >= ?",
            [strikeType.ToLowerInvariant(), since],
            cancellationToken);
    }

    public Task<long> CountSyncedScoresAsync(DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        return ScalarAsync(
            $"SELECT COUNT(*) FROM {EventsTable("custom_format_score_entries")} WHERE last_synced_at >= ?",
            [since],
            cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, long>> ReadEventTableCountsAsync(CancellationToken cancellationToken = default)
    {
        string[] tables =
        [
            "events",
            "manual_events",
            "strikes",
            "download_items",
            "job_runs",
            "seeker_history",
            "seeker_cycles",
            "search_queue",
            "custom_format_score_entries",
            "custom_format_score_history",
            "seeker_command_trackers",
        ];

        Dictionary<string, long> counts = new(StringComparer.Ordinal);
        foreach (string table in tables)
        {
            counts[table] = await ScalarAsync(
                $"SELECT COUNT(*) FROM {EventsTable(table)}",
                [],
                cancellationToken);
        }

        return counts;
    }

    private string EventsTable(string table)
    {
        return _provider is DatabaseProvider.Postgres ? $"events.{table}" : table;
    }

    private async Task<long> ScalarAsync(
        string sql,
        IReadOnlyList<object?> parameters,
        CancellationToken cancellationToken)
    {
        if (_provider is DatabaseProvider.Postgres)
        {
            await using NpgsqlConnection connection = new(_postgresConnectionString);
            await connection.OpenAsync(cancellationToken);

            List<string> replaced = [];
            int parameterIndex = 0;
            foreach (char character in sql)
            {
                if (character == '?')
                {
                    replaced.Add($"@p{parameterIndex}");
                    parameterIndex++;
                }
                else
                {
                    replaced.Add(character.ToString());
                }
            }

            await using NpgsqlCommand command = new(string.Concat(replaced), connection);
            for (int i = 0; i < parameters.Count; i++)
            {
                command.Parameters.AddWithValue($"p{i}", parameters[i] ?? DBNull.Value);
            }

            object? result = await command.ExecuteScalarAsync(cancellationToken);
            return result is null ? 0 : Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }

        const string script = """
            import sqlite3, sys
            db = sqlite3.connect('file:/config/events.db?mode=ro', uri=True)
            row = db.execute(sys.argv[1], tuple(sys.argv[2:])).fetchone()
            print(row[0] if row else 0)
            """;
        string[] args = new string[parameters.Count + 3];
        args[0] = "-c";
        args[1] = script;
        args[2] = sql;
        for (int i = 0; i < parameters.Count; i++)
        {
            object? value = parameters[i];
            args[i + 3] = value switch
            {
                null => string.Empty,
                DateTimeOffset timestamp => timestamp.UtcDateTime.ToString(SqliteDateQueryFormat, CultureInfo.InvariantCulture),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty,
            };
        }

        string output = await DockerCli.ExecAsync(_container, ["python3", .. args]);
        return long.Parse(output.Trim(), CultureInfo.InvariantCulture);
    }
}
