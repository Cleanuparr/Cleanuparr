using System.Globalization;
using Cleanuparr.Shared.Enums;

namespace Cleanuparr.StressTests.Seeder;

public sealed record SeederOptions(
    string ConfigDir,
    DatabaseProvider DatabaseProvider,
    string Preset,
    int Seed,
    DateTimeOffset Now,
    bool Force,
    bool VerifyOnly,
    SeederSizes Sizes)
{
    public static SeederOptions? Parse(string[] args)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        HashSet<string> flags = new(StringComparer.Ordinal);
        string[] valueOptions =
        [
            "--config", "--db", "--preset", "--seed", "--now",
            "--items-events", "--events",
            "--items-manual-events", "--manual-events",
            "--items-strikes", "--strikes",
            "--items-download-items", "--download-items",
            "--items-job-runs", "--job-runs",
            "--items-seeker-history", "--seeker-history",
            "--items-seeker-cycles", "--seeker-cycles",
            "--items-cf-entries", "--cf-entries",
            "--items-cf-history", "--cf-history",
        ];

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--force" or "--verify")
            {
                flags.Add(arg);
                continue;
            }

            string? key = null;
            string? value = null;
            int equalsIndex = arg.IndexOf('=');
            if (equalsIndex > 0)
            {
                key = arg[..equalsIndex];
                if (!valueOptions.Contains(key))
                {
                    Console.Error.WriteLine($"unknown or incomplete seed option '{arg}'");
                    return null;
                }

                value = arg[(equalsIndex + 1)..];
            }
            else if (valueOptions.Contains(arg) && i + 1 < args.Length)
            {
                key = arg;
                value = args[++i];
            }

            if (key is null || value is null)
            {
                Console.Error.WriteLine($"unknown or incomplete seed option '{arg}'");
                return null;
            }

            options[key] = value;
        }

        string configDir = options.GetValueOrDefault("--config")
            ?? Environment.GetEnvironmentVariable("CLEANUPARR_CONFIG_PATH")
            ?? (Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true"
                ? "/config"
                : Path.Combine(AppContext.BaseDirectory, "config"));

        string dbValue = options.GetValueOrDefault("--db")
            ?? Environment.GetEnvironmentVariable("STRESS_DB")
            ?? Environment.GetEnvironmentVariable("DATABASE_PROVIDER")
            ?? "sqlite";
        DatabaseProvider db = dbValue.Trim().ToLowerInvariant() switch
        {
            "sqlite" => DatabaseProvider.Sqlite,
            "postgres" or "postgresql" => DatabaseProvider.Postgres,
            _ => throw new ArgumentException($"unknown database provider '{dbValue}'"),
        };

        string? library = Environment.GetEnvironmentVariable("STRESS_LIBRARY");
        string preset = options.GetValueOrDefault("--preset")
            ?? Environment.GetEnvironmentVariable("STRESS_SEED_PRESET")
            ?? Environment.GetEnvironmentVariable("STRESS_PRESET")
            ?? (string.IsNullOrWhiteSpace(library) ? null : library)
            ?? SeederPresets.DefaultPreset;
        SeederSizes sizes = SeederPresets.Resolve(preset);

        int seed = ReadInt(options, "--seed", "STRESS_SEED", 42);
        DateTimeOffset now = ReadNow(options.GetValueOrDefault("--now") ?? Environment.GetEnvironmentVariable("STRESS_NOW"));

        sizes = ApplyOverride(options, sizes, ["--items-events", "--events"], "STRESS_ITEMS_EVENTS",
            value => sizes with { Events = value });
        sizes = ApplyOverride(options, sizes, ["--items-manual-events", "--manual-events"], "STRESS_ITEMS_MANUAL_EVENTS",
            value => sizes with { ManualEvents = value });
        sizes = ApplyOverride(options, sizes, ["--items-strikes", "--strikes"], "STRESS_ITEMS_STRIKES",
            value => sizes with { Strikes = value });
        sizes = ApplyOverride(options, sizes, ["--items-download-items", "--download-items"], "STRESS_ITEMS_DOWNLOAD_ITEMS",
            value => sizes with { DownloadItems = value });
        sizes = ApplyOverride(options, sizes, ["--items-job-runs", "--job-runs"], "STRESS_ITEMS_JOB_RUNS",
            value => sizes with { JobRuns = value });
        sizes = ApplyOverride(options, sizes, ["--items-seeker-history", "--seeker-history"], "STRESS_ITEMS_SEEKER_HISTORY",
            value => sizes with { SeekerHistory = value });
        sizes = ApplyOverride(options, sizes, ["--items-seeker-cycles", "--seeker-cycles"], "STRESS_ITEMS_SEEKER_CYCLES",
            value => sizes with { SeekerCycles = value });
        sizes = ApplyOverride(options, sizes, ["--items-cf-entries", "--cf-entries"], "STRESS_ITEMS_CF_ENTRIES",
            value => sizes with { CustomFormatScoreEntries = value });
        sizes = ApplyOverride(options, sizes, ["--items-cf-history", "--cf-history"], "STRESS_ITEMS_CF_HISTORY",
            value => sizes with { CustomFormatScoreHistory = value });

        return new SeederOptions(
            configDir,
            db,
            preset,
            seed,
            TruncateToMicroseconds(now),
            flags.Contains("--force"),
            flags.Contains("--verify"),
            sizes);
    }

    private static SeederSizes ApplyOverride(
        Dictionary<string, string> options,
        SeederSizes current,
        string[] cliKeys,
        string envKey,
        Func<long, SeederSizes> apply)
    {
        string? raw = cliKeys.Select(key => options.GetValueOrDefault(key)).FirstOrDefault(value => value is not null);
        raw ??= Environment.GetEnvironmentVariable(envKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return current;
        }

        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) || value < 0)
        {
            throw new ArgumentException($"{envKey} must be a non-negative integer, got '{raw}'");
        }

        return apply(value);
    }

    private static int ReadInt(Dictionary<string, string> options, string cliKey, string envKey, int fallback)
    {
        string? raw = options.GetValueOrDefault(cliKey) ?? Environment.GetEnvironmentVariable(envKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            throw new ArgumentException($"{envKey} must be an integer, got '{raw}'");
        }

        return value;
    }

    private static DateTimeOffset ReadNow(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return DateTimeOffset.UtcNow;
        }

        if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
        {
            throw new ArgumentException($"--now must be an ISO-8601 timestamp, got '{raw}'");
        }

        return parsed.ToUniversalTime();
    }

    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
    {
        long ticks = value.UtcTicks;
        long truncated = ticks - (ticks % 10);
        return new DateTimeOffset(truncated, TimeSpan.Zero);
    }
}
