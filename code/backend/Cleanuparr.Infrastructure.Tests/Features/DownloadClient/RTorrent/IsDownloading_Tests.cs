using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class IsDownloading_Tests
{
    [Fact]
    public void ReturnsTrue_WhenStateIsStartedAndNotComplete()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 1,  // Started
            IsActive = 1,
            Complete = 0  // Not complete
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsDownloading().ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalse_WhenPaused()
    {
        // Arrange
        RTorrentTorrent torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 1,
            IsActive = 0,
            Complete = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsDownloading().ShouldBeFalse();
    }

    [Fact]
    public void ReturnsFalse_WhenStopped()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 0,  // Stopped
            Complete = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsDownloading().ShouldBeFalse();
    }

    [Fact]
    public void ReturnsFalse_WhenComplete()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            State = 1,  // Started
            IsActive = 1,
            Complete = 1  // Complete (seeding)
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsDownloading().ShouldBeFalse();
    }
}
