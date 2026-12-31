using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class FindQueueItemAsync_FileErrorScenarios : RTorrentServiceTests
{
    private const string NotFoundFault = "XML-RPC fault: Could not find info-hash.";

    public FindQueueItemAsync_FileErrorScenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    private RTorrentTorrent SeedTorrent(string hash, bool isPrivate, bool withTrackers = true)
    {
        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = isPrivate ? 1 : 0,
            State = 1,
            Complete = 0
        };

        _fixture.ClientWrapper
            .GetTorrentAsync(hash)
            .Returns(download);

        if (withTrackers)
        {
            _fixture.ClientWrapper
                .GetTrackersAsync(hash)
                .Returns(new List<string>());
        }

        return download;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentGoneBeforeFiles_WithNullReply_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();
        SeedTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns((List<RTorrentFile>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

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
    public async Task TorrentGoneBeforeFiles_WithNotFoundFault_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();
        SeedTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .ThrowsAsync(new RTorrentClientException(NotFoundFault));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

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
    public async Task TorrentGoneBeforeTrackers_WithNullReply_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();
        RTorrentTorrent download = SeedTorrent(hash, isPrivate, withTrackers: false);

        _fixture.ClientWrapper
            .GetTrackersAsync(hash)
            .Returns((List<string>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, ["other-category"]);

        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;
        result.Found.ShouldBeFalse();
        result.Item.ShouldBeNull();
        result.IsPrivate.ShouldBe(isPrivate);
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(download.Hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentGoneBeforeTrackers_WithNotFoundFault_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();
        RTorrentTorrent download = SeedTorrent(hash, isPrivate, withTrackers: false);

        _fixture.ClientWrapper
            .GetTrackersAsync(hash)
            .ThrowsAsync(new RTorrentClientException(NotFoundFault));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, ["other-category"]);

        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;
        result.Found.ShouldBeFalse();
        result.Item.ShouldBeNull();
        result.IsPrivate.ShouldBe(isPrivate);
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(download.Hash);
    }

    [Fact]
    public async Task Control_GetTorrentFilesThrowsOtherError_KeepsTorrentAsFound()
    {
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();
        SeedTorrent(hash, isPrivate: false);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Throws(new RTorrentClientException("connection refused"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task Control_GetTrackersThrowsOtherError_StillThrows()
    {
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();
        SeedTorrent(hash, isPrivate: false, withTrackers: false);

        _fixture.ClientWrapper
            .GetTrackersAsync(hash)
            .ThrowsAsync(new RTorrentClientException("connection refused"));

        await Should.ThrowAsync<RTorrentClientException>(
            () => sut.FindQueueItemAsync(hash, ["other-category"]));
    }
}
