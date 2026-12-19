using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class FindQueueItemAsync_AllFilesSkippedScenarios : RTorrentServiceTests
{
    public FindQueueItemAsync_AllFilesSkippedScenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task AllFilesSkipped_DeletesFromClient()
    {
        // Arrange
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();

        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 0,
            State = 1,
            Complete = 0
        };

        _fixture.ClientWrapper
            .GetTorrentAsync(hash)
            .Returns(download);

        _fixture.ClientWrapper
            .GetTrackersAsync(hash)
            .Returns(new List<string>());

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<RTorrentFile>
            {
                new RTorrentFile { Index = 0, Path = "file1.mkv", Priority = 0 },
                new RTorrentFile { Index = 1, Path = "file2.mkv", Priority = 0 }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesSkipped);
        result.DeleteFromClient.ShouldBeTrue();
    }

    [Fact]
    public async Task SomeFilesWanted_DoesNotRemove()
    {
        // Arrange
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();

        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 0,
            State = 1,
            Complete = 0,
            DownRate = 1000,
            SizeBytes = 1000,
            CompletedBytes = 500
        };

        _fixture.ClientWrapper
            .GetTorrentAsync(hash)
            .Returns(download);

        _fixture.ClientWrapper
            .GetTrackersAsync(hash)
            .Returns(new List<string>());

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<RTorrentFile>
            {
                new RTorrentFile { Index = 0, Path = "file1.mkv", Priority = 0 },
                new RTorrentFile { Index = 1, Path = "file2.mkv", Priority = 1 } // At least one wanted
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<EvaluateLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.ShouldRemove.ShouldBeFalse();
    }
}
