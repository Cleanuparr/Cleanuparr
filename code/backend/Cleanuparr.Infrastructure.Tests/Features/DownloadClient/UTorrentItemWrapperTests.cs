using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class UTorrentItemWrapperTests
{
    [Fact]
    public void Constructor_WithNullTorrentItem_ThrowsArgumentNullException()
    {
        // Arrange
        var torrentProperties = new UTorrentProperties();

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => new UTorrentItemWrapper(null!, torrentProperties, TimeProvider.System));
    }

    [Fact]
    public void Constructor_WithNullTorrentProperties_ThrowsArgumentNullException()
    {
        // Arrange
        var torrentItem = new UTorrentItem();

        // Act & Assert
        Should.Throw<ArgumentNullException>(() => new UTorrentItemWrapper(torrentItem, null!, TimeProvider.System));
    }

    [Fact]
    public void Hash_ReturnsCorrectValue()
    {
        // Arrange
        var expectedHash = "test-hash-123";
        var torrentItem = new UTorrentItem { Hash = expectedHash };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.DownloadId;

        // Assert
        result.ShouldBe(expectedHash);
    }

    [Fact]
    public void Name_ReturnsCorrectValue()
    {
        // Arrange
        var expectedName = "Test Torrent";
        var torrentItem = new UTorrentItem { Name = expectedName };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.Name;

        // Assert
        result.ShouldBe(expectedName);
    }

    [Fact]
    public void IsPrivate_ReturnsCorrectValue()
    {
        // Arrange
        var torrentItem = new UTorrentItem();
        var torrentProperties = new UTorrentProperties { Pex = -1 }; // -1 means private torrent
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.IsPrivate;

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void Size_ReturnsCorrectValue()
    {
        // Arrange
        var expectedSize = 1024L * 1024 * 1024; // 1GB
        var torrentItem = new UTorrentItem { Size = expectedSize };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.Size;

        // Assert
        result.ShouldBe(expectedSize);
    }

    [Theory]
    [InlineData(0, 0.0)]      // 0 permille = 0%
    [InlineData(500, 50.0)]   // 500 permille = 50%
    [InlineData(750, 75.0)]   // 750 permille = 75%
    [InlineData(1000, 100.0)] // 1000 permille = 100%
    public void CompletionPercentage_ReturnsCorrectValue(int progress, double expectedPercentage)
    {
        // Arrange
        var torrentItem = new UTorrentItem { Progress = progress };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.CompletionPercentage;

        // Assert
        result.ShouldBe(expectedPercentage);
    }

    [Theory]
    [InlineData(1024L * 1024 * 100, 1024L * 1024 * 100)] // 100MB
    [InlineData(0L, 0L)]
    public void DownloadedBytes_ReturnsCorrectValue(long downloaded, long expected)
    {
        // Arrange
        var torrentItem = new UTorrentItem { Downloaded = downloaded };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.DownloadedBytes;

        // Assert
        result.ShouldBe(expected);
    }

    [Theory]
    [InlineData(2000, 2.0)] // 2000 permille = 2.0 ratio
    [InlineData(500, 0.5)]  // 500 permille = 0.5 ratio
    [InlineData(1000, 1.0)] // 1000 permille = 1.0 ratio
    [InlineData(0, 0.0)]    // No ratio
    public void Ratio_ReturnsCorrectValue(int ratioRaw, double expected)
    {
        // Arrange
        var torrentItem = new UTorrentItem { RatioRaw = ratioRaw };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.Ratio;

        // Assert
        result.ShouldBe(expected);
    }

    [Theory]
    [InlineData(3600, 3600L)] // 1 hour
    [InlineData(0, 0L)]
    [InlineData(-1, -1L)] // Unknown/infinite
    public void Eta_ReturnsCorrectValue(int eta, long expected)
    {
        // Arrange
        var torrentItem = new UTorrentItem { ETA = eta };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.Eta;

        // Assert
        result.ShouldBe(expected);
    }

    [Fact]
    public void SeedingTimeSeconds_WithCompletedDate_CountsFromTheInjectedClock()
    {
        // Arrange
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        long oneHourAgo = timeProvider.GetUtcNow().AddHours(-1).ToUnixTimeSeconds();
        UTorrentItem torrentItem = new() { DateCompleted = oneHourAgo };
        UTorrentProperties torrentProperties = new();
        UTorrentItemWrapper wrapper = new(torrentItem, torrentProperties, timeProvider);

        // Act
        long result = wrapper.SeedingTimeSeconds;

        // Assert
        result.ShouldBe(3600L);
    }

    [Fact]
    public void SeedingTimeSeconds_WhenTheClockAdvances_Grows()
    {
        // Arrange
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        UTorrentItem torrentItem = new() { DateCompleted = timeProvider.GetUtcNow().ToUnixTimeSeconds() };
        UTorrentItemWrapper wrapper = new(torrentItem, new UTorrentProperties(), timeProvider);

        // Act
        timeProvider.Advance(TimeSpan.FromMinutes(30));

        // Assert
        wrapper.SeedingTimeSeconds.ShouldBe(1800L);
    }

    [Fact]
    public void SeedingTimeSeconds_WhenCompletedInTheFuture_ReturnsZero()
    {
        // Arrange
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        UTorrentItem torrentItem = new() { DateCompleted = timeProvider.GetUtcNow().AddHours(1).ToUnixTimeSeconds() };
        UTorrentItemWrapper wrapper = new(torrentItem, new UTorrentProperties(), timeProvider);

        // Act / Assert
        wrapper.SeedingTimeSeconds.ShouldBe(0L);
    }

    [Fact]
    public void SeedingTimeSeconds_WithNoCompletedDate_ReturnsZero()
    {
        // Arrange - DateCompleted = 0 means not completed
        var torrentItem = new UTorrentItem { DateCompleted = 0 };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.SeedingTimeSeconds;

        // Assert
        result.ShouldBe(0L);
    }

    [Theory]
    [InlineData(UTorrentStatus.Error, true)]
    [InlineData(UTorrentStatus.Error | UTorrentStatus.Started, true)]
    [InlineData(UTorrentStatus.Started, false)]
    [InlineData(0, false)]
    public void IsErrored_ReturnsCorrectValue(int status, bool expected)
    {
        // Arrange
        var torrentItem = new UTorrentItem { Status = status };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.IsErrored();

        // Assert
        result.ShouldBe(expected);
    }

    // uTorrent keeps Started set on a paused torrent
    private const int PausedDownloadStatus =
        UTorrentStatus.Started | UTorrentStatus.Checked | UTorrentStatus.Paused | UTorrentStatus.Queued | UTorrentStatus.Loaded;

    private const int ActiveDownloadStatus =
        UTorrentStatus.Started | UTorrentStatus.Checked | UTorrentStatus.Queued | UTorrentStatus.Loaded;

    [Theory]
    [InlineData(ActiveDownloadStatus, true)]
    [InlineData(PausedDownloadStatus, false)]
    [InlineData(ActiveDownloadStatus | UTorrentStatus.Error, false)]
    [InlineData(ActiveDownloadStatus & ~UTorrentStatus.Started, false)]
    [InlineData(ActiveDownloadStatus & ~UTorrentStatus.Checked, false)]
    public void IsDownloading_ReturnsCorrectValue(int status, bool expected)
    {
        // Arrange
        UTorrentItem torrentItem = new UTorrentItem { Status = status };
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act & Assert
        wrapper.IsDownloading().ShouldBe(expected);
    }

    [Theory]
    [InlineData(ActiveDownloadStatus, 0, -1, 0L, true)]
    [InlineData(ActiveDownloadStatus, 0, 0, 0L, true)]
    [InlineData(ActiveDownloadStatus, 0, 3600, 0L, false)]
    [InlineData(ActiveDownloadStatus, 10, -1, 0L, false)]
    [InlineData(ActiveDownloadStatus, 0, -1, 1794079216L, false)]
    [InlineData(PausedDownloadStatus, 0, -1, 0L, false)]
    public void IsStalled_ReturnsCorrectValue(int status, int downloadSpeed, int eta, long dateCompleted, bool expected)
    {
        // Arrange
        UTorrentItem torrentItem = new UTorrentItem
        {
            Status = status,
            DownloadSpeed = downloadSpeed,
            ETA = eta,
            DateCompleted = dateCompleted,
        };
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act & Assert
        wrapper.IsStalled().ShouldBe(expected);
    }

    [Fact]
    public void PausedDownload_WithNoSpeedAndNoEta_IsStoppedAndNotStalled()
    {
        // Arrange
        UTorrentItem torrentItem = new UTorrentItem { Status = PausedDownloadStatus, DownloadSpeed = 0, ETA = -1 };
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act & Assert
        wrapper.IsStalled().ShouldBeFalse();
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public void ErrorMessage_ReturnsStatusMessage()
    {
        // Arrange
        var expectedMessage = "Disk write error";
        var torrentItem = new UTorrentItem { Status = UTorrentStatus.Error, StatusMessage = expectedMessage };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.ErrorMessage;

        // Assert
        result.ShouldBe(expectedMessage);
    }

    [Fact]
    public void IsIgnored_WithEmptyList_ReturnsFalse()
    {
        // Arrange
        var torrentItem = new UTorrentItem { Hash = "abc123", Name = "Test Torrent" };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);

        // Act
        var result = wrapper.IsIgnored(Array.Empty<string>());

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void IsIgnored_MatchingHash_ReturnsTrue()
    {
        // Arrange
        var torrentItem = new UTorrentItem { Hash = "abc123", Name = "Test Torrent" };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);
        var ignoredDownloads = new[] { "abc123" };

        // Act
        var result = wrapper.IsIgnored(ignoredDownloads);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_MatchingCategory_ReturnsTrue()
    {
        // Arrange
        var torrentItem = new UTorrentItem { Hash = "abc123", Name = "Test Torrent", Label = "test-category" };
        var torrentProperties = new UTorrentProperties();
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);
        var ignoredDownloads = new[] { "test-category" };

        // Act
        var result = wrapper.IsIgnored(ignoredDownloads);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_MatchingTracker_ReturnsTrue()
    {
        // Arrange
        var torrentItem = new UTorrentItem { Hash = "abc123", Name = "Test Torrent" };
        var torrentProperties = new UTorrentProperties
        {
            Trackers = "http://tracker.example.com/announce"
        };
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);
        var ignoredDownloads = new[] { "tracker.example.com" };

        // Act
        var result = wrapper.IsIgnored(ignoredDownloads);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_NotMatching_ReturnsFalse()
    {
        // Arrange
        var torrentItem = new UTorrentItem { Hash = "abc123", Name = "Test Torrent", Label = "some-category" };
        var torrentProperties = new UTorrentProperties
        {
            Trackers = "http://tracker.example.com/announce"
        };
        var wrapper = new UTorrentItemWrapper(torrentItem, torrentProperties, TimeProvider.System);
        var ignoredDownloads = new[] { "notmatching" };

        // Act
        var result = wrapper.IsIgnored(ignoredDownloads);

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void SeederCount_ReturnsSeedsInSwarm()
    {
        // Arrange
        var torrentItem = new UTorrentItem { SeedsInSwarm = 15 };
        var wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act
        var result = wrapper.SeederCount;

        // Assert
        result.ShouldBe(15);
    }

    [Fact]
    public void TrackerHealth_ReturnsUnsupported()
    {
        // Arrange
        var torrentItem = new UTorrentItem();
        var wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act
        var result = wrapper.TrackerHealth;

        // Assert
        result.ShouldBe(TrackerHealth.Unsupported);
    }

    [Fact]
    public void AddedOn_ReturnsCorrectValue()
    {
        // Arrange
        var torrentItem = new UTorrentItem { DateAdded = 1700000000 };
        var wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act
        var result = wrapper.AddedOn;

        // Assert
        result.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1700000000));
    }

    [Theory]
    [InlineData(1_700_000_000_000L)]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    public void AddedOn_WhenNotADateInSeconds_ReturnsNull(long dateAdded)
    {
        var torrentItem = new UTorrentItem { DateAdded = dateAdded };
        var wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        wrapper.AddedOn.ShouldBeNull();
    }

    [Theory]
    [InlineData(1_700_000_000_000L)]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    public void SeedingTimeSeconds_WhenCompletedDateIsNotADateInSeconds_ReturnsZero(long dateCompleted)
    {
        var torrentItem = new UTorrentItem { DateCompleted = dateCompleted };
        var wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        wrapper.SeedingTimeSeconds.ShouldBe(0);
    }

    [Fact]
    public void AddedOn_WhenZero_ReturnsNull()
    {
        // Arrange
        var torrentItem = new UTorrentItem { DateAdded = 0 };
        var wrapper = new UTorrentItemWrapper(torrentItem, new UTorrentProperties(), TimeProvider.System);

        // Act
        var result = wrapper.AddedOn;

        // Assert
        result.ShouldBeNull();
    }
}