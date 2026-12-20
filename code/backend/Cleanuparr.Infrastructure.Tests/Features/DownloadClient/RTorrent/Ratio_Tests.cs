using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class Ratio_Tests
{
    [Fact]
    public void ConvertsRatioFromRTorrentFormat()
    {
        // rTorrent returns ratio * 1000, so 1500 = 1.5 ratio
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Ratio = 1500 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Ratio.ShouldBe(1.5);
    }

    [Fact]
    public void HandlesZeroRatio()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Ratio = 0 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Ratio.ShouldBe(0);
    }

    [Fact]
    public void HandlesHighRatio()
    {
        // Arrange - 10.0 ratio = 10000 in rTorrent
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Ratio = 10000 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Ratio.ShouldBe(10.0);
    }
}
