using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class RTorrentItemWrapperTests
{
    [Fact]
    public void SeederCount_ReturnsNull()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.SeederCount;

        // Assert
        result.ShouldBeNull();
    }

    [Fact]
    public void TrackerHealth_ReturnsUnsupported()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.TrackerHealth;

        // Assert
        result.ShouldBe(TrackerHealth.Unsupported);
    }

    [Fact]
    public void AddedOn_ReturnsNull()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.AddedOn;

        // Assert
        result.ShouldBeNull();
    }
}
