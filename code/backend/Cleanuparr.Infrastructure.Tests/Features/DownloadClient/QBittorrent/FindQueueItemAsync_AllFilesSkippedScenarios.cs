using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using NSubstitute;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class FindQueueItemAsync_AllFilesSkippedScenarios : QBitServiceTests
{
    public FindQueueItemAsync_AllFilesSkippedScenarios(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task AllFilesSkippedByQBit_WithNoDownload_DeletesFromClient()
    {
        // Arrange
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Hash = hash,
            Name = "Test Torrent",
            State = TorrentState.Downloading,
            CompletionOn = DateTime.UtcNow,
            Downloaded = 0 // No data downloaded
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        var properties = new TorrentProperties
        {
            AdditionalData = new Dictionary<string, JToken>
            {
                { "is_private", JToken.FromObject(false) }
            }
        };

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(properties);

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Priority = TorrentContentPriority.Skip },
                new TorrentContent { Index = 1, Priority = TorrentContentPriority.Skip }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesSkippedByQBit);
        result.DeleteFromClient.ShouldBeTrue();
    }

    [Fact]
    public async Task AllFilesSkippedByUser_DeletesFromClient()
    {
        // Arrange
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Hash = hash,
            Name = "Test Torrent",
            State = TorrentState.Downloading,
            Downloaded = 1000 // Some data downloaded
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        var properties = new TorrentProperties
        {
            AdditionalData = new Dictionary<string, JToken>
            {
                { "is_private", JToken.FromObject(false) }
            }
        };

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(properties);

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Priority = TorrentContentPriority.Skip },
                new TorrentContent { Index = 1, Priority = TorrentContentPriority.Skip }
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
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Hash = hash,
            Name = "Test Torrent",
            State = TorrentState.Downloading,
            DownloadSpeed = 1000
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        var properties = new TorrentProperties
        {
            AdditionalData = new Dictionary<string, JToken>
            {
                { "is_private", JToken.FromObject(false) }
            }
        };

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(properties);

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Priority = TorrentContentPriority.Skip },
                new TorrentContent { Index = 1, Priority = TorrentContentPriority.Normal } // At least one wanted
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<EvaluateLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.ShouldRemove.ShouldBeFalse();
    }
}
