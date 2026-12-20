using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class IsIgnored_Tests
{
    [Fact]
    public void ReturnsFalse_WhenEmptyIgnoreList()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsIgnored(new List<string>());

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void ReturnsTrue_WhenHashMatches()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "ABC123", Name = "Test", Label = "movies" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsIgnored(new List<string> { "ABC123" });

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrue_WhenHashMatchesCaseInsensitive()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "ABC123", Name = "Test", Label = "movies" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsIgnored(new List<string> { "abc123" });

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrue_WhenCategoryMatches()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsIgnored(new List<string> { "movies" });

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrue_WhenTrackerDomainMatches()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            Label = "movies",
            Trackers = new List<string> { "https://tracker.example.com/announce" }
        };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsIgnored(new List<string> { "example.com" });

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalse_WhenNoMatch()
    {
        // Arrange
        var torrent = new RTorrentTorrent
        {
            Hash = "HASH1",
            Name = "Test",
            Label = "movies",
            Trackers = new List<string> { "https://tracker.example.com/announce" }
        };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsIgnored(new List<string> { "other.com", "tv", "HASH2" });

        // Assert
        result.ShouldBeFalse();
    }
}
