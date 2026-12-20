using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class FindQueueItemAsync_AllFilesSkippedScenarios : TransmissionServiceTests
{
    public FindQueueItemAsync_AllFilesSkippedScenarios(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task AllFilesUnwanted_DeletesFromClient()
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
            FileStats = new[]
            {
                new TransmissionTorrentFileStats { Wanted = false },
                new TransmissionTorrentFileStats { Wanted = false }
            }
        };

        var torrents = new TransmissionTorrents
        {
            Torrents = new[] { torrentInfo }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(torrents);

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

        var torrentInfo = new TorrentInfo
        {
            Id = 1,
            HashString = hash,
            Name = "Test Torrent",
            Status = 4,
            IsPrivate = false,
            RateDownload = 1000,
            FileStats = new[]
            {
                new TransmissionTorrentFileStats { Wanted = false },
                new TransmissionTorrentFileStats { Wanted = true }
            }
        };

        var torrents = new TransmissionTorrents
        {
            Torrents = new[] { torrentInfo }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(torrents);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<EvaluateLookup>();
        DownloadCheckResult result = lookup.Result;

        result.ShouldRemove.ShouldBeFalse();
    }
}
