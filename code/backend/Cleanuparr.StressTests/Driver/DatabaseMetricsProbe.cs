using System.Globalization;
using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Enums;
using Npgsql;

namespace Cleanuparr.StressTests.Driver;

public sealed class DatabaseMetricsProbe
{
    private const string SqliteDateQueryFormat = "yyyy-MM-dd HH:mm:ss.fffffff";

    private readonly IStressTarget _target;
    private readonly DatabaseProvider _provider;
    private readonly string _postgresConnectionString;

    public DatabaseMetricsProbe(DriverOptions options, IStressTarget target)
    {
        _target = target;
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

    public async Task<IReadOnlyList<JobRunSnapshot>> ReadJobRunsSinceAsync(
        string jobType,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        if (_provider is DatabaseProvider.Postgres)
        {
            return await ReadPostgresJobRunsSinceAsync(jobType, since, cancellationToken);
        }

        return await ReadSqliteJobRunsSinceAsync(jobType, since);
    }

    private async Task<IReadOnlyList<JobRunSnapshot>> ReadSqliteJobRunsSinceAsync(string jobType, DateTimeOffset since)
    {
        const string sql = "select id, started_at, completed_at, status, error_message from job_runs where type = ? and started_at >= ? order by started_at asc, id asc";
        IReadOnlyList<string?[]> rows = await _target.QuerySqliteAsync(sql, [jobType.ToLowerInvariant(), since]);
        List<JobRunSnapshot> runs = new(rows.Count);
        foreach (string?[] row in rows)
        {
            if (row.Length < 5)
            {
                continue;
            }

            Guid id = Guid.Parse(row[0]!);
            DateTimeOffset startedAt = ParseSqliteTimestamp(row[1]!);
            DateTimeOffset? completedAt = row[2] is null ? null : ParseSqliteTimestamp(row[2]!);
            runs.Add(new JobRunSnapshot(id, startedAt, completedAt, row[3], row[4]));
        }

        return runs;
    }

    private async Task<IReadOnlyList<JobRunSnapshot>> ReadPostgresJobRunsSinceAsync(
        string jobType,
        DateTimeOffset since,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = new(_postgresConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using NpgsqlCommand command = new(
            "select id, started_at, completed_at, status, error_message from events.job_runs where type = @type and started_at >= @since order by started_at asc, id asc",
            connection);
        command.Parameters.AddWithValue("type", jobType.ToLowerInvariant());
        command.Parameters.AddWithValue("since", since);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<JobRunSnapshot> runs = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            Guid id = reader.GetGuid(0);
            DateTime started = reader.GetDateTime(1);
            DateTime? completed = reader.IsDBNull(2) ? null : reader.GetDateTime(2);
            string? status = reader.IsDBNull(3) ? null : reader.GetString(3);
            string? errorMessage = reader.IsDBNull(4) ? null : reader.GetString(4);
            DateTimeOffset startedOffset = new(DateTime.SpecifyKind(started, DateTimeKind.Utc));
            DateTimeOffset? completedOffset = completed is null
                ? null
                : new DateTimeOffset(DateTime.SpecifyKind(completed.Value, DateTimeKind.Utc));
            runs.Add(new JobRunSnapshot(id, startedOffset, completedOffset, status, errorMessage));
        }

        return runs;
    }

    private async Task<JobRunSnapshot?> ReadSqliteLatestJobRunAsync(string jobType)
    {
        const string sql = "select id, started_at, completed_at, status, error_message from job_runs where type = ? order by started_at desc, id desc limit 1";
        IReadOnlyList<string?[]> rows = await _target.QuerySqliteAsync(sql, [jobType.ToLowerInvariant()]);
        if (rows.Count == 0)
        {
            return null;
        }

        string?[] row = rows[0];
        if (row.Length < 5)
        {
            return null;
        }

        Guid id = Guid.Parse(row[0]!);
        DateTimeOffset startedAt = ParseSqliteTimestamp(row[1]!);
        DateTimeOffset? completedAt = row[2] is null
            ? null
            : ParseSqliteTimestamp(row[2]!);
        return new JobRunSnapshot(id, startedAt, completedAt, row[3], row[4]);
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

            return await ReadSqliteJobDurationMsAsync(jobType, since);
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

            return await _target.ReadSqliteDatabaseSizeBytesAsync();
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"warning: could not read database size: {ex.Message}");
            return null;
        }
    }

    private async Task<long?> ReadSqliteJobDurationMsAsync(string jobType, DateTimeOffset since)
    {
        const string sql = "select started_at, completed_at from job_runs where type = ? and completed_at is not null and started_at >= ? order by started_at desc limit 1";
        IReadOnlyList<string?[]> rows = await _target.QuerySqliteAsync(
            sql,
            [jobType.ToLowerInvariant(), since.AddSeconds(-5)]);
        if (rows.Count == 0 || rows[0].Length < 2)
        {
            return null;
        }

        string? startedRaw = rows[0][0];
        string? completedRaw = rows[0][1];
        if (startedRaw is null || completedRaw is null)
        {
            return null;
        }

        DateTimeOffset started = DateTimeOffset.ParseExact(startedRaw, SqliteDateQueryFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        DateTimeOffset completed = DateTimeOffset.ParseExact(completedRaw, SqliteDateQueryFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        return (long)(completed - started).TotalMilliseconds;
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

        IReadOnlyList<string?[]> rows = await _target.QuerySqliteAsync(sql, parameters);
        if (rows.Count == 0 || rows[0].Length == 0)
        {
            return 0;
        }

        string? raw = rows[0][0];
        return raw is null ? 0 : long.Parse(raw, CultureInfo.InvariantCulture);
    }
}
