using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class FindQueueItemAsync_FileErrorScenarios : RTorrentServiceTests
{
    public FindQueueItemAsync_FileErrorScenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task GetTorrentFilesThrows_ReturnsEmptyResult()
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
            .Throws(new Exception("XML-RPC error"));

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }
}
