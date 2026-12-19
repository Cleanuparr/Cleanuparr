using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class FindQueueItemAsync_BasicScenarios : RTorrentServiceTests
{
    public FindQueueItemAsync_BasicScenarios(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsEmptyResult()
    {
        // Arrange
        const string hash = "nonexistent";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentAsync(hash.ToUpperInvariant())
            .Returns((RTorrentTorrent?)null);

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task TorrentWithEmptyHash_ReturnsEmptyResult()
    {
        // Arrange
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentAsync(hash.ToUpperInvariant())
            .Returns(new RTorrentTorrent { Hash = "", Name = "Test" });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentIsIgnored_ReturnsEmptyResult_WithFound()
    {
        // Arrange
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();

        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 0,
            Label = "ignored-category",
            State = 1,
            Complete = 0
        };

        _fixture.ClientWrapper
            .GetTorrentAsync(hash)
            .Returns(download);

        _fixture.ClientWrapper
            .GetTrackersAsync(hash)
            .Returns(new List<string>());

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { "ignored-category" });
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPrivate()
    {
        // Arrange
        const string hash = "TEST-HASH";
        var sut = _fixture.CreateSut();

        var download = new RTorrentTorrent
        {
            Hash = hash,
            Name = "Test Torrent",
            IsPrivate = 1,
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
                new RTorrentFile { Index = 0, Path = "file.mkv", Priority = 1 }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
    }

    [Fact]
    public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPublic()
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
                new RTorrentFile { Index = 0, Path = "file.mkv", Priority = 1 }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
    }

    [Fact]
    public async Task NormalizesHashToUppercase()
    {
        // Arrange
        const string hash = "lowercase-hash";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentAsync("LOWERCASE-HASH")
            .Returns((RTorrentTorrent?)null);

        // Act
        await sut.FindQueueItemAsync(hash, Array.Empty<string>());

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .GetTorrentAsync("LOWERCASE-HASH");
    }
}
