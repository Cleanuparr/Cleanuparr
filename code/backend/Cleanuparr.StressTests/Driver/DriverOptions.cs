using Cleanuparr.Shared.Enums;

namespace Cleanuparr.StressTests.Driver;

public sealed record DriverOptions(
    string Scenario,
    string AppUrl,
    string MockUrl,
    string AppContainer,
    int Items,
    int EpisodesPerSeries,
    int QueueItems,
    int Seed,
    int SampleIntervalMs,
    int MaxWaitSeconds,
    int Repeat,
    string OutputDir,
    string AdminUser,
    string AdminPass,
    DatabaseProvider DatabaseProvider,
    string PostgresHost,
    string PostgresPort,
    string PostgresUser,
    string PostgresPassword,
    string PostgresDatabase,
    int TorrentCount,
    int TorrentFiles,
    double BlockedFileShare,
    int PageRequests,
    int PageConcurrency,
    int EventRetentionDays)
{
    public static DriverOptions? Parse(string[] args)
    {
        Dictionary<string, string> map = new();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[arg] = args[i + 1];
                i++;
            }
            else
            {
                map[arg] = "true";
            }
        }

        if (!map.TryGetValue("--scenario", out string? scenario) || !map.TryGetValue("--output", out string? output))
        {
            Console.Error.WriteLine("Usage: --mode driver --scenario <name> --output <dir> [--repeat N] [--app-url ...] [--mock-url ...] [--app-container ...] [--items N] [--episodes-per-series N] [--queue-items N] [--torrents N] [--files-per-torrent N] [--blocked-file-share F] [--seed N] [--sample-interval-ms N] [--max-wait-seconds N] [--page-requests N] [--page-concurrency N] [--event-retention-days N] [--db sqlite|postgres] [--postgres-host ...] [--postgres-port ...] [--postgres-user ...] [--postgres-password ...] [--postgres-database ...]");
            return null;
        }

        string dbValue = map.GetValueOrDefault(
            "--db",
            Environment.GetEnvironmentVariable("STRESS_DB")
                ?? Environment.GetEnvironmentVariable("DATABASE_PROVIDER")
                ?? "sqlite");
        DatabaseProvider db = dbValue.Trim().ToLowerInvariant() switch
        {
            "sqlite" => DatabaseProvider.Sqlite,
            "postgres" or "postgresql" => DatabaseProvider.Postgres,
            _ => throw new ArgumentException($"unknown database provider '{dbValue}'"),
        };

        string projectName = Environment.GetEnvironmentVariable("STRESS_PROJECT_NAME") ?? "cleanuparr-stress";
        bool isRadarr = ScenarioDescriptor.Resolve(scenario).ArrType == "radarr";
        int repeat = ParseInt(map, "--repeat", "STRESS_REPEAT", null, 1);
        if (repeat < 1)
        {
            Console.Error.WriteLine("--repeat must be at least 1");
            return null;
        }

        int items = ParseInt(
            map,
            "--items",
            isRadarr ? "STRESS_ITEMS_MOVIES" : "STRESS_ITEMS_SERIES",
            isRadarr ? "STRESS_MOVIES" : "STRESS_SERIES",
            1000);

        return new DriverOptions(
            scenario,
            map.GetValueOrDefault("--app-url", Environment.GetEnvironmentVariable("STRESS_APP_URL") ?? $"http://localhost:{Environment.GetEnvironmentVariable("STRESS_APP_PORT") ?? "5000"}"),
            map.GetValueOrDefault("--mock-url", Environment.GetEnvironmentVariable("STRESS_MOCK_URL") ?? "http://mock-arr:9100"),
            map.GetValueOrDefault("--app-container", Environment.GetEnvironmentVariable("STRESS_APP_CONTAINER") ?? $"{projectName}-app-1"),
            items,
            ParseInt(map, "--episodes-per-series", "STRESS_ITEMS_EPISODES", "STRESS_EPISODES_PER_SERIES", 20),
            ParseInt(map, "--queue-items", "STRESS_ITEMS_QUEUE", null, 100),
            ParseInt(map, "--seed", "STRESS_SEED", null, 42),
            ParseInt(map, "--sample-interval-ms", "STRESS_SAMPLE_INTERVAL_MS", null, 500),
            ParseInt(map, "--max-wait-seconds", "STRESS_MAX_WAIT_SECONDS", null, 1800),
            repeat,
            output,
            map.GetValueOrDefault("--admin-user", "stressadmin"),
            map.GetValueOrDefault("--admin-pass", "StressPass123!"),
            db,
            map.GetValueOrDefault("--postgres-host", Environment.GetEnvironmentVariable("POSTGRES_HOST") ?? "127.0.0.1"),
            map.GetValueOrDefault("--postgres-port", Environment.GetEnvironmentVariable("POSTGRES_PORT") ?? Environment.GetEnvironmentVariable("STRESS_POSTGRES_PORT") ?? "55432"),
            map.GetValueOrDefault("--postgres-user", Environment.GetEnvironmentVariable("POSTGRES_USER") ?? "cleanuparr"),
            map.GetValueOrDefault("--postgres-password", Environment.GetEnvironmentVariable("POSTGRES_PASS") ?? "cleanuparr"),
            map.GetValueOrDefault("--postgres-database", Environment.GetEnvironmentVariable("POSTGRES_DB") ?? "cleanuparr"),
            ParseInt(map, "--torrents", "STRESS_ITEMS_TORRENTS", null, 100),
            ParseInt(map, "--files-per-torrent", "STRESS_ITEMS_TORRENT_FILES", null, 4),
            ParseDouble(map, "--blocked-file-share", "STRESS_BLOCKED_FILE_SHARE", 0.25),
            ParseInt(map, "--page-requests", "STRESS_PAGE_REQUESTS", null, 50),
            ParseInt(map, "--page-concurrency", "STRESS_PAGE_CONCURRENCY", null, 4),
            ParseInt(map, "--event-retention-days", "STRESS_EVENT_RETENTION_DAYS", null, 7));
    }

    private static double ParseDouble(
        Dictionary<string, string> map,
        string cliKey,
        string envKey,
        double fallback)
    {
        string? raw = map.GetValueOrDefault(cliKey) ?? Environment.GetEnvironmentVariable(envKey);
        return raw is not null
            && double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value)
            ? value
            : fallback;
    }

    private static int ParseInt(
        Dictionary<string, string> map,
        string cliKey,
        string? envKey,
        string? fallbackEnvKey,
        int fallback)
    {
        string? raw = map.GetValueOrDefault(cliKey);
        if (raw is null && envKey is not null)
        {
            raw = Environment.GetEnvironmentVariable(envKey);
        }

        if (raw is null && fallbackEnvKey is not null)
        {
            raw = Environment.GetEnvironmentVariable(fallbackEnvKey);
        }

        return raw is not null && int.TryParse(raw, out int value) ? value : fallback;
    }
}
