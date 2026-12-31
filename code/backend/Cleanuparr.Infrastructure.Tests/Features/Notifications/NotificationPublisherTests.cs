using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.Notifications;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications;

public class NotificationPublisherTests
{
    private readonly ILogger<NotificationPublisher> _logger;
    private readonly IDryRunInterceptor _dryRunInterceptor;
    private readonly Channel<NotificationMessage> _notificationQueue;
    private readonly NotificationPublisher _publisher;

    public NotificationPublisherTests()
    {
        _logger = Substitute.For<ILogger<NotificationPublisher>>();
        _dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
        _notificationQueue = Channel.CreateUnbounded<NotificationMessage>();

        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ReturnsForAnyArgs(ci => ci.ArgAt<Func<Task>>(0).Invoke());

        _publisher = new NotificationPublisher(
            _logger,
            _dryRunInterceptor,
            _notificationQueue.Writer);
    }

    private void SetupContext(InstanceType instanceType = InstanceType.Sonarr, QueueBook? book = null)
    {
        var record = new QueueRecord
        {
            Id = 1,
            Title = "Test Show",
            DownloadId = "ABCD1234",
            Status = "Downloading",
            Protocol = "torrent",
            Book = book
        };

        ContextProvider.Set(nameof(QueueRecord), record);
        ContextProvider.Set(nameof(InstanceType), instanceType);
        ContextProvider.Set(ContextProvider.Keys.ArrInstanceUrl, new Uri("http://sonarr.local"));
        ContextProvider.Set(ContextProvider.Keys.Version, 1f);
    }

    private void SetupDownloadCleanerContext()
    {
        ContextProvider.Set(ContextProvider.Keys.ItemName, "Test Download");
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("http://downloadclient.local"));
        ContextProvider.Set(ContextProvider.Keys.Hash, "HASH123");
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_SetsAllDependencies()
    {
        // Assert
        _publisher.ShouldNotBeNull();
    }

    #endregion

    #region NotifyStrike Tests

