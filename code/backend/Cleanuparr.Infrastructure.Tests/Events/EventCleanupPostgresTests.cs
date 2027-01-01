using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events;
using Cleanuparr.Infrastructure.Features.DryRun;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.Persistence.Providers;
using DotNet.Testcontainers.Builders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Events;

public class EventCleanupPostgresTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [SkippableFact]
    public async Task CleanupStrikesAsync_DeletesInactiveStrikesOnPostgres()
    {
        PostgreSqlContainer container;

        try
        {
            container = new PostgreSqlBuilder()
                .WithImage("postgres:17")
                .Build();

            await container.StartWithRetryAsync();
        }
        catch (DockerUnavailableException exception)
        {
            throw new SkipException($"Docker is unavailable, skipping Postgres cleanup test: {exception.Message}");
        }

        try
        {
            DbContextOptionsBuilder<EventsContext> optionsBuilder = new();
            optionsBuilder
                .UseNpgsql(container.GetConnectionString(), options => options.MigrationsAssembly(PostgresDatabaseProvider.MigrationsAssembly))
                .UseLowerCaseNamingConvention()
                .UseSnakeCaseNamingConvention();

            await using EventsContext context = new(optionsBuilder.Options, new PostgresDatabaseProvider());
            await context.Database.MigrateAsync();

            JobRun run = new() { Id = Guid.NewGuid(), Type = JobType.QueueCleaner, StartedAt = Now.AddHours(-48), CompletedAt = Now.AddHours(-48) };
            context.JobRuns.Add(run);

            DownloadItem inactive = new() { DownloadId = "inactive", Title = "inactive" };
            DownloadItem active = new() { DownloadId = "active", Title = "active" };
            context.DownloadItems.AddRange(inactive, active);
            context.Strikes.AddRange(
                new Strike
                {
                    DownloadItemId = inactive.Id,
                    JobRunId = run.Id,
                    Type = StrikeType.Stalled,
                    CreatedAt = Now.AddHours(-48),
                },
                new Strike
                {
                    DownloadItemId = active.Id,
                    JobRunId = run.Id,
                    Type = StrikeType.Stalled,
                    CreatedAt = Now.AddHours(-48),
                },
                new Strike
                {
                    DownloadItemId = active.Id,
                    JobRunId = run.Id,
                    Type = StrikeType.Stalled,
                    CreatedAt = Now.AddHours(-1),
                });
            await context.SaveChangesAsync();

            EventCleanupService service = new(
                Substitute.For<ILogger<EventCleanupService>>(),
                Substitute.For<IServiceScopeFactory>(),
                new FakeTimeProvider(Now),
                new DryRunActivity());

            await service.CleanupStrikesAsync(context, inactivityWindowHours: 24);

            List<Guid> remainingStrikeItems = await context.Strikes.Select(s => s.DownloadItemId).ToListAsync();
            remainingStrikeItems.ShouldAllBe(id => id == active.Id);
            remainingStrikeItems.Count.ShouldBe(2);

            List<string> remainingDownloads = await context.DownloadItems.Select(d => d.DownloadId).ToListAsync();
            remainingDownloads.ShouldBe(["active"]);
        }
        finally
        {
            await container.DisposeAsync();
        }
    }
}
