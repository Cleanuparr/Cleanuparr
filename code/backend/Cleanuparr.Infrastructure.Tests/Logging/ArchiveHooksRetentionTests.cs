using Cleanuparr.Infrastructure.Logging;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Logging;

public sealed class ArchiveHooksRetentionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeTimeProvider _timeProvider = new(Now);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cleanuparr-archive-retention-{Guid.NewGuid():N}");

    public ArchiveHooksRetentionTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private string WriteLog(string name, DateTimeOffset lastWritten)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, "log line");
        File.SetLastWriteTimeUtc(path, lastWritten.UtcDateTime);

        return path;
    }

    [Fact]
    public void OnFileDeleting_DeletesAnArchiveOlderThanTheTimeLimitEvenBelowTheCountLimit()
    {
        string oldArchive = WriteLog("old.log.gz", Now.AddDays(-45));
        string recentArchive = WriteLog("recent.log.gz", Now.AddDays(-1));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 60, retainedFileTimeLimit: TimeSpan.FromDays(30), timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(oldArchive).ShouldBeFalse();
        File.Exists(recentArchive).ShouldBeTrue();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }

    [Fact]
    public void OnFileDeleting_WhenOverBothLimits_DeletesArchive_Control()
    {
        string oldArchive = WriteLog("old.log.gz", Now.AddDays(-45));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 1, retainedFileTimeLimit: TimeSpan.FromDays(30), timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(oldArchive).ShouldBeFalse();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }

    [Fact]
    public void OnFileDeleting_DeletesAnArchiveOverTheCountLimitWithinTheTimeLimit()
    {
        string oldArchive = WriteLog("old.log.gz", Now.AddDays(-2));
        string recentArchive = WriteLog("recent.log.gz", Now.AddDays(-1));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 2, retainedFileTimeLimit: TimeSpan.FromDays(30), timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(oldArchive).ShouldBeFalse();
        File.Exists(recentArchive).ShouldBeTrue();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }

    [Fact]
    public void OnFileDeleting_WithCountLimitOff_DeletesAnArchiveOlderThanTheTimeLimit_Control()
    {
        string oldArchive = WriteLog("old.log.gz", Now.AddDays(-45));
        string recentArchive = WriteLog("recent.log.gz", Now.AddDays(-1));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 0, retainedFileTimeLimit: TimeSpan.FromDays(30), timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(oldArchive).ShouldBeFalse();
        File.Exists(recentArchive).ShouldBeTrue();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }

    [Fact]
    public void OnFileDeleting_WithTimeLimitOff_DeletesAnArchiveOverTheCountLimit_Control()
    {
        string oldArchive = WriteLog("old.log.gz", Now.AddDays(-2));
        string recentArchive = WriteLog("recent.log.gz", Now.AddDays(-1));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 2, retainedFileTimeLimit: null, timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(oldArchive).ShouldBeFalse();
        File.Exists(recentArchive).ShouldBeTrue();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }

    [Fact]
    public void OnFileDeleting_KeepsArchivesWithinBothLimits_Control()
    {
        string olderArchive = WriteLog("older.log.gz", Now.AddDays(-2));
        string recentArchive = WriteLog("recent.log.gz", Now.AddDays(-1));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 5, retainedFileTimeLimit: TimeSpan.FromDays(30), timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(olderArchive).ShouldBeTrue();
        File.Exists(recentArchive).ShouldBeTrue();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }

    [Fact]
    public void OnFileDeleting_WithBothLimitsOff_DeletesNothing()
    {
        string oldArchive = WriteLog("old.log.gz", Now.AddDays(-45));
        string recentArchive = WriteLog("recent.log.gz", Now.AddDays(-1));
        string newLog = WriteLog("new.log", Now);
        ArchiveHooks hooks = new(retainedFileCountLimit: 0, retainedFileTimeLimit: null, timeProvider: _timeProvider);

        hooks.OnFileDeleting(newLog);

        File.Exists(oldArchive).ShouldBeTrue();
        File.Exists(recentArchive).ShouldBeTrue();
        File.Exists(newLog + ".gz").ShouldBeTrue();
    }
}
