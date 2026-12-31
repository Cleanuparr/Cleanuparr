using Cleanuparr.Infrastructure.Logging;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Shared.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Logging;

[Collection(LoggingStateCollection.Name)]
public sealed class LoggingRetentionTests : IDisposable
{
    private const string ContainerFlag = "DOTNET_RUNNING_IN_CONTAINER";

    private readonly string _logsPath;
    private readonly string? _previousLogsPath;
    private readonly string? _previousContainerFlag;
    private readonly LogEventLevel _previousLevel;

    public LoggingRetentionTests()
    {
        _previousLogsPath = Environment.GetEnvironmentVariable(ConfigurationKeys.LogsPath);
        _previousContainerFlag = Environment.GetEnvironmentVariable(ContainerFlag);
        _previousLevel = LoggingConfigManager.LevelSwitch.MinimumLevel;
        _logsPath = Path.Combine(Path.GetTempPath(), $"cleanuparr-log-retention-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_logsPath);
        // The app ignores the logs path override inside a container.
        Environment.SetEnvironmentVariable(ContainerFlag, null);
        Environment.SetEnvironmentVariable(ConfigurationKeys.LogsPath, _logsPath);
        LoggingConfigManager.LevelSwitch.MinimumLevel = LogEventLevel.Information;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ConfigurationKeys.LogsPath, _previousLogsPath);
        Environment.SetEnvironmentVariable(ContainerFlag, _previousContainerFlag);
        LoggingConfigManager.LevelSwitch.MinimumLevel = _previousLevel;
        if (Directory.Exists(_logsPath))
        {
            Directory.Delete(_logsPath, recursive: true);
        }
    }

    private static LoggingConfig CreateConfig(
        ushort retainedFileCount = 0,
        ushort timeLimitHours = 0,
        bool archiveEnabled = false,
        ushort archiveRetainedCount = 0,
        ushort archiveTimeLimitHours = 0) => new()
    {
        Level = LogEventLevel.Information,
        RollingSizeMB = 1,
        RetainedFileCount = retainedFileCount,
        TimeLimitHours = timeLimitHours,
        ArchiveEnabled = archiveEnabled,
        ArchiveRetainedCount = archiveRetainedCount,
        ArchiveTimeLimitHours = archiveTimeLimitHours,
    };

    private static void WritePastRoll(Logger logger)
    {
        TextWriter previousOutput = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            logger.Information(new string('a', 600_000));
            logger.Information(new string('b', 600_000));
            logger.Dispose();
        }
        finally
        {
            Console.SetOut(previousOutput);
        }
    }

    private string OldFile(string name, DateTime? lastWriteUtc = null)
    {
        string path = Path.Combine(_logsPath, name);
        File.WriteAllText(path, "old log");
        File.SetLastWriteTimeUtc(path, lastWriteUtc ?? new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        return path;
    }

    [Fact]
    public void Rolling_DeletesActiveFilesPastRetainedFileCount()
    {
        string oldest = OldFile("cleanuparr-20200101.txt");
        string newer = OldFile("cleanuparr-20200102.txt", new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        Logger logger = LoggingConfigManager.CreateLoggerConfiguration(CreateConfig(retainedFileCount: 1)).CreateLogger();
        WritePastRoll(logger);

        File.Exists(oldest).ShouldBeFalse();
        File.Exists(newer).ShouldBeFalse();
        Directory.GetFiles(_logsPath, "cleanuparr-*.txt").Length.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Rolling_DeletesActiveFilesPastTimeLimit()
    {
        string old = OldFile($"cleanuparr-{DateTime.Now.AddDays(-2):yyyyMMdd}.txt");
        string recent = OldFile($"cleanuparr-{DateTime.Now:yyyyMMdd}_005.txt");

        Logger logger = LoggingConfigManager.CreateLoggerConfiguration(CreateConfig(timeLimitHours: 24)).CreateLogger();
        WritePastRoll(logger);

        File.Exists(old).ShouldBeFalse();
        File.Exists(recent).ShouldBeTrue();
    }

    [Fact]
    public void Rolling_DeletesArchivesPastArchiveRetainedCount()
    {
        string oldestArchive = OldFile("cleanuparr-20200101.txt.gz", new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        string newerArchive = OldFile("cleanuparr-20200102.txt.gz", new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        string oldActive = OldFile("cleanuparr-20200103.txt", new DateTime(2020, 1, 3, 0, 0, 0, DateTimeKind.Utc));

        Logger logger = LoggingConfigManager.CreateLoggerConfiguration(CreateConfig(
            retainedFileCount: 1,
            archiveEnabled: true,
            archiveRetainedCount: 1)).CreateLogger();
        WritePastRoll(logger);

        File.Exists(oldestArchive).ShouldBeFalse();
        File.Exists(newerArchive).ShouldBeFalse();
        File.Exists(oldActive).ShouldBeFalse();
        Directory.GetFiles(_logsPath, "*.gz").Length.ShouldBeGreaterThan(0);
    }
}
