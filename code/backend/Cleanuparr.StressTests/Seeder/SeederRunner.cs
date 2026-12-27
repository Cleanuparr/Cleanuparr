using System.Diagnostics;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Enums;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Cleanuparr.StressTests.Seeder;

public static class SeederRunner
{
    private const int BatchSize = 5_000;

    public static async Task<SeederExecutionResult> ExecuteAsync(
        SeederOptions options,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        try
        {
            if (!options.VerifyOnly)
            {
                string? sizeError = ValidateSizes(options.Sizes);
                if (sizeError is not null)
                {
                    return new SeederExecutionResult(false, sizeError, [], new Dictionary<string, long>(), stopwatch.ElapsedMilliseconds);
                }
            }

            ConfigurationPathProvider.SetConfigPath(options.ConfigDir);
            IDatabaseProvider provider = CreateProvider(options);
            await using EventsContext context = CreateContext(provider);
            await context.Database.MigrateAsync(cancellationToken);
            await provider.OnPostMigrateAsync(context.Database, DbContextKind.Events, cancellationToken);

            if (options.VerifyOnly)
            {
                IReadOnlyList<TableVerification> verified = await SeederVerifier.VerifyAsync(context, cancellationToken);
                await PrintVerification(output, verified);
                return new SeederExecutionResult(true, null, verified, new Dictionary<string, long>(), stopwatch.ElapsedMilliseconds);
            }

            bool hasRows = await context.Events.AnyAsync(cancellationToken)
                || await context.ManualEvents.AnyAsync(cancellationToken)
                || await context.Strikes.AnyAsync(cancellationToken)
                || await context.DownloadItems.AnyAsync(cancellationToken)
                || await context.JobRuns.AnyAsync(cancellationToken)
                || await context.SeekerHistory.AnyAsync(cancellationToken)
                || await context.SeekerCycles.AnyAsync(cancellationToken)
                || await context.CustomFormatScoreEntries.AnyAsync(cancellationToken)
                || await context.CustomFormatScoreHistory.AnyAsync(cancellationToken);
            if (hasRows && !options.Force)
            {
                return new SeederExecutionResult(
                    false,
                    "Refusing to seed: the events database already holds seeded rows. Pass --force to replace them.",
                    [],
                    new Dictionary<string, long>(),
                    stopwatch.ElapsedMilliseconds);
            }

            if (options.Force)
            {
                await ClearAsync(context, cancellationToken);
            }

            await provider.PrepareBulkWriteAsync(context.Database, cancellationToken);

            SeederDataFactory factory = new(options);
            Dictionary<string, long> seededCounts = new();
            await SeedTableAsync(context, "job_runs", options.Sizes.JobRuns, factory.BuildJobRun, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "download_items", options.Sizes.DownloadItems, factory.BuildDownloadItem, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "seeker_cycles", options.Sizes.SeekerCycles, factory.BuildSeekerCycle, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "strikes", options.Sizes.Strikes, factory.BuildStrike, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "custom_format_score_entries", options.Sizes.CustomFormatScoreEntries, factory.BuildCustomFormatScoreEntry, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "events", options.Sizes.Events, factory.BuildAppEvent, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "manual_events", options.Sizes.ManualEvents, factory.BuildManualEvent, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "seeker_history", options.Sizes.SeekerHistory, factory.BuildSeekerHistory, seededCounts, output, cancellationToken);
            await SeedTableAsync(context, "custom_format_score_history", options.Sizes.CustomFormatScoreHistory, factory.BuildCustomFormatScoreHistory, seededCounts, output, cancellationToken);

            await provider.CheckpointAsync(context.Database, cancellationToken);

            IReadOnlyList<TableVerification> verification = await SeederVerifier.VerifyAsync(context, cancellationToken);
            await output.WriteLineAsync($"seeded events database in {stopwatch.ElapsedMilliseconds} ms");
            await PrintVerification(output, verification);
            return new SeederExecutionResult(true, null, verification, seededCounts, stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new SeederExecutionResult(false, ex.Message, [], new Dictionary<string, long>(), stopwatch.ElapsedMilliseconds);
        }
    }

    private static string? ValidateSizes(SeederSizes sizes)
    {
        if (sizes.Strikes > 0 && sizes.DownloadItems == 0)
        {
            return "Cannot seed strikes without download items: set --items-download-items above 0.";
        }

        if (sizes.Strikes > 0 && sizes.JobRuns == 0)
        {
            return "Cannot seed strikes without job runs: set --items-job-runs above 0.";
        }

        return null;
    }

    public static async Task PrintVerification(TextWriter output, IReadOnlyList<TableVerification> verification)
    {
        foreach (TableVerification table in verification)
        {
            await output.WriteLineAsync($"{table.Table} count={table.Count} checksum={table.Checksum}");
        }
    }

    private static IDatabaseProvider CreateProvider(SeederOptions options)
    {
        if (options.DatabaseProvider is DatabaseProvider.Postgres)
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddJsonFile(ConfigurationPathProvider.GetConfigFilePath(), optional: true)
                .AddEnvironmentVariables()
                .Build();
            DatabaseConfigProvider.Initialize(configuration);
            return new PostgresDatabaseProvider();
        }

        return new SqliteDatabaseProvider();
    }

    private static EventsContext CreateContext(IDatabaseProvider provider)
    {
        DbContextOptionsBuilder<EventsContext> builder = new();
        provider.ConfigureContext(builder, DbContextKind.Events);
        return new EventsContext(builder.Options, provider);
    }

    private static async Task ClearAsync(EventsContext context, CancellationToken cancellationToken)
    {
        await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(cancellationToken);
        await context.Events.ExecuteDeleteAsync(cancellationToken);
        await context.ManualEvents.ExecuteDeleteAsync(cancellationToken);
        await context.Strikes.ExecuteDeleteAsync(cancellationToken);
        await context.DownloadItems.ExecuteDeleteAsync(cancellationToken);
        await context.JobRuns.ExecuteDeleteAsync(cancellationToken);
        await context.SeekerHistory.ExecuteDeleteAsync(cancellationToken);
        await context.SeekerCycles.ExecuteDeleteAsync(cancellationToken);
        await context.CustomFormatScoreEntries.ExecuteDeleteAsync(cancellationToken);
        await context.CustomFormatScoreHistory.ExecuteDeleteAsync(cancellationToken);
        await context.SearchQueue.ExecuteDeleteAsync(cancellationToken);
        await context.SeekerCommandTrackers.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task SeedTableAsync<TEntity>(
        EventsContext context,
        string table,
        long count,
        Func<long, TEntity> factory,
        Dictionary<string, long> seededCounts,
        TextWriter output,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        if (count > 0)
        {
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction =
                await context.Database.BeginTransactionAsync(cancellationToken);
            DbSet<TEntity> set = context.Set<TEntity>();
            bool autoDetect = context.ChangeTracker.AutoDetectChangesEnabled;
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            try
            {
                for (long start = 0; start < count; start += BatchSize)
                {
                    int batchCount = (int)Math.Min(BatchSize, count - start);
                    List<TEntity> batch = new(batchCount);
                    for (int i = 0; i < batchCount; i++)
                    {
                        batch.Add(factory(start + i));
                    }

                    await set.AddRangeAsync(batch, cancellationToken);
                    await context.SaveChangesAsync(cancellationToken);
                    context.ChangeTracker.Clear();
                }
            }
            finally
            {
                context.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
            }

            await transaction.CommitAsync(cancellationToken);
        }

        seededCounts[table] = count;
        await output.WriteLineAsync($"table={table} rows={count} ms={stopwatch.ElapsedMilliseconds}");
    }
}
