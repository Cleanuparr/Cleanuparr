using System.Globalization;
using Cleanuparr.Api.DependencyInjection;
using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Api.Features.General.Contracts.Requests;
using Cleanuparr.Api.Features.General.Controllers;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Infrastructure.Features.DryRun;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Infrastructure.Logging;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Shared.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Serilog;
using Serilog.Events;
using Shouldly;
using Xunit;
using SerilogLogger = Serilog.ILogger;

namespace Cleanuparr.Api.Tests.Features.General;

public sealed class LoggingReconfigureTests : IDisposable
{
    private sealed class FailingSaveDataContext : DataContext
    {
        public FailingSaveDataContext(DbContextOptions<DataContext> options) : base(options)
        {
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            throw new InvalidOperationException("Simulated save failure");
        }
    }

    private readonly string _tempDir;
    private readonly string _previousConfigPath;
    private readonly string? _previousConfigPathEnv;
    private readonly string? _previousLogsPathEnv;
    private readonly SerilogLogger _previousLogger;
    private readonly LogEventLevel _previousLevel;
    private readonly HashSet<SerilogLogger> _createdLoggers = new(ReferenceEqualityComparer.Instance);
    private CurrentPasswordService? _currentPasswordService;

    public LoggingReconfigureTests()
    {
        _previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        _previousConfigPathEnv = Environment.GetEnvironmentVariable(ConfigurationKeys.ConfigPath);
        _previousLogsPathEnv = Environment.GetEnvironmentVariable(ConfigurationKeys.LogsPath);
        _previousLogger = Serilog.Log.Logger;
        _previousLevel = LoggingConfigManager.LevelSwitch.MinimumLevel;

        _tempDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-logging-reconfigure-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        Environment.SetEnvironmentVariable(ConfigurationKeys.ConfigPath, _tempDir);
        Environment.SetEnvironmentVariable(ConfigurationKeys.LogsPath, null);
        ConfigurationPathProvider.SetConfigPath(_tempDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ConfigurationKeys.ConfigPath, _previousConfigPathEnv);
        Environment.SetEnvironmentVariable(ConfigurationKeys.LogsPath, _previousLogsPathEnv);
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        Serilog.Log.Logger = _previousLogger;
        LoggingConfigManager.LevelSwitch.MinimumLevel = _previousLevel;

        foreach (SerilogLogger created in _createdLoggers)
        {
            if (created is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private void TrackLogger(SerilogLogger logger)
    {
        _createdLoggers.Add(logger);
    }

    private void SeedDatabase(LoggingConfig logConfig)
    {
        using DataContext context = DataContext.CreateStaticInstance();
        context.Database.EnsureCreated();
        context.GeneralConfigs.Add(new GeneralConfig
        {
            Id = Guid.NewGuid(),
            DryRun = false,
            IgnoredDownloads = [],
            Log = logConfig,
        });
        context.SaveChanges();
    }

    private ServiceProvider StartContainerLogging()
    {
        ServiceCollection services = new();
        services.AddLogging(builder => LoggingDI.AddLogging(builder));
        ServiceProvider provider = services.BuildServiceProvider();
        TrackLogger(Serilog.Log.Logger);

        return provider;
    }

    private GeneralConfigController CreateController(DataContext dataContext)
    {
        UsersContext usersContext = new(
            new DbContextOptionsBuilder<UsersContext>()
                .UseSqlite("DataSource=:memory:")
                .Options);

        ProblemDetailsFactory problemDetailsFactory = Substitute.For<ProblemDetailsFactory>();
        problemDetailsFactory
            .CreateProblemDetails(
                Arg.Any<HttpContext>(),
                Arg.Any<int?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>())
            .Returns(call => new ProblemDetails
            {
                Status = call.ArgAt<int?>(1),
                Title = call.ArgAt<string?>(2),
                Detail = call.ArgAt<string?>(4),
            });

        CurrentPasswordService currentPasswordService = new(
            usersContext,
            Substitute.For<IPasswordService>(),
            new LoginAttemptTracker(usersContext, Substitute.For<ILogger<LoginAttemptTracker>>(), TimeProvider.System),
            problemDetailsFactory);

        ServiceProvider requestServices = new ServiceCollection()
            .AddSingleton(Substitute.For<IDynamicHttpClientFactory>())
            .BuildServiceProvider();
        _currentPasswordService = currentPasswordService;

        return new GeneralConfigController(
            Substitute.For<ILogger<GeneralConfigController>>(),
            dataContext,
            new DryRunActivity())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = requestServices },
            },
        };
    }

