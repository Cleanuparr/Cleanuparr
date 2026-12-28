using Cleanuparr.Domain.Entities.UTorrent.Response;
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

    [Fact]
    public async Task GetTorrentFilesAsync_ThrowsException_ContinuesProcessing()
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
}
