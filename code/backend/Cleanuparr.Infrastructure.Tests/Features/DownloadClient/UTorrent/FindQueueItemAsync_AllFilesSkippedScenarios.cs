using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class FindQueueItemAsync_AllFilesSkippedScenarios : UTorrentServiceTests
{
    public FindQueueItemAsync_AllFilesSkippedScenarios(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task AllFilesUnwanted_DeletesFromClient()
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
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 0, Index = 0, Size = 1000, Downloaded = 0 },
                new UTorrentFile { Name = "file2.mkv", Priority = 0, Index = 1, Size = 2000, Downloaded = 0 }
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
            .Returns(new List<UTorrentFile>
            {
                new UTorrentFile { Name = "file1.mkv", Priority = 0, Index = 0, Size = 1000, Downloaded = 0 },
                new UTorrentFile { Name = "file2.mkv", Priority = 1, Index = 1, Size = 2000, Downloaded = 1000 }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<EvaluateLookup>();
        DownloadCheckResult result = lookup.Result;

        result.ShouldRemove.ShouldBeFalse();
    }
}
