using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class FindQueueItemAsync_AllFilesSkippedScenarios : DelugeServiceTests
{
    public FindQueueItemAsync_AllFilesSkippedScenarios(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task AllFilesUnwanted_DeletesFromClient()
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
                    { "file1.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 0, Index = 0 } },
                    { "file2.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 0, Index = 1 } }
                }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesSkipped);
        result.DeleteFromClient.ShouldBeTrue();
    }

    [Fact]
    public async Task SomeFilesWanted_DoesNotRemove()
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
                    { "file1.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 0, Index = 0 } },
                    { "file2.mkv", new DelugeFileOrDirectory { Type = "file", Priority = 1, Index = 1 } }
                }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<EvaluateLookup>();
        DownloadCheckResult result = lookup.Result;

        result.ShouldRemove.ShouldBeFalse();
    }
}
