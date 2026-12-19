using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class FindQueueItemAsync_BasicScenarios : TransmissionServiceTests
{
    public FindQueueItemAsync_BasicScenarios(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsEmptyResult()
    {
        const string hash = "nonexistent";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns((TransmissionTorrents?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPrivate()
    {
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Id = 1,
            HashString = hash,
            Name = "Test Torrent",
            Status = 4,
            IsPrivate = true,
            FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
        };

        var torrents = new TransmissionTorrents
        {
            Torrents = new[] { torrentInfo }
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(torrents);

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

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
    }
}
