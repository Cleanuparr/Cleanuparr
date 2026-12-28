using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class SeedingTime_Tests
{
    [Fact]
    public void ReturnsZero_WhenNotComplete()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            Complete = 0,
            TimestampFinished = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.SeedingTimeSeconds.ShouldBe(0);
    }

    [Fact]
    public void ReturnsZero_WhenNoFinishTimestamp()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            Complete = 1,
            TimestampFinished = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.SeedingTimeSeconds.ShouldBe(0);
    }

    [Fact]
    public void ReturnsZero_WhenFinishTimestampIsOutOfRange()
    {
        RTorrentTorrent torrent = new()
        {
            Hash = "HASH1",
            Name = "Test",
            Complete = 1,
            TimestampFinished = -1_000_000_000_000L
        };

        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        wrapper.SeedingTimeSeconds.ShouldBe(0);
    }

    [Fact]
    public void CalculatesSeedingTime_WhenComplete()
    {
        // Arrange
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        long finishedTime = timeProvider.GetUtcNow().AddHours(-2).ToUnixTimeSeconds();
        RTorrentTorrent torrent = new()
        {
            Hash = "HASH1",
            Name = "Test",
            Complete = 1,
            TimestampFinished = finishedTime
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, timeProvider, false);

        // Assert
        wrapper.SeedingTimeSeconds.ShouldBe(7200);
    }

    [Fact]
    public void CalculatesSeedingTime_WhenTheClockAdvances()
    {
        // Arrange
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        RTorrentTorrent torrent = new()
        {
            Hash = "HASH1",
            Name = "Test",
            Complete = 1,
            TimestampFinished = timeProvider.GetUtcNow().ToUnixTimeSeconds()
        };
        RTorrentItemWrapper wrapper = new(torrent, null, timeProvider, false);

        // Act
        timeProvider.Advance(TimeSpan.FromMinutes(30));

        // Assert
        wrapper.SeedingTimeSeconds.ShouldBe(1800);
    }
}
