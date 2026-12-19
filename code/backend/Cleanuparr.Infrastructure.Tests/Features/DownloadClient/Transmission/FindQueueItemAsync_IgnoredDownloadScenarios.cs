using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class FindQueueItemAsync_IgnoredDownloadScenarios : TransmissionServiceTests
{
    public FindQueueItemAsync_IgnoredDownloadScenarios(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentIgnoredByHash_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Id = 1,
            HashString = hash,
            Name = "Test Torrent",
            Status = 4,
            IsPrivate = false,
            FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
        };

        var torrents = new TransmissionTorrents
        {
            Torrents = new[] { torrentInfo }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(torrents);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { hash });
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        _fixture.Logger.HasLogContainingAtLeastOnce(LogLevel.Information, "download is ignored").ShouldBeTrue();
    }

    [Fact]
    public async Task TorrentIgnoredByCategory_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        const string category = "test-category";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Id = 1,
            HashString = hash,
            Name = "Test Torrent",
            Status = 4,
            IsPrivate = false,
            DownloadDir = $"/downloads/{category}",
            FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
        };

        var torrents = new TransmissionTorrents
        {
            Torrents = new[] { torrentInfo }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(torrents);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { category });
        DownloadCheckResult result = lookup.Result;

        lookup.ShouldBeOfType<DecidedLookup>();
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

}
