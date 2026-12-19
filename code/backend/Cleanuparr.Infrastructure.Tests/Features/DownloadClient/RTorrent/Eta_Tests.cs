using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class Eta_Tests
{
    [Fact]
    public void ReturnsZero_WhenNoDownloadSpeed()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            SizeBytes = 1000,
            CompletedBytes = 500,
            DownRate = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Eta.ShouldBe(0);
    }

    [Fact]
    public void CalculatesEta_WhenDownloading()
    {
        // Arrange - 500 bytes remaining at 100 bytes/sec = 5 seconds ETA
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            SizeBytes = 1000,
            CompletedBytes = 500,
            DownRate = 100
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Eta.ShouldBe(5);
    }

    [Fact]
    public void ReturnsZero_WhenComplete()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            SizeBytes = 1000,
            CompletedBytes = 1000,
            DownRate = 100
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Eta.ShouldBe(0);
    }
}
