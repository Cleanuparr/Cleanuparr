using Cleanuparr.Infrastructure.Features.DatabaseMigration;
using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DatabaseMigration;

[Collection("SeedParity")]
public sealed class EmptySourceDatabaseTests : IDisposable
{
    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-migrator-empty-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();

    public EmptySourceDatabaseTests()
    {
        Directory.CreateDirectory(_configDir);
        ConfigurationPathProvider.SetConfigPath(_configDir);
        DatabaseConfigProvider.Initialize(new ConfigurationBuilder().Build());
    }

    public void Dispose()
    {
        DatabaseConfigProvider.Initialize(new ConfigurationBuilder().Build());
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_refuses_an_empty_source_file_beside_a_populated_one()
    {
        File.WriteAllBytes(Path.Combine(_configDir, "cleanuparr.db"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_configDir, "events.db"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_configDir, "users.db"), []);
        SqliteToPostgresMigrator migrator = new();

        MigrationResult result = await migrator.RunAsync(force: false, null, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        string expectedPath = Path.GetFullPath(Path.Combine(_configDir, "users.db"));
        result.Error.ShouldContain(expectedPath);
        result.Error.ShouldContain("Restore a backup of it, or delete it to start with a new one.");
        result.Error.ShouldContain("Deleting it opens the account setup again.");
        result.Error.ShouldNotContain("POSTGRES_HOST");
    }

    [Fact]
    public async Task RunAsync_does_not_refuse_a_missing_source_file()
    {
        File.WriteAllBytes(Path.Combine(_configDir, "cleanuparr.db"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_configDir, "events.db"), [1, 2, 3]);
        SqliteToPostgresMigrator migrator = new();

        MigrationResult result = await migrator.RunAsync(force: false, null, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Error.ShouldNotBeNull();
        result.Error.ShouldContain(ConfigurationKeys.PostgresHost);
    }
}
