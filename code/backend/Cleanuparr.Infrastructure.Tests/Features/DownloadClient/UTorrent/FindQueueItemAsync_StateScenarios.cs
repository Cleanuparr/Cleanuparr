using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class FindQueueItemAsync_StateScenarios : UTorrentServiceTests
{
    public FindQueueItemAsync_StateScenarios(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task NotDownloadingState_IsNotDownloading()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = 32, // Paused
            DownloadSpeed = 0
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
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 1, Index = 0, Size = 1000, Downloaded = 500 }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        ((EvaluateLookup)lookup).Torrent.IsDownloading().ShouldBeFalse();
    }

    [Fact]
    public async Task PausedDownload_WithNoSpeedAndNoEta_IsNotStalled()
    {
        const string hash = "test-hash";
        UTorrentService sut = _fixture.CreateSut();

        UTorrentItem torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = UTorrentStatus.Started | UTorrentStatus.Checked | UTorrentStatus.Paused | UTorrentStatus.Queued | UTorrentStatus.Loaded,
            DownloadSpeed = 0,
            ETA = -1
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(new UTorrentProperties { Hash = hash, Pex = 1, Trackers = "" });

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 1, Index = 0, Size = 1000, Downloaded = 500 }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        ((EvaluateLookup)lookup).Torrent.IsStalled().ShouldBeFalse();
    }

    [Fact]
    public async Task CompletedDownload_WithNoSpeedAndNoEta_IsNotStalled()
    {
        const string hash = "test-hash";
        UTorrentService sut = _fixture.CreateSut();

        UTorrentItem torrentItem = new UTorrentItem
        {
            Hash = hash,
            Name = "Test Torrent",
            Status = UTorrentStatus.Started | UTorrentStatus.Checked | UTorrentStatus.Queued | UTorrentStatus.Loaded,
            DownloadSpeed = 0,
            ETA = -1,
            DateCompleted = 1794079216
        };

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { torrentItem });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(new UTorrentProperties { Hash = hash, Pex = 1, Trackers = "" });

        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 1, Index = 0, Size = 1000, Downloaded = 1000 }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        ((EvaluateLookup)lookup).Torrent.IsStalled().ShouldBeFalse();
    }
}
