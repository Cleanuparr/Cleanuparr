using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class FindQueueItemAsync_BasicScenarios : DelugeServiceTests
{
    public FindQueueItemAsync_BasicScenarios(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsEmptyResult()
    {
        const string hash = "nonexistent";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns((DownloadStatus?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task GetTorrentFilesThrows_StillEvaluatesTheDownload()
    {
        // A failure here must not stop the check of the download, and it must
        // not report the download as absent from the client.
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new DelugeClientException("failed to deserialize"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<EvaluateLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentGoneBeforeFiles_WithNullReply_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = isPrivate,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns((DelugeContents?)null);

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
    public async Task TorrentGoneBeforeFiles_WithNotFoundError_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = isPrivate,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new DelugeClientException($"KeyError: '{hash}'"));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;
        result.Found.ShouldBeFalse();
        result.Item.ShouldBeNull();
        result.IsPrivate.ShouldBe(isPrivate);
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPrivate()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = true,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns(new DelugeContents
            {
                Contents = new Dictionary<string, DelugeFileOrDirectory>
                {
                    { "file1.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 1, Index = 0 } }
                }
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

        var downloadStatus = new DownloadStatus
        {
            Hash = hash,
            Name = "Test Torrent",
            State = DelugeState.Downloading,
            Private = false,
            DownloadSpeed = 1000,
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        };

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(downloadStatus);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns(new DelugeContents
            {
                Contents = new Dictionary<string, DelugeFileOrDirectory>
                {
                    { "file1.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 1, Index = 0 } }
                }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
    }
}