    [Fact]
    public async Task NotifyStrike_WithStalledStrike_PublishesNotification()
    {
        // Arrange
        SetupContext();
        var rule = new StallRule { Name = "Test Rule" };
        ContextProvider.Set<QueueRule>(rule);

        // Act
        await _publisher.NotifyStrike(StrikeType.Stalled, 1);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.StalledStrike);
        m.Context.Data.ShouldContainKey("Strike type");
        m.Context.Data["Strike type"].ShouldBe("Stalled");
    }

    [Fact]
    public async Task NotifyStrike_WithFailedImportStrike_MapsToCorrectEventType()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifyStrike(StrikeType.FailedImport, 2);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.FailedImportStrike);
        m.Context.Data["Strike count"].ShouldBe("2");
    }

    [Theory]
    [InlineData(InstanceType.Readarr)]
    [InlineData(InstanceType.Chaptarr)]
    public async Task NotifyStrike_WithBookCover_SetsContextImage(InstanceType instanceType)
    {
        // Arrange
        QueueBook book = new()
        {
            Images = [new ReadarrImage { CoverType = "cover", Url = new Uri("http://cover") }]
        };
        SetupContext(instanceType, book);

        // Act
        await _publisher.NotifyStrike(StrikeType.FailedImport, 1);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Image.ShouldBe(new Uri("http://cover"));
    }

    [Theory]
    [InlineData(StrikeType.Stalled, NotificationEventType.StalledStrike)]
    [InlineData(StrikeType.DownloadingMetadata, NotificationEventType.StalledStrike)]
    [InlineData(StrikeType.Errored, NotificationEventType.ErroredStrike)]
    [InlineData(StrikeType.FailedImport, NotificationEventType.FailedImportStrike)]
    [InlineData(StrikeType.SlowSpeed, NotificationEventType.SlowSpeedStrike)]
    [InlineData(StrikeType.SlowTime, NotificationEventType.SlowTimeStrike)]
    public async Task NotifyStrike_MapsStrikeTypeToCorrectEventType(StrikeType strikeType, NotificationEventType expectedEventType)
    {
        // Arrange
        SetupContext();
        if (strikeType is StrikeType.Stalled or StrikeType.SlowSpeed or StrikeType.SlowTime)
        {
            var rule = new StallRule { Name = "Test Rule" };
            ContextProvider.Set<QueueRule>(rule);
        }

        // Act
        await _publisher.NotifyStrike(strikeType, 1);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(expectedEventType);
    }

    [Fact]
    public async Task NotifyStrike_WithDeadTorrent_SendsNoNotification_AndDoesNotThrow()
    {
        // Act & Assert
        await _publisher.NotifyStrike(StrikeType.DeadTorrent, 3);

        _notificationQueue.Reader.Count.ShouldBe(0);
    }

    [Fact]
    public async Task NotifyStrike_WithoutExternalUrl_UsesInternalUrlInNotification()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifyStrike(StrikeType.FailedImport, 1);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Data["Url"].ShouldBe("http://sonarr.local/");
    }

    #endregion

    #region NotifyQueueItemDeleted Tests

    [Fact]
    public async Task NotifyQueueItemDeleted_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifyQueueItemDeleted(true, DeleteReason.Stalled);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.QueueItemDeleted);
        m.Context.Data["Reason"].ShouldBe("Stalled");
        m.Context.Data["Removed from client?"].ShouldBe("True");
        m.Context.Severity.ShouldBe(EventSeverity.Important);
    }

    [Fact]
    public async Task NotifyQueueItemDeleted_WhenRemoveFromClientFalse_ReflectsInContext()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifyQueueItemDeleted(false, DeleteReason.AllFilesBlocked);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Data["Removed from client?"].ShouldBe("False");
        m.Context.Data["Reason"].ShouldBe("AllFilesBlocked");
    }

    #endregion

    #region NotifyDownloadCleaned Tests

    [Fact]
    public async Task NotifyDownloadCleaned_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyDownloadCleaned(2.5, TimeSpan.FromHours(48), "movies", CleanReason.MaxRatioReached);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.DownloadCleaned);
        m.Context.Description.ShouldBe("Test Download");
        m.Context.Data["Category"].ShouldBe("movies");
        m.Context.Data["Ratio"].ShouldBe("2.5");
        m.Context.Data["Seeding hours"].ShouldBe("48");
    }

    [Fact]
    public async Task NotifyDownloadCleaned_WithSeedingTime_RoundsToWholeHours()
    {
        // Arrange
        SetupDownloadCleanerContext();
        // Act
        await _publisher.NotifyDownloadCleaned(1.0, TimeSpan.FromHours(24.7), "tv", CleanReason.MaxSeedTimeReached);

        // Assert
        NotificationMessage captured = _notificationQueue.ShouldHaveSingle();
        captured.Context.Data["Seeding hours"].ShouldBe("25");
    }

    [Fact]
    public async Task NotifyDownloadCleaned_WithDownloadClientUrl_IncludesUrlInNotification()
    {
        // Arrange
        SetupDownloadCleanerContext();
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("https://qbit.external.com"));

        // Act
        await _publisher.NotifyDownloadCleaned(2.5, TimeSpan.FromHours(48), "movies", CleanReason.MaxRatioReached);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Data.ShouldContainKey("Url");
        m.Context.Data["Url"].ShouldBe("https://qbit.external.com/");
    }

    #endregion

    #region NotifyOrphanedFile Tests

    [Fact]
    public async Task NotifyOrphanedFileMoved_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("https://qbit.external.com"));

        // Act
        await _publisher.NotifyOrphanedFileMoved("/data/Movie", "/orphaned/Movie_1");

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.OrphanedFileMoved);
        m.Context.Title.ShouldBe("Moved orphaned entry");
        m.Context.Description.ShouldBe("Movie");
        m.Context.Data["Source"].ShouldBe("/data/Movie");
        m.Context.Data["Destination"].ShouldBe("/orphaned/Movie_1");
        m.Context.Data["Url"].ShouldBe("https://qbit.external.com/");
    }

    [Fact]
    public async Task NotifyOrphanedFilePurged_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("https://qbit.external.com"));

        // Act
        await _publisher.NotifyOrphanedFilePurged("/orphaned/Movie", 72);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.OrphanedFilePurged);
        m.Context.Title.ShouldBe("Purged orphaned entry");
        m.Context.Description.ShouldBe("Movie");
        m.Context.Data["Path"].ShouldBe("/orphaned/Movie");
        m.Context.Data["Purge after hours"].ShouldBe("72");
        m.Context.Data["Url"].ShouldBe("https://qbit.external.com/");
    }

    [Fact]
    public async Task NotifyOrphanedFileMoved_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("https://qbit.external.com"));

        // Act
        await _publisher.NotifyOrphanedFileMoved("/data/Movie", "/orphaned/Movie");

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify orphaned file moved").ShouldBeTrue();
    }

    [Fact]
    public async Task NotifyOrphanedFilePurged_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("https://qbit.external.com"));

        // Act
        await _publisher.NotifyOrphanedFilePurged("/orphaned/Movie", 72);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify orphaned file purged").ShouldBeTrue();
    }

    #endregion

    #region System Health Tests

    [Fact]
    public async Task NotifyArrUnreachable_PublishesWarningWithInstanceDetails()
    {
        // Arrange
        ArrHealthStatus status = new()
        {
            InstanceName = "Main Sonarr",
            InstanceType = InstanceType.Sonarr,
            LastChecked = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero),
            ErrorMessage = "Connection refused",
        };

        // Act
        await _publisher.NotifyArrUnreachable(status);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.ArrUnreachable);
        m.Context.Title.ShouldBe("Media manager unreachable");
        m.Context.Description.ShouldBe("Main Sonarr");
        m.Context.Severity.ShouldBe(EventSeverity.Warning);
        m.Context.Data["Instance"].ShouldBe("Main Sonarr");
        m.Context.Data["Instance type"].ShouldBe("Sonarr");
        m.Context.Data["Error"].ShouldBe("Connection refused");
        m.Context.Data["Last checked"].ShouldBe("2026-12-20 10:00:00Z");
    }

    [Fact]
    public async Task NotifyArrRecovered_ReusesTheUnreachableEventWithLowerSeverity()
    {
        // Arrange
        ArrHealthStatus status = new()
        {
            InstanceName = "Main Sonarr",
            InstanceType = InstanceType.Sonarr,
            IsHealthy = true,
        };

        // Act
        await _publisher.NotifyArrRecovered(status);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.ArrUnreachable);
        m.Context.Title.ShouldBe("Media manager recovered");
        m.Context.Severity.ShouldBe(EventSeverity.Information);
        m.Context.Data.ShouldNotContainKey("Error");
    }

    [Fact]
    public async Task NotifyDownloadClientUnreachable_PublishesWarningWithClientDetails()
    {
        // Arrange
        HealthStatus status = new()
        {
            ClientName = "Main qBit",
            ClientTypeName = DownloadClientTypeName.qBittorrent,
            LastChecked = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero),
            ErrorMessage = "Timed out",
        };

        // Act
        await _publisher.NotifyDownloadClientUnreachable(status);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.DownloadClientUnreachable);
        m.Context.Title.ShouldBe("Download client unreachable");
        m.Context.Description.ShouldBe("Main qBit");
        m.Context.Severity.ShouldBe(EventSeverity.Warning);
        m.Context.Data["Client"].ShouldBe("Main qBit");
        m.Context.Data["Client type"].ShouldBe("qBittorrent");
        m.Context.Data["Error"].ShouldBe("Timed out");
    }

    [Fact]
    public async Task NotifyDownloadClientRecovered_ReusesTheUnreachableEventWithLowerSeverity()
    {
        // Arrange
        HealthStatus status = new()
        {
            ClientName = "Main qBit",
            ClientTypeName = DownloadClientTypeName.qBittorrent,
            IsHealthy = true,
        };

        // Act
        await _publisher.NotifyDownloadClientRecovered(status);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.DownloadClientUnreachable);
        m.Context.Title.ShouldBe("Download client recovered");
        m.Context.Severity.ShouldBe(EventSeverity.Information);
        m.Context.Data.ShouldNotContainKey("Error");
    }

    [Fact]
    public async Task NotifyUpdateAvailable_PublishesVersionsAndReleaseUrl()
    {
        // Act
        await _publisher.NotifyUpdateAvailable("2.11.0", "2.12.0");

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.UpdateAvailable);
        m.Context.Title.ShouldBe("Update available");
        m.Context.Data["Current version"].ShouldBe("2.11.0");
        m.Context.Data["Latest version"].ShouldBe("2.12.0");
        m.Context.Data["Release"].ShouldBe("https://github.com/Cleanuparr/Cleanuparr/releases/tag/2.12.0");
    }

    [Fact]
    public async Task NotifyAppUpdated_PublishesBothVersions()
    {
        // Act
        await _publisher.NotifyAppUpdated("2.11.0", "2.12.0");

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.AppUpdated);
        m.Context.Title.ShouldBe("Cleanuparr updated");
        m.Context.Data["Previous version"].ShouldBe("2.11.0");
        m.Context.Data["Current version"].ShouldBe("2.12.0");
    }

    [Theory]
    [InlineData("arr unreachable")]
    [InlineData("arr recovered")]
    [InlineData("download client unreachable")]
    [InlineData("download client recovered")]
    [InlineData("update available")]
    [InlineData("app updated")]
    public async Task SystemNotifications_WhenTheQueueIsClosed_LogError(string failure)
    {
        // Arrange
        Channel<NotificationMessage> closedQueue = Channel.CreateUnbounded<NotificationMessage>();
        closedQueue.Writer.Complete();
        NotificationPublisher publisher = new(_logger, _dryRunInterceptor, closedQueue.Writer);

        // Act
        Task notify = failure switch
        {
            "arr unreachable" => publisher.NotifyArrUnreachable(new ArrHealthStatus()),
            "arr recovered" => publisher.NotifyArrRecovered(new ArrHealthStatus()),
            "download client unreachable" => publisher.NotifyDownloadClientUnreachable(new HealthStatus()),
            "download client recovered" => publisher.NotifyDownloadClientRecovered(new HealthStatus()),
            "update available" => publisher.NotifyUpdateAvailable("2.11.0", "2.12.0"),
            _ => publisher.NotifyAppUpdated("2.11.0", "2.12.0"),
        };
        await notify;

        // Assert
        _logger.HasLogContaining(LogLevel.Error, $"Failed to notify {failure}").ShouldBeTrue();
    }

    [Fact]
    public async Task SystemNotifications_BypassTheDryRunInterceptor()
    {
        // Act
        await _publisher.NotifyAppUpdated("2.11.0", "2.12.0");
        await _publisher.NotifyUpdateAvailable("2.12.0", "2.13.0");
        await _publisher.NotifyArrUnreachable(new ArrHealthStatus());
        await _publisher.NotifyDownloadClientUnreachable(new HealthStatus());

        // Assert
        _notificationQueue.Reader.Count.ShouldBe(4);
        await _dryRunInterceptor.DidNotReceiveWithAnyArgs().InterceptAsync(default!, default);
    }

    #endregion

    #region NotifyDownloadStopped Tests

    [Fact]
    public async Task NotifyDownloadStopped_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyDownloadStopped(2.5, TimeSpan.FromHours(48), "movies", CleanReason.MaxRatioReached);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.DownloadStopped);
        m.Context.Description.ShouldBe("Test Download is no longer seeding. It stays in the download client and its files stay on disk.");
        m.Context.Data["Category"].ShouldBe("movies");
        m.Context.Data["Ratio"].ShouldBe("2.5");
        m.Context.Data["Seeding hours"].ShouldBe("48");
    }

    [Fact]
    public async Task NotifyDownloadStopped_WithSeedingTime_RoundsToWholeHours()
    {
        // Arrange
        SetupDownloadCleanerContext();
        // Act
        await _publisher.NotifyDownloadStopped(1.0, TimeSpan.FromHours(24.7), "tv", CleanReason.MaxSeedTimeReached);

        // Assert
        NotificationMessage captured = _notificationQueue.ShouldHaveSingle();
        captured.Context.Data["Seeding hours"].ShouldBe("25"); // Rounds to 25
    }

    [Fact]
    public async Task NotifyDownloadStopped_WithDownloadClientUrl_IncludesUrlInNotification()
    {
        // Arrange
        SetupDownloadCleanerContext();
        ContextProvider.Set(ContextProvider.Keys.DownloadClientUrl, new Uri("https://qbit.external.com"));

        // Act
        await _publisher.NotifyDownloadStopped(2.5, TimeSpan.FromHours(48), "movies", CleanReason.MaxRatioReached);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Data.ShouldContainKey("Url");
        m.Context.Data["Url"].ShouldBe("https://qbit.external.com/");
    }

    #endregion

    #region NotifyCategoryChanged Tests

    [Fact]
    public async Task NotifyCategoryChanged_WhenNotTag_IncludesOldAndNewCategory()
    {
        // Arrange
        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyCategoryChanged("tv-sonarr", "seeding", false);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.CategoryChanged);
        m.Context.Title.ShouldBe("Category changed");
        m.Context.Data["Old category"].ShouldBe("tv-sonarr");
        m.Context.Data["New category"].ShouldBe("seeding");
    }

    [Fact]
    public async Task NotifyCategoryChanged_WhenIsTag_IncludesOnlyTag()
    {
        // Arrange
        SetupDownloadCleanerContext();
        // Act
        await _publisher.NotifyCategoryChanged("", "seeded", true);

        // Assert
        NotificationMessage captured = _notificationQueue.ShouldHaveSingle();
        captured.Context.Title.ShouldBe("Tag added");
        captured.Context.Data.ShouldContainKey("Tag");
        captured.Context.Data["Tag"].ShouldBe("seeded");
        captured.Context.Data.ShouldNotContainKey("Old category");
        captured.Context.Data.ShouldNotContainKey("New category");
    }

    [Fact]
    public async Task NotifyCategoryChanged_SetsSeverityToInformation()
    {
        // Arrange
        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyCategoryChanged("old", "new", false);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Severity.ShouldBe(EventSeverity.Information);
    }

    #endregion

    #region SendNotificationAsync Tests (through notify methods)

    [Fact]
    public async Task SendNotificationAsync_UsesDryRunInterceptor()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifyStrike(StrikeType.FailedImport, 1);

        // Assert
        await _dryRunInterceptor.Received(1).InterceptAsync(
            Arg.Any<Func<Task>>(),
            Arg.Any<string?>());
    }

    [Fact]
    public async Task SendNotificationAsync_WhenDryRun_DoesNotPublish()
    {
        // Arrange
        SetupContext();
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(Task.CompletedTask);

        // Act
        await _publisher.NotifyStrike(StrikeType.FailedImport, 1);

        // Assert
        _notificationQueue.Reader.Count.ShouldBe(0);
    }

    #endregion

    #region Error Handling Tests

    [Fact]
    public async Task NotifyStrike_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        // Setup dry run interceptor to throw when called
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Interceptor failed"));

        SetupContext();

        // Act
        await _publisher.NotifyStrike(StrikeType.FailedImport, 1);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "failed to notify strike").ShouldBeTrue();
    }

    [Fact]
    public async Task NotifyQueueItemDeleted_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        SetupContext();

        // Act
        await _publisher.NotifyQueueItemDeleted(true, DeleteReason.Stalled);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify queue item deleted").ShouldBeTrue();
    }

    [Fact]
    public async Task NotifyDownloadCleaned_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyDownloadCleaned(1.0, TimeSpan.FromHours(1), "test", CleanReason.MaxRatioReached);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify download cleaned").ShouldBeTrue();
    }

    [Fact]
    public async Task NotifyDownloadStopped_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyDownloadStopped(1.0, TimeSpan.FromHours(1), "test", CleanReason.MaxRatioReached);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify download stopped").ShouldBeTrue();
    }

    [Fact]
    public async Task NotifyCategoryChanged_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        SetupDownloadCleanerContext();

        // Act
        await _publisher.NotifyCategoryChanged("old", "new", false);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify category changed").ShouldBeTrue();
    }

    #endregion

    #region NotifySearchItemGrabbed Tests

    [Fact]
    public async Task NotifySearchItemGrabbed_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        var grabbedItems = new List<string> { "Movie.A.2024.1080p", "Movie.A.2024.720p" };

        // Act
        await _publisher.NotifySearchItemGrabbed("Movie A", grabbedItems, InstanceType.Radarr, "http://radarr.local:7878");

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.SearchItemGrabbed);
        m.Context.Title.ShouldBe("Download grabbed");
        m.Context.Description.ShouldBe("Movie A");
        m.Context.Severity.ShouldBe(EventSeverity.Information);
        m.Context.Data["Item"].ShouldBe("Movie A");
        m.Context.Data["Grabbed"].ShouldBe("Movie.A.2024.1080p, Movie.A.2024.720p");
        m.Context.Data["Instance type"].ShouldBe("Radarr");
        m.Context.Data["Url"].ShouldBe("http://radarr.local:7878");
    }

    [Fact]
    public async Task NotifySearchItemGrabbed_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        // Act
        await _publisher.NotifySearchItemGrabbed("Movie A", ["Movie.A.2024"], InstanceType.Radarr, "http://localhost:7878");

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify search item grabbed").ShouldBeTrue();
    }

    #endregion

    #region NotifySeekerCycleCompleted Tests

    [Fact]
    public async Task NotifySeekerCycleCompleted_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        SetupContext(InstanceType.Radarr);

        // Act
        await _publisher.NotifySeekerCycleCompleted("Radarr Main", TimeSpan.FromHours(5) + TimeSpan.FromMinutes(30), 120, 14, 6);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.SeekerCycleCompleted);
        m.Context.EventType.ShouldBe(NotificationEventType.SeekerCycleCompleted);
        m.Context.Severity.ShouldBe(EventSeverity.Information);
        m.Context.Data["Instance"].ShouldBe("Radarr Main");
        m.Context.Data["Instance type"].ShouldBe("Radarr");
        m.Context.Data["Url"].ShouldBe("http://sonarr.local/");
        m.Context.Data["Duration"].ShouldBe("5h 30m");
        m.Context.Data["Searched"].ShouldBe("120");
        m.Context.Data["Grabbed"].ShouldBe("14");
        m.Context.Data["Upgrades grabbed"].ShouldBe("6");
    }

    [Fact]
    public async Task NotifySeekerCycleCompleted_WithMultiDayDuration_FormatsDaysAndHours()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifySeekerCycleCompleted("Sonarr", TimeSpan.FromDays(3) + TimeSpan.FromHours(4) + TimeSpan.FromMinutes(20), 1, 1, 0);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Data["Duration"].ShouldBe("3d 4h");
    }

    [Fact]
    public async Task NotifySeekerCycleCompleted_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        SetupContext();
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        // Act
        await _publisher.NotifySeekerCycleCompleted("Sonarr", TimeSpan.FromHours(1), 1, 1, 0);

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify seeker cycle completed").ShouldBeTrue();
    }

    #endregion

    #region NotifyForceImported Tests

    [Fact]
    public async Task NotifyForceImported_PublishesNotificationWithCorrectContext()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifyForceImported();

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.ForceImported);
        m.Context.Title.ShouldBe("Imported a download the arr had blocked");
        m.Context.Description.ShouldBe("Test Show");
        m.Context.Severity.ShouldBe(EventSeverity.Important);
        m.Context.Data["Hash"].ShouldBe("abcd1234");
        m.Context.Data["Instance type"].ShouldBe("Sonarr");
        m.Context.Data["Url"].ShouldBe("http://sonarr.local/");
    }

    [Fact]
    public async Task NotifyForceImported_WhenExceptionOccurs_LogsError()
    {
        // Arrange
        SetupContext();
        _dryRunInterceptor.InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .ThrowsAsync(new Exception("Error"));

        // Act
        await _publisher.NotifyForceImported();

        // Assert
        _logger.HasLogContaining(LogLevel.Error, "Failed to notify force imported").ShouldBeTrue();
    }

    #endregion

    [Fact]
    public async Task NotifySearchTriggered_PublishesNotificationWithSearchTriggeredEventType()
    {
        // Arrange
        SetupContext();

        // Act
        await _publisher.NotifySearchTriggered("Test Show", SeekerSearchType.Proactive, SeekerSearchReason.Missing);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.EventType.ShouldBe(NotificationEventType.SearchTriggered);
    }

    #region LazyLibrarian

    // LazyLibrarian carries no QueueRecord, so the publisher reads the item from context.
    private void SetupLazyLibrarianContext()
    {
        ContextProvider.Set(nameof(InstanceType), InstanceType.LazyLibrarian);
        ContextProvider.Set(ContextProvider.Keys.ArrInstanceUrl, new Uri("http://lazylibrarian.local"));
        ContextProvider.Set(ContextProvider.Keys.Version, 1f);
        ContextProvider.Set(ContextProvider.Keys.ItemName, "Frankenstein");
        ContextProvider.Set(ContextProvider.Keys.Hash, "BOOKHASH1");
    }

    [Fact]
    public async Task NotifyQueueItemDeleted_WithoutAQueueRecord_StillNotifies()
    {
        // Arrange
        SetupLazyLibrarianContext();

        // Act
        await _publisher.NotifyQueueItemDeleted(true, DeleteReason.Stalled);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Description.ShouldBe("Frankenstein");
        m.Context.Data["Hash"].ShouldBe("bookhash1");
    }

    [Fact]
    public async Task NotifyStrike_WithoutAQueueRecord_StillNotifies()
    {
        // Arrange
        SetupLazyLibrarianContext();
        ContextProvider.Set<QueueRule>(new StallRule { Name = "Test Rule" });

        // Act
        await _publisher.NotifyStrike(StrikeType.Stalled, 1);

        // Assert
        NotificationMessage m = _notificationQueue.ShouldHaveSingle();
        m.Context.Description.ShouldBe("Frankenstein");
        m.Context.Data["Hash"].ShouldBe("bookhash1");
    }

    #endregion
}