    private async Task UpdateGeneralConfigAsync(LoggingConfig updatedLogging)
    {
        using DataContext controllerContext = DataContext.CreateStaticInstance();
        GeneralConfigController controller = CreateController(controllerContext);
        GeneralConfig existing = await controllerContext.GeneralConfigs.AsNoTracking().FirstAsync();

        UpdateGeneralConfigRequest request = new()
        {
            DisplaySupportBanner = existing.DisplaySupportBanner,
            DryRun = existing.DryRun,
            HttpMaxRetries = existing.HttpMaxRetries,
            HttpTimeout = existing.HttpTimeout,
            HttpCertificateValidation = existing.HttpCertificateValidation,
            HttpSendUserAgent = existing.HttpSendUserAgent,
            StatusCheckEnabled = existing.StatusCheckEnabled,
            IgnoredDownloads = existing.IgnoredDownloads,
            ConnectivityCheckEnabled = existing.ConnectivityCheckEnabled,
            ConnectivityCheckUrls = existing.ConnectivityCheckUrls,
            StrikeInactivityWindowHours = existing.StrikeInactivityWindowHours,
            HistoryRetentionDays = existing.HistoryRetentionDays,
            Log = new UpdateLoggingConfigRequest
            {
                Level = updatedLogging.Level,
                RollingSizeMB = updatedLogging.RollingSizeMB,
                RetainedFileCount = updatedLogging.RetainedFileCount,
                TimeLimitHours = updatedLogging.TimeLimitHours,
                ArchiveEnabled = updatedLogging.ArchiveEnabled,
                ArchiveRetainedCount = updatedLogging.ArchiveRetainedCount,
                ArchiveTimeLimitHours = updatedLogging.ArchiveTimeLimitHours,
            },
            Auth = new UpdateAuthConfigRequest(),
        };

        IActionResult result = await controller.UpdateGeneralConfig(request, _currentPasswordService!);
        result.ShouldBeOfType<OkObjectResult>();
        TrackLogger(Serilog.Log.Logger);
    }

    private static LoggingConfig DefaultLoggingConfig() => new()
    {
        Level = LogEventLevel.Information,
        RollingSizeMB = 10,
        RetainedFileCount = 5,
        TimeLimitHours = 24,
        ArchiveEnabled = false,
        ArchiveRetainedCount = 60,
        ArchiveTimeLimitHours = 24 * 30,
    };

    [Fact]
    public async Task UpdateGeneralConfig_AppliesTheNewRollingSizeToTheReloadedLogger()
    {
        LoggingConfig seeded = DefaultLoggingConfig();
        seeded.RollingSizeMB = 0;
        SeedDatabase(seeded);

        using ServiceProvider provider = StartContainerLogging();

        LoggingConfig updated = DefaultLoggingConfig();
        updated.RollingSizeMB = 1;
        await UpdateGeneralConfigAsync(updated);

        string logsPath = ConfigurationPathProvider.GetLogPath();
        string today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string activeLog = Path.Combine(logsPath, $"cleanuparr-{today}.txt");
        string rolledLog = Path.Combine(logsPath, $"cleanuparr-{today}_001.txt");
        // File sink opens lazily and reads the size on open.
        File.WriteAllBytes(activeLog, new byte[1024 * 1024]);

        Serilog.Log.Logger.Information("after size limit");

        File.Exists(rolledLog).ShouldBeTrue();

        await UpdateGeneralConfigAsync(seeded);
        File.WriteAllBytes(rolledLog, new byte[1024 * 1024]);
        Serilog.Log.Logger.Information("after reloading old settings");

        Directory.GetFiles(logsPath, "*.txt").Length.ShouldBe(2);
    }

    [Fact]
    public async Task UpdateGeneralConfig_ContainerLoggerWritesToTheNewFile()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests> containerLogger =
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests>>();
        containerLogger.LogInformation("startup");

        string logsPath = ConfigurationPathProvider.GetLogPath();
        string originalFile = Directory.GetFiles(logsPath, "*.txt").ShouldHaveSingleItem();
        string renamedFile = Path.Combine(logsPath, "before-reconfigure.txt");
        File.Move(originalFile, renamedFile);

        LoggingConfig updated = DefaultLoggingConfig();
        updated.RetainedFileCount = 3;
        await UpdateGeneralConfigAsync(updated);

