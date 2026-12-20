using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class IsStalled_Tests
{
    [Fact]
    public void ReturnsTrue_WhenDownloadingWithNoSpeed()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 1,
            IsActive = 1,
            Complete = 0,
            DownRate = 0,
            SizeBytes = 1000,
            CompletedBytes = 500
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsStalled().ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalse_WhenPausedWithNoSpeed()
    {
        // Arrange
        RTorrentTorrent torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 1,
            IsActive = 0,
            Complete = 0,
            DownRate = 0,
            SizeBytes = 1000,
            CompletedBytes = 500
        };

        // Act
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsStalled().ShouldBeFalse();
    }

    [Fact]
    public void ReturnsFalse_WhenDownloadingWithSpeed()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 1,
            IsActive = 1,
            Complete = 0,
            DownRate = 100000,
            SizeBytes = 1000,
            CompletedBytes = 500
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsStalled().ShouldBeFalse();
    }

    [Fact]
    public void ReturnsFalse_WhenNotDownloading()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 0,  // Stopped
            Complete = 0,
            DownRate = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsStalled().ShouldBeFalse();
    }
}
