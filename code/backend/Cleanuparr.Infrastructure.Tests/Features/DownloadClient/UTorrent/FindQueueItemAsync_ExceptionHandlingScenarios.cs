using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class FindQueueItemAsync_ExceptionHandlingScenarios : UTorrentServiceTests
{
    public FindQueueItemAsync_ExceptionHandlingScenarios(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    private void SeedFoundTorrent(string hash, bool isPrivate)
    {
        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem }, new List<UTorrentItem>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(new UTorrentProperties
            {
                Hash = hash,
                Pex = isPrivate ? -1 : 1,
                Trackers = ""
            });
    }

    private static void AssertGone(QueueItemLookup lookup, bool isPrivate)
    {
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;
        result.Found.ShouldBeFalse();
        result.Item.ShouldBeNull();
        result.IsPrivate.ShouldBe(isPrivate);
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentGoneBeforeFiles_WhenFileRequestThrows_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();
        SeedFoundTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Throws(new InvalidOperationException("Failed to get files"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentGoneBeforeFiles_WhenFileRequestReturnsNull_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();
        SeedFoundTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns((List<UTorrentFile>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentGoneBeforeFiles_WhenFileRequestReturnsEmpty_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();
        SeedFoundTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<UTorrentFile>());

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task Control_GetTorrentFilesAsync_ThrowsOtherError_TorrentStillListed_ContinuesProcessing()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000
        };

        var torrentProperties = new UTorrentProperties
        {
            Hash = hash,
            Pex = 1,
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
            .Throws(new InvalidOperationException("Failed to get files"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task Control_GetTorrentFilesAsync_ThrowsOtherError_WhenRelistFails_ContinuesProcessing()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(
                _ => new List<UTorrentItem> { torrentItem },
                _ => throw new InvalidOperationException("list load failed"));

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(new UTorrentProperties { Hash = hash, Pex = 1, Trackers = "" });

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Throws(new InvalidOperationException("Failed to get files"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }
}
