using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class FindQueueItemAsync_BasicScenarios : UTorrentServiceTests
{
    public FindQueueItemAsync_BasicScenarios(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsEmptyResult()
    {
        const string hash = "nonexistent";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem>());

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task TorrentPropertiesNotFound_ReturnsEmptyResult()
    {
        const string hash = "deleted-hash";
        UTorrentService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { new UTorrentItem { Hash = hash, Name = "Deleted Torrent", Status = 9 } });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns((UTorrentProperties?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPrivate()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9, // Started + Checked = 1 + 8
            DownloadSpeed = 1000
        };

        var torrentProperties = new UTorrentProperties
        {
            Hash = hash,
            Pex = -1, // -1 means private torrent
            Trackers = ""
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(torrentProperties);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 1, Index = 0, Size = 1000, Downloaded = 500 }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
    }

    [Fact]
    public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPublic()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9, // Started + Checked = 1 + 8
            DownloadSpeed = 1000
        };

        var torrentProperties = new UTorrentProperties
        {
            Hash = hash,
            Pex = 1, // 1 means public torrent (PEX enabled)
            Trackers = ""
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(torrentProperties);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 1, Index = 0, Size = 1000, Downloaded = 500 }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
    }
}
