using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class PropertyMapping_Tests
{
    [Fact]
    public void MapsHash()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "ABC123DEF456", Name = "Test" };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.DownloadId.ShouldBe("ABC123DEF456");
    }

    [Fact]
    public void MapsName()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test Torrent Name" };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Name.ShouldBe("Test Torrent Name");
    }

    [Fact]
    public void MapsIsPrivate_True()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", IsPrivate = 1 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsPrivate.ShouldBeTrue();
    }

    [Fact]
    public void MapsIsPrivate_False()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", IsPrivate = 0 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.IsPrivate.ShouldBeFalse();
    }

    [Fact]
    public void MapsSize()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", SizeBytes = 1024000 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Size.ShouldBe(1024000);
    }

    [Fact]
    public void MapsDownloadSpeed()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", DownRate = 500000 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.DownloadSpeed.ShouldBe(500000);
    }

    [Fact]
    public void MapsDownloadedBytes()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", CompletedBytes = 750000 };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.DownloadedBytes.ShouldBe(750000);
    }

    [Fact]
    public void MapsCategory()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Category.ShouldBe("movies");
    }

    [Fact]
    public void CategoryIsSettable()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        wrapper.Category = "tv";

        // Assert
        wrapper.Category.ShouldBe("tv");
    }
}
