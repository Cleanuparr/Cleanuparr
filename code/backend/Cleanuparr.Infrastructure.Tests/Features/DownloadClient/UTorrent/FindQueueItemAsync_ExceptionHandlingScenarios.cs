using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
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
        UTorrentItem torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 9,
            DownloadSpeed = 1000
        };

        // The list keeps the torrent after it vanished from the client's file table.
        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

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
    public async Task FileRequestReturnsNull_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        UTorrentService sut = _fixture.CreateSut();
        SeedFoundTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns((List<UTorrentFile>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
        await _fixture.ClientWrapper.Received(1).GetTorrentFilesAsync(hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Control_FileRequestReturnsEmptyList_KeepsTorrentFoundWithoutRelist(bool isPrivate)
    {
        const string hash = "test-hash";
        UTorrentService sut = _fixture.CreateSut();
        SeedFoundTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<UTorrentFile>());

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<EvaluateLookup>();
        lookup.Result.Found.ShouldBeTrue();
        lookup.Result.IsPrivate.ShouldBe(isPrivate);
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
        await _fixture.ClientWrapper.Received(1).GetTorrentFilesAsync(hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Control_FileRequestThrows_KeepsTorrentFoundWithoutRelist(bool isPrivate)
    {
        const string hash = "test-hash";
        UTorrentService sut = _fixture.CreateSut();
        SeedFoundTorrent(hash, isPrivate);

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Throws(new InvalidOperationException("Failed to get files"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<EvaluateLookup>();
        lookup.Result.Found.ShouldBeTrue();
        lookup.Result.IsPrivate.ShouldBe(isPrivate);
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
        await _fixture.ClientWrapper.Received(1).GetTorrentFilesAsync(hash);
    }

    [Fact]
    public async Task TwoTorrentsGoneInOneRun_BothNotFound()
    {
        const string hashA = "hash-a";
        const string hashB = "hash-b";
        UTorrentService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem>
            {
                new UTorrentItem { Hash = hashA, Name = "Torrent A", Status = 9, DownloadSpeed = 1000 },
                new UTorrentItem { Hash = hashB, Name = "Torrent B", Status = 9, DownloadSpeed = 1000 }
            });

        foreach (string hash in new[] { hashA, hashB })
        {
            _fixture.ClientWrapper
                .GetTorrentPropertiesAsync(hash)
                .Returns(new UTorrentProperties { Hash = hash, Pex = -1, Trackers = "" });
            _fixture.ClientWrapper
                .GetTorrentFilesAsync(hash)
                .Returns((List<UTorrentFile>?)null);
        }

        QueueItemLookup lookupA = await sut.FindQueueItemAsync(hashA, Array.Empty<string>());
        QueueItemLookup lookupB = await sut.FindQueueItemAsync(hashB, Array.Empty<string>());

        AssertGone(lookupA, isPrivate: true);
        AssertGone(lookupB, isPrivate: true);
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
    }

    [Fact]
    public async Task Control_PropertiesReplyWithoutProps_ReturnsNotFoundWithoutFileRequest()
    {
        const string hash = "test-hash";
        UTorrentService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem>
            {
                new UTorrentItem { Hash = hash, Name = "Test Torrent", Status = 9, DownloadSpeed = 1000 }
            });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns((UTorrentProperties?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeFalse();
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(Arg.Any<string>());
    }
}
