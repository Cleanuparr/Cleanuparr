using Cleanuparr.Infrastructure.Features.DatabaseMigration;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Providers;
using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using DotNet.Testcontainers.Builders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NSubstitute;
using Shouldly;
using Testcontainers.PostgreSql;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Persistence;

[Collection("SeedParity")]
public sealed class InterruptedMigrationRecoveryTests : IDisposable
{
    private const string StaleEventsMigration = "20260706084236_EventStreamRework";

    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(30);

    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-interrupted-config-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();

    public InterruptedMigrationRecoveryTests()
    {
        ConfigurationPathProvider.SetConfigPath(_configDir);
    }

    public void Dispose()
    {
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    [Fact]
    public async Task Leftover_lock_with_pending_migrations_finishes_and_removes_the_row()
    {
        using SqliteTestDatabase sqlite = SqliteTestDatabase.Create("interrupted-pending");
        await using (DataContext seed = sqlite.CreateContext<DataContext>())
        {
            await seed.Database.MigrateAsync(seed.Database.GetMigrations().First()).WaitAsync(TestTimeout);
            await MigrationLockTestHelper.PlantLockRowAsync(seed.Database);
        }

        List<string> warnings = new();
        using IUpgradeLock upgradeLock = await sqlite.Provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        await using (DataContext context = sqlite.CreateContext<DataContext>())
        {
            await DatabaseMigrationRunner
                .MigrateAsync(sqlite.Provider, context.Database, DbContextKind.Data, upgradeLock, warnings.Add, CancellationToken.None)
                .WaitAsync(TestTimeout);
        }

        warnings.Count.ShouldBe(1);
        warnings[0].ShouldContain("interrupted");

        await using DataContext assert = sqlite.CreateContext<DataContext>();
        (await assert.Database.GetPendingMigrationsAsync().WaitAsync(TestTimeout)).ShouldBeEmpty();
        (await MigrationLockTestHelper.CountLockRowsAsync(assert.Database).WaitAsync(TestTimeout)).ShouldBe(0);
    }

    [Fact]
    public async Task Fresh_database_migrates_without_warning()
    {
        using SqliteTestDatabase sqlite = SqliteTestDatabase.Create("interrupted-fresh");
        List<string> warnings = new();

        using IUpgradeLock upgradeLock = await sqlite.Provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        await using DataContext context = sqlite.CreateContext<DataContext>();
        await DatabaseMigrationRunner
            .MigrateAsync(sqlite.Provider, context.Database, DbContextKind.Data, upgradeLock, warnings.Add, CancellationToken.None)
            .WaitAsync(TestTimeout);

        warnings.ShouldBeEmpty();
        (await context.Database.GetPendingMigrationsAsync().WaitAsync(TestTimeout)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Up_to_date_database_clears_leftover_lock()
    {
        using SqliteTestDatabase sqlite = SqliteTestDatabase.Create("interrupted-current");
        await using (DataContext seed = sqlite.CreateContext<DataContext>())
        {
            await seed.Database.MigrateAsync().WaitAsync(TestTimeout);
            await MigrationLockTestHelper.PlantLockRowAsync(seed.Database);
        }

        List<string> warnings = new();
        using IUpgradeLock upgradeLock = await sqlite.Provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        await using (DataContext context = sqlite.CreateContext<DataContext>())
        {
            await DatabaseMigrationRunner
                .MigrateAsync(sqlite.Provider, context.Database, DbContextKind.Data, upgradeLock, warnings.Add, CancellationToken.None)
                .WaitAsync(TestTimeout);
        }

        warnings.Count.ShouldBe(1);
        warnings[0].ShouldContain("interrupted");

        await using DataContext assert = sqlite.CreateContext<DataContext>();
        (await MigrationLockTestHelper.CountLockRowsAsync(assert.Database).WaitAsync(TestTimeout)).ShouldBe(0);
    }

    [SkippableFact]
    public async Task Postgres_migrator_clears_leftover_lock_in_sqlite_source()
    {
        PostgreSqlContainer postgresContainer = await StartPostgresOrSkipAsync();
        string tempConfigDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-interrupted-source-{Guid.NewGuid():N}");
        string previousConfigPath = ConfigurationPathProvider.GetConfigPath();

        try
        {
            ConfigurationPathProvider.SetConfigPath(tempConfigDir);
            await SeedStaleEventsSourceAsync();
            InitializeDatabaseConfig(postgresContainer);

            IProgress<string> progress = Substitute.For<IProgress<string>>();
            SqliteToPostgresMigrator migrator = new();

            MigrationResult result = await migrator
                .RunAsync(force: false, progress, CancellationToken.None)
                .WaitAsync(TestTimeout);

            result.Success.ShouldBeTrue(result.Error);
            progress.Received(1).Report(Arg.Is<string>(message => message.Contains("interrupted")));

            await using EventsContext events = EventsContext.CreateStaticInstance();
            (await events.Database.GetPendingMigrationsAsync().WaitAsync(TestTimeout)).ShouldBeEmpty();
            (await MigrationLockTestHelper.CountLockRowsAsync(events.Database).WaitAsync(TestTimeout)).ShouldBe(0);
        }
        finally
        {
            DatabaseConfigProvider.Initialize(new ConfigurationBuilder().Build());
            ConfigurationPathProvider.SetConfigPath(previousConfigPath);
            await postgresContainer.DisposeAsync();

            if (Directory.Exists(tempConfigDir))
            {
                Directory.Delete(tempConfigDir, recursive: true);
            }
        }
    }

    private static async Task SeedStaleEventsSourceAsync()
    {
        await using EventsContext events = EventsContext.CreateStaticInstance();
        await events.Database.MigrateAsync(StaleEventsMigration).WaitAsync(TestTimeout);
        await MigrationLockTestHelper.PlantLockRowAsync(events.Database);
    }

    private static async Task<PostgreSqlContainer> StartPostgresOrSkipAsync()
    {
        try
        {
            PostgreSqlContainer container = new PostgreSqlBuilder()
                .WithImage("postgres:17")
                .Build();

            await container.StartAsync().WaitAsync(TimeSpan.FromMinutes(2));
            return container;
        }
        catch (DockerUnavailableException exception)
        {
            throw new SkipException($"Docker is unavailable, skipping interrupted source migration test: {exception.Message}");
        }
    }

    private static void InitializeDatabaseConfig(PostgreSqlContainer postgresContainer)
    {
        NpgsqlConnectionStringBuilder parsed = new(postgresContainer.GetConnectionString());

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ConfigurationKeys.PostgresHost] = parsed.Host,
                [ConfigurationKeys.PostgresPort] = parsed.Port.ToString(),
                [ConfigurationKeys.PostgresUser] = parsed.Username,
                [ConfigurationKeys.PostgresPassword] = parsed.Password,
                [ConfigurationKeys.PostgresDatabase] = parsed.Database,
            })
            .Build();

        DatabaseConfigProvider.Initialize(configuration);
    }
}
