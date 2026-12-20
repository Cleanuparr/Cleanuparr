using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class Tags_Tests
{
    [Fact]
    public void IsEmpty_WhenFloodTagsOff()
    {
        // Arrange
        RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "manual,sonarr" };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Assert
        wrapper.Tags.ShouldBeEmpty();
    }

    [Fact]
    public void IsDecoded_WhenFloodTagsOn()
    {
        // Arrange
        RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "TrackerName%20API,sonarr" };

        // Act
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, true);

        // Assert
        wrapper.Tags.ShouldBe(["TrackerName API", "sonarr"]);
        wrapper.Category.ShouldBe("TrackerName%20API,sonarr");
    }

    [Fact]
    public void IsIgnored_MatchesFloodTag_OnlyWhenFloodTagsOn()
    {
        // Arrange
        RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "example,sonarr" };
        RTorrentItemWrapper flood = new(torrent, null, TimeProvider.System, true);
        RTorrentItemWrapper plain = new(torrent, null, TimeProvider.System, false);
        List<string> ignored = ["SONARR"];

        // Act & Assert
        flood.IsIgnored(ignored).ShouldBeTrue();
        plain.IsIgnored(ignored).ShouldBeFalse();
    }

    [Fact]
    public void IsReparsed_WhenCategoryIsSet_AndFloodTagsOn()
    {
        // Arrange
        RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "sonarr" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, true);

        // Act
        wrapper.Category = "sonarr,cleanuparr-unlinked";

        // Assert
        wrapper.Tags.ShouldBe(["sonarr", "cleanuparr-unlinked"]);
    }

    [Fact]
    public void StaysEmpty_WhenCategoryIsSet_AndFloodTagsOff()
    {
        // Arrange
        RTorrentTorrent torrent = new() { Hash = "HASH1", Name = "Test", Label = "sonarr" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        wrapper.Category = "sonarr,cleanuparr-unlinked";

        // Assert
        wrapper.Tags.ShouldBeEmpty();
    }
}
