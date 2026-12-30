using System.Reflection;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Providers;
using Cleanuparr.Persistence.Startup;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Api;

public static class HostExtensions
{
    public static IHost Init(this WebApplication app)
    {
        ILogger<Program> logger = app.Services.GetRequiredService<ILogger<Program>>();
        AppStatusSnapshot statusSnapshot = app.Services.GetRequiredService<AppStatusSnapshot>();

        Version? version = Assembly.GetExecutingAssembly().GetName().Version;
        string? formattedVersion = FormatVersion(version);

        if (statusSnapshot.UpdateCurrentVersion(formattedVersion, out _))
        {
            logger.LogDebug("App status current version set to {Version}", formattedVersion);
        }

        logger.LogInformation(
            version is null
                ? "Cleanuparr version not detected"
                : $"Cleanuparr {formattedVersion}"
        );

        logger.LogInformation("timezone: {tz}", TimeZoneInfo.Local.DisplayName);

        LogGcConfiguration(logger);

        return app;
    }

    private static void LogGcConfiguration(ILogger logger)
    {
        // Surface the active GC settings
        GCMemoryInfo info = GC.GetGCMemoryInfo();
        long totalAvailableMb = info.TotalAvailableMemoryBytes / (1024 * 1024);
        long heapHardLimitMb = info.HighMemoryLoadThresholdBytes / (1024 * 1024);

        logger.LogInformation(
            "Garbage Collector config | server={ServerGC} concurrent={ConcurrentGC} latencyMode={Latency} totalAvailable={TotalMb} MB highMemoryLoadThreshold={HighMb} MB",
            System.Runtime.GCSettings.IsServerGC,
            info.Concurrent,
            System.Runtime.GCSettings.LatencyMode,
            totalAvailableMb,
            heapHardLimitMb);
    }

    private static string? FormatVersion(Version? version)
    {
        if (version is null)
        {
            return null;
        }

        if (version.Build >= 0)
        {
            return $"v{version.Major}.{version.Minor}.{version.Build}";
        }

        return $"v{version.Major}.{version.Minor}";
    }

    public static async Task<WebApplicationBuilder> InitAsync(this WebApplicationBuilder builder)
    {
        IDatabaseProvider provider = DatabaseProviderFactory.Current;

        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
        ILogger logger = loggerFactory.CreateLogger(nameof(HostExtensions));
        Action<string> warn = message => logger.LogWarning("{Message}", message);

        using IUpgradeLock upgradeLock = await provider.AcquireUpgradeLockAsync(TimeProvider.System, CancellationToken.None);
        await using DataContext configContext = DataContext.CreateStaticInstance();
        await using EventsContext eventsContext = EventsContext.CreateStaticInstance();
        await using UsersContext usersContext = UsersContext.CreateStaticInstance();

        // Opening a 0 byte file creates a fresh database, so check before any context opens one.
        provider.ValidateStartupFiles();

        // Apply data db migrations first: events migrations may ATTACH cleanuparr.db
        // and reference its schema, so it must be up to date before events migrate.
        await DatabaseMigrationRunner.MigrateAsync(provider, configContext.Database, DbContextKind.Data, upgradeLock, warn, CancellationToken.None);
        await provider.OnPostMigrateAsync(configContext.Database, DbContextKind.Data, CancellationToken.None);
        await MigrateDownloadClientUserInfoAsync(configContext);

        await DatabaseMigrationRunner.MigrateAsync(provider, eventsContext.Database, DbContextKind.Events, upgradeLock, warn, CancellationToken.None);
        await provider.OnPostMigrateAsync(eventsContext.Database, DbContextKind.Events, CancellationToken.None);

        await DatabaseMigrationRunner.MigrateAsync(provider, usersContext.Database, DbContextKind.Users, upgradeLock, warn, CancellationToken.None);
        await provider.OnPostMigrateAsync(usersContext.Database, DbContextKind.Users, CancellationToken.None);

        upgradeLock.Dispose();

        await DeleteSigningKeyWithoutAccountAsync(usersContext);
        await ApplyConfiguredApiKeyAsync(usersContext);
        RestrictConfigFilePermissions();

        return builder;
    }

    private static async Task DeleteSigningKeyWithoutAccountAsync(UsersContext context)
    {
        if (await context.Users.AnyAsync())
        {
            return;
        }

        JwtService.DeleteSigningKey();
    }

    private static void RestrictConfigFilePermissions()
    {
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
        ConfigFilePermissions.Restrict(
            ConfigurationPathProvider.GetConfigPath(),
            loggerFactory.CreateLogger(nameof(ConfigFilePermissions)));
    }

    /// <summary>
    /// Moves URL userinfo out of download client hosts.
    /// DI does not exist yet, so the migrator gets its own console logger.
    /// </summary>
    private static async Task MigrateDownloadClientUserInfoAsync(DataContext context)
    {
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
        DownloadClientUserInfoMigrator migrator = new(loggerFactory.CreateLogger<DownloadClientUserInfoMigrator>());
        await migrator.MigrateAsync(context, CancellationToken.None);
    }

    private static async Task ApplyConfiguredApiKeyAsync(UsersContext context)
    {
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
        ConfiguredApiKeyApplier applier = new(loggerFactory.CreateLogger<ConfiguredApiKeyApplier>(), TimeProvider.System);
        await applier.ApplyAsync(context, ApiKeyConfigProvider.ConfiguredKey, CancellationToken.None);
    }
}