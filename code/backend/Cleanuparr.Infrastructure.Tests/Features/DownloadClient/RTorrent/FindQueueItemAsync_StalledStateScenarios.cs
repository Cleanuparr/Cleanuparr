using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class FindQueueItemAsync_StalledStateScenarios : RTorrentServiceTests
{
    public FindQueueItemAsync_StalledStateScenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task StalledDownload_NotInStalledState_IsNotStalled()
    {
        // Arrange
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();

        // State=1, Complete=0, DownRate > 0 = downloading with speed (not stalled)
        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 0,
            State = 1,
            IsActive = 1,
            Complete = 0,
            DownRate = 5000,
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
                new RTorrentFile { Index = 0, Path = "file.mkv", Priority = 1 }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        // Assert
        ((EvaluateLookup)lookup).Torrent.IsStalled().ShouldBeFalse();
    }

    [Fact]
    public async Task StalledDownload_DownloadingWithNoSpeed_IsStalled()
    {
        // Arrange
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();

        // State=1, Complete=0, DownRate=0 = stalled (downloading with no speed)
        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 0,
            State = 1,
            IsActive = 1,
            Complete = 0,
            DownRate = 0,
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
                new RTorrentFile { Index = 0, Path = "file.mkv", Priority = 1 }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        // Assert
        ((EvaluateLookup)lookup).Torrent.IsStalled().ShouldBeTrue();
    }

    [Fact]
    public async Task PausedDownload_WithNoSpeed_IsNotStalled()
    {
        // Arrange
        const string hash = "TEST-HASH";
        RTorrentService sut = _fixture.CreateSut();

        // d.pause leaves State=1 and clears IsActive
        RTorrentTorrent download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 0,
            State = 1,
            IsActive = 0,
            Complete = 0,
            DownRate = 0,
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
                new RTorrentFile { Index = 0, Path = "file.mkv", Priority = 1 }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        // Assert
        ((EvaluateLookup)lookup).Torrent.IsStalled().ShouldBeFalse();
    }
}
