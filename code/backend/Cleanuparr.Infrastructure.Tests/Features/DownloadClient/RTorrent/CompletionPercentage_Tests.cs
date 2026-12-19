using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class CompletionPercentage_Tests
{
    [Fact]
    public void CalculatesCorrectPercentage()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            SizeBytes = 1000,
            CompletedBytes = 500
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.CompletionPercentage.ShouldBe(50.0);
    }

    [Fact]
    public void ReturnsZero_WhenSizeIsZero()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            SizeBytes = 0,
            CompletedBytes = 0
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.CompletionPercentage.ShouldBe(0.0);
    }

    [Fact]
    public void ReturnsHundred_WhenComplete()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            SizeBytes = 1000,
            CompletedBytes = 1000
        };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.CompletionPercentage.ShouldBe(100.0);
    }
}
