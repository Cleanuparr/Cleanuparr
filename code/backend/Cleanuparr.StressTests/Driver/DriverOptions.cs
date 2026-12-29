using Cleanuparr.Domain.Enums;
using Cleanuparr.Shared.Enums;
using Cleanuparr.StressTests.Common;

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
    int EventRetentionDays,
    DownloadClientTypeName Client,
    string LogLevel,
    int BlocklistPatterns,
    int DiskEntries,
    int ArrInstances,
    int ClientInstances,
    int IdleSeconds,
    int LongRunMinutes,
    string MockImage,
    string MockAdminUrl,
    int Puid,
    int Pgid)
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
            Console.Error.WriteLine("Usage: --mode driver --scenario <name> --output <dir> [--repeat N] [--app-url ...] [--mock-url ...] [--app-container ...] [--items N] [--episodes-per-series N] [--queue-items N] [--torrents N] [--files-per-torrent N] [--blocked-file-share F] [--seed N] [--sample-interval-ms N] [--max-wait-seconds N] [--page-requests N] [--page-concurrency N] [--event-retention-days N] [--client qbittorrent|transmission|deluge|utorrent|rtorrent|sabnzbd|amule] [--library small|medium|large] [--db sqlite|postgres] [--postgres-host ...] [--postgres-port ...] [--postgres-user ...] [--postgres-password ...] [--postgres-database ...] [--log-level Information] [--blocklist-patterns N] [--disk-entries N] [--arr-instances N] [--client-instances N] [--idle-seconds N] [--long-run-minutes N] [--mock-admin-url ...] [--mock-image ...]");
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

        int arrInstances = ParseInt(map, "--arr-instances", "STRESS_ARR_INSTANCES", null, 1);
        int clientInstances = ParseInt(map, "--client-instances", "STRESS_CLIENT_INSTANCES", null, 1);
        if (arrInstances < 1 || clientInstances < 1)
        {
            Console.Error.WriteLine("--arr-instances and --client-instances must be at least 1");
            return null;
        }

        int idleSeconds = ParseInt(map, "--idle-seconds", "STRESS_IDLE_SECONDS", null, 120);
        int longRunMinutes = ParseInt(map, "--long-run-minutes", "STRESS_LONG_RUN_MINUTES", null, 60);
        if (idleSeconds < 1 || longRunMinutes < 1)
        {
            Console.Error.WriteLine("--idle-seconds and --long-run-minutes must be at least 1");
            return null;
        }

        int blocklistPatterns = ParseInt(map, "--blocklist-patterns", "STRESS_BLOCKLIST_PATTERNS", null, 5000);
        if (blocklistPatterns < 1)
        {
            Console.Error.WriteLine("--blocklist-patterns must be at least 1");
            return null;
        }

        string logLevelRaw = map.GetValueOrDefault("--log-level")
            ?? Environment.GetEnvironmentVariable("STRESS_LOG_LEVEL")
            ?? "Information";
        if (!TryNormalizeLogLevel(logLevelRaw, out string logLevel))
        {
            Console.Error.WriteLine($"unknown log level '{logLevelRaw}'");
            return null;
        }

        DownloadClientTypeName client = ParseClient(map.GetValueOrDefault("--client") ?? Environment.GetEnvironmentVariable("STRESS_CLIENT"));
        string? library = map.GetValueOrDefault("--library") ?? Environment.GetEnvironmentVariable("STRESS_LIBRARY");

        int? explicitItems = map.TryGetValue("--items", out string? itemsValue)
            ? TryParseInt(itemsValue)
            : TryParseInt(
                isRadarr
                    ? Environment.GetEnvironmentVariable("STRESS_ITEMS_MOVIES") ?? Environment.GetEnvironmentVariable("STRESS_MOVIES")
                    : Environment.GetEnvironmentVariable("STRESS_ITEMS_SERIES") ?? Environment.GetEnvironmentVariable("STRESS_SERIES"));
        int? movies = isRadarr ? explicitItems : TryParseInt(Environment.GetEnvironmentVariable("STRESS_ITEMS_MOVIES") ?? Environment.GetEnvironmentVariable("STRESS_MOVIES"));
        int? series = isRadarr ? TryParseInt(Environment.GetEnvironmentVariable("STRESS_ITEMS_SERIES") ?? Environment.GetEnvironmentVariable("STRESS_SERIES")) : explicitItems;

        LibrarySizes sizes = LibrarySizes.Resolve(
            library,
            torrents: ParseNullableInt(map, "--torrents", "STRESS_ITEMS_TORRENTS"),
            filesPerTorrent: ParseNullableInt(map, "--files-per-torrent", "STRESS_ITEMS_TORRENT_FILES"),
            movies: movies,
            series: series,
            episodesPerSeries: ParseNullableInt(map, "--episodes-per-series", "STRESS_ITEMS_EPISODES", "STRESS_EPISODES_PER_SERIES"),
            queueRecords: ParseNullableInt(map, "--queue-items", "STRESS_ITEMS_QUEUE"));

        int diskEntries = ParseNullableInt(map, "--disk-entries", "STRESS_DISK_ENTRIES")
            ?? checked(sizes.Torrents * Math.Max(1, sizes.FilesPerTorrent) * 5 / 4);
        if (diskEntries < 1)
        {
            Console.Error.WriteLine("--disk-entries must be at least 1");
            return null;
        }

        string mockUrl = map.GetValueOrDefault("--mock-url", Environment.GetEnvironmentVariable("STRESS_MOCK_URL") ?? "http://mock-arr:9100");
        int mockPort = TryParseInt(Environment.GetEnvironmentVariable("STRESS_MOCK_PORT")) ?? 9100;

        return new DriverOptions(
            scenario,
            map.GetValueOrDefault("--app-url", Environment.GetEnvironmentVariable("STRESS_APP_URL") ?? $"http://localhost:{Environment.GetEnvironmentVariable("STRESS_APP_PORT") ?? "5000"}"),
            mockUrl,
            map.GetValueOrDefault("--app-container", Environment.GetEnvironmentVariable("STRESS_APP_CONTAINER") ?? $"{projectName}-app-1"),
            isRadarr ? sizes.Movies : sizes.Series,
            sizes.EpisodesPerSeries,
            sizes.QueueRecords,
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
            sizes.Torrents,
            sizes.FilesPerTorrent,
            ParseDouble(map, "--blocked-file-share", "STRESS_BLOCKED_FILE_SHARE", 0.25),
            ParseInt(map, "--page-requests", "STRESS_PAGE_REQUESTS", null, 50),
            ParseInt(map, "--page-concurrency", "STRESS_PAGE_CONCURRENCY", null, 4),
            ParseInt(map, "--event-retention-days", "STRESS_EVENT_RETENTION_DAYS", null, 7),
            client,
            logLevel,
            blocklistPatterns,
            diskEntries,
            arrInstances,
            clientInstances,
            idleSeconds,
            longRunMinutes,
            map.GetValueOrDefault("--mock-image", Environment.GetEnvironmentVariable("STRESS_MOCK_IMAGE") ?? $"{projectName}-mock"),
            map.GetValueOrDefault("--mock-admin-url", Environment.GetEnvironmentVariable("STRESS_MOCK_ADMIN_URL") ?? $"http://localhost:{mockPort}"),
            ParseInt(map, "--puid", "STRESS_PUID", null, 1000),
            ParseInt(map, "--pgid", "STRESS_PGID", null, 1000));
    }

    private static DownloadClientTypeName ParseClient(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DownloadClientTypeName.qBittorrent;
        }

        if (!Enum.TryParse(raw.Trim(), ignoreCase: true, out DownloadClientTypeName client)
            || client is DownloadClientTypeName.Unknown
            || !Enum.IsDefined(client))
        {
            throw new ArgumentException($"unknown download client '{raw}'. Expected qbittorrent, transmission, deluge, utorrent, rtorrent, sabnzbd or amule.");
        }

        return client;
    }

    private static bool TryNormalizeLogLevel(string raw, out string level)
    {
        string trimmed = raw.Trim();
        if (Enum.TryParse<Serilog.Events.LogEventLevel>(trimmed, ignoreCase: true, out Serilog.Events.LogEventLevel parsed)
            && Enum.IsDefined(parsed))
        {
            level = parsed.ToString();
            return true;
        }

        level = string.Empty;
        return false;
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

    private static int? ParseNullableInt(
        Dictionary<string, string> map,
        string cliKey,
        string? envKey,
        string? fallbackEnvKey = null)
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

        return TryParseInt(raw);
    }

    private static int? TryParseInt(string? raw)
    {
        return int.TryParse(raw, out int value) ? value : null;
    }
}
