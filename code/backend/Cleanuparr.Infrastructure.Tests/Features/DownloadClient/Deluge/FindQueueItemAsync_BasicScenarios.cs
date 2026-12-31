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
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    private static DownloadStatus Status(string hash, bool isPrivate = false) => new()
    {
        Hash = hash,
        Name = "Test Torrent",
        State = DelugeState.Downloading,
        Private = isPrivate,
        DownloadSpeed = 1000,
        Trackers = new List<Tracker>(),
        DownloadLocation = "/downloads"
    };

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
    public async Task TorrentFilesNullReply_WhenStatusStillPresent_EvaluatesDownload(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash, isPrivate));

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns((DelugeContents?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<EvaluateLookup>();
        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentFilesNullReply_WhenStatusGone_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash, isPrivate), (DownloadStatus?)null);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns((DelugeContents?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentFilesTimeout_WhenStatusGone_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash, isPrivate), (DownloadStatus?)null);

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TorrentFilesTimeout_WhenStatusIsEmptyObject_ReturnsNotFoundWithPrivateFlag(bool isPrivate)
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash, isPrivate), new DownloadStatus());

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        AssertGone(lookup, isPrivate);
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    [Fact]
    public async Task TorrentFilesTimeout_WhenStatusStillPresent_KeepsTorrentAsFound()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash));

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<EvaluateLookup>();
        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    [Fact]
    public async Task TorrentFilesTimeout_WhenStatusRequestFails_KeepsTorrentAsFound()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(_ => Status(hash), _ => throw new InvalidOperationException("status failed"));

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."));

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<EvaluateLookup>();
        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(2).GetTorrentStatus(hash);
    }

    [Fact]
    public async Task TorrentFilesCancelled_PropagatesCancellation()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash));

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns<DelugeContents?>(_ => throw new OperationCanceledException("job cancelled"));

        await Should.ThrowAsync<OperationCanceledException>(
            () => sut.FindQueueItemAsync(hash, Array.Empty<string>()));
        await _fixture.ClientWrapper.Received(1).GetTorrentStatus(hash);
    }

    [Fact]
    public async Task Control_EmptyFileList_HealthyTorrent_IsFoundWithOneStatusRequest()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentStatus(hash)
            .Returns(Status(hash));

        _fixture.ClientWrapper
            .GetTorrentFiles(hash)
            .Returns(new DelugeContents { Contents = [], Type = "dir" });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        lookup.ShouldBeOfType<EvaluateLookup>();
        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetTorrentStatus(hash);
        await _fixture.ClientWrapper.Received(1).GetTorrentFiles(hash);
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