        string marker = $"marker-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", marker);

        File.Exists(originalFile).ShouldBeTrue(
            $"expected the reconfigured logger to write to {originalFile}");
        File.ReadAllText(originalFile).ShouldContain(marker);
        File.ReadAllText(renamedFile).ShouldNotContain(marker);
    }

    [Fact]
    public async Task UpdateGeneralConfig_FailedSaveLeavesLoggerUnchanged()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        SerilogLogger loggerBefore = Serilog.Log.Logger;

        SqliteConnection connection = new("DataSource=:memory:");
        connection.Open();
        try
        {
            DbContextOptions<DataContext> options = new DbContextOptionsBuilder<DataContext>()
                .UseSqlite(connection)
                .UseLowerCaseNamingConvention()
                .UseSnakeCaseNamingConvention()
                .Options;

            using (DataContext seedContext = new(options))
            {
                seedContext.Database.EnsureCreated();
                seedContext.GeneralConfigs.Add(new GeneralConfig
                {
                    Id = Guid.NewGuid(),
                    DryRun = false,
                    IgnoredDownloads = [],
                    Log = DefaultLoggingConfig(),
                });
                seedContext.SaveChanges();
            }

            using FailingSaveDataContext failingContext = new(options);
            GeneralConfigController controller = CreateController(failingContext);
            GeneralConfig existing = await failingContext.GeneralConfigs.AsNoTracking().FirstAsync();
            UpdateGeneralConfigRequest request = new()
            {
                DisplaySupportBanner = existing.DisplaySupportBanner,
                DryRun = existing.DryRun,
                HttpMaxRetries = existing.HttpMaxRetries,
                HttpTimeout = existing.HttpTimeout,
                HttpCertificateValidation = existing.HttpCertificateValidation,
                HttpSendUserAgent = existing.HttpSendUserAgent,
                StatusCheckEnabled = existing.StatusCheckEnabled,
                IgnoredDownloads = existing.IgnoredDownloads,
                ConnectivityCheckEnabled = existing.ConnectivityCheckEnabled,
                ConnectivityCheckUrls = existing.ConnectivityCheckUrls,
                StrikeInactivityWindowHours = existing.StrikeInactivityWindowHours,
                HistoryRetentionDays = existing.HistoryRetentionDays,
                Log = new UpdateLoggingConfigRequest
                {
                    Level = LogEventLevel.Debug,
                    RollingSizeMB = 1,
                    RetainedFileCount = existing.Log.RetainedFileCount,
                    TimeLimitHours = existing.Log.TimeLimitHours,
                    ArchiveEnabled = existing.Log.ArchiveEnabled,
                    ArchiveRetainedCount = existing.Log.ArchiveRetainedCount,
                    ArchiveTimeLimitHours = existing.Log.ArchiveTimeLimitHours,
                },
                Auth = new UpdateAuthConfigRequest(),
            };

            await Should.ThrowAsync<InvalidOperationException>(
                () => controller.UpdateGeneralConfig(request, _currentPasswordService!));
        }
        finally
        {
            connection.Dispose();
        }

        Serilog.Log.Logger.ShouldBeSameAs(loggerBefore);
        LoggingConfigManager.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Information);
    }

    [Fact]
    public async Task UpdateGeneralConfig_KeepsOneLogFileWithLinesBeforeAndAfterChange_Control()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests> containerLogger =
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests>>();
        string beforeMarker = $"before-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", beforeMarker);

        LoggingConfig updated = DefaultLoggingConfig();
        updated.RetainedFileCount = 3;
        await UpdateGeneralConfigAsync(updated);

        string afterMarker = $"after-{Guid.NewGuid():N}";
        string staticMarker = $"static-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", afterMarker);
        Serilog.Log.Logger.Information("{Marker}", staticMarker);

        string logsPath = ConfigurationPathProvider.GetLogPath();
        string[] logFiles = Directory.GetFiles(logsPath, "*.txt");
        logFiles.ShouldHaveSingleItem();
        string content = File.ReadAllText(logFiles[0]);
        content.ShouldContain(beforeMarker);
        content.ShouldContain(afterMarker);
        content.ShouldContain(staticMarker);
    }

    [Fact]
    public async Task UpdateGeneralConfig_RealtimeSinkAndLevelStillWorkAfterChange_Control()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests> containerLogger =
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests>>();

        LoggingConfig updated = DefaultLoggingConfig();
        updated.RollingSizeMB = 1;
        await UpdateGeneralConfigAsync(updated);

        LoggingConfigManager.LevelSwitch.MinimumLevel = LogEventLevel.Warning;
        string suppressedMarker = $"suppressed-{Guid.NewGuid():N}";
        string errorMarker = $"error-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", suppressedMarker);
        containerLogger.LogError("{Marker}", errorMarker);

        List<string> realtimeMessages = RealtimeLogSink.Instance.GetRecentLogs()
            .Select(entry => entry.Message)
            .ToList();
        realtimeMessages.ShouldContain(message => message.Contains(errorMarker));
        realtimeMessages.ShouldNotContain(message => message.Contains(suppressedMarker));
    }

    [Fact]
    public async Task CloseAndFlush_FlushesTheReconfiguredLoggerFile_Control()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests> containerLogger =
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests>>();

        LoggingConfig updated = DefaultLoggingConfig();
        updated.RetainedFileCount = 3;
        await UpdateGeneralConfigAsync(updated);

        string marker = $"close-marker-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", marker);

        SerilogLogger logger = Serilog.Log.Logger;
        Log.CloseAndFlush();
        _createdLoggers.Remove(logger);

        string logsPath = ConfigurationPathProvider.GetLogPath();
        string logFile = Directory.GetFiles(logsPath, "*.txt").ShouldHaveSingleItem();
        File.ReadAllText(logFile).ShouldContain(marker);
    }

    [Fact]
    public async Task UpdateGeneralConfig_InvalidLogFolderKeepsOldLogger_Control()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests> containerLogger =
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests>>();
        string beforeMarker = $"before-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", beforeMarker);

        string logsPath = ConfigurationPathProvider.GetLogPath();
        string logFile = Directory.GetFiles(logsPath, "*.txt").ShouldHaveSingleItem();

        string blockedPath = Path.Combine(_tempDir, "blocked-logs-path");
        File.WriteAllText(blockedPath, "not a directory");
        Environment.SetEnvironmentVariable(ConfigurationKeys.LogsPath, blockedPath);

        LoggingConfig updated = DefaultLoggingConfig();
        updated.RollingSizeMB = 1;
        await UpdateGeneralConfigAsync(updated);

        string afterMarker = $"after-{Guid.NewGuid():N}";
        containerLogger.LogInformation("{Marker}", afterMarker);

        string content = File.ReadAllText(logFile);
        content.ShouldContain(beforeMarker);
        content.ShouldContain(afterMarker);
        content.ShouldContain("Failed to reconfigure logger");
    }
    [Fact]
    public async Task UpdateGeneralConfig_LevelOnlyChangeSetsTheLevelAndKeepsTheOpenFile()
    {
        SeedDatabase(DefaultLoggingConfig());

        using ServiceProvider provider = StartContainerLogging();
        Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests> containerLogger =
            provider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<LoggingReconfigureTests>>();
        containerLogger.LogInformation("startup");

        string logsPath = ConfigurationPathProvider.GetLogPath();
        string originalFile = Directory.GetFiles(logsPath, "*.txt").ShouldHaveSingleItem();
        string renamedFile = Path.Combine(logsPath, "before-level-change.txt");
        File.Move(originalFile, renamedFile);

        LoggingConfig updated = DefaultLoggingConfig();
        updated.Level = LogEventLevel.Debug;
        await UpdateGeneralConfigAsync(updated);

        string marker = $"debug-{Guid.NewGuid():N}";
        containerLogger.LogDebug("{Marker}", marker);

        LoggingConfigManager.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Debug);
        File.ReadAllText(renamedFile).ShouldContain(marker);
        File.Exists(originalFile).ShouldBeFalse();
    }

    [Fact]
    public void ReconfigureLogging_ReplacesALoggerThatCannotReload()
    {
        using Serilog.Core.Logger plainLogger = new LoggerConfiguration().CreateLogger();
        Serilog.Log.Logger = plainLogger;

        LoggingConfig updated = DefaultLoggingConfig();
        updated.Level = LogEventLevel.Warning;
        LoggingDI.ReconfigureLogging(updated);
        TrackLogger(Serilog.Log.Logger);

        string marker = $"marker-{Guid.NewGuid():N}";
        Serilog.Log.Logger.Warning("{Marker}", marker);

        Serilog.Log.Logger.ShouldNotBeSameAs(plainLogger);
        LoggingConfigManager.LevelSwitch.MinimumLevel.ShouldBe(LogEventLevel.Warning);
        string logFile = Directory.GetFiles(ConfigurationPathProvider.GetLogPath(), "*.txt").ShouldHaveSingleItem();
        File.ReadAllText(logFile).ShouldContain(marker);
    }
}
