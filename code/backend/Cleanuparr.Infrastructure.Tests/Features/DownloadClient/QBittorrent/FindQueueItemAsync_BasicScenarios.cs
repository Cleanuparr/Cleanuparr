using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class FindQueueItemAsync_BasicScenarios : QBitServiceTests
{
    public FindQueueItemAsync_BasicScenarios(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsEmptyResult()
    {
        // Arrange
        const string hash = "nonexistent";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(Array.Empty<TorrentInfo>());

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
    public async Task TorrentIsIgnored_ReturnsEmptyResult_WithFound()
    {
        // Arrange
        const string hash = "test-hash";
        const string ignoredCategory = "ignored-category";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Hash = hash,
            Name = "Test Torrent",
            Category = ignoredCategory,
            State = TorrentState.Downloading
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

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { ignoredCategory });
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
                { "is_private", JToken.FromObject(true) }
            }
        };

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(properties);

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Priority = TorrentContentPriority.Normal }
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
                new TorrentContent { Index = 0, Priority = TorrentContentPriority.Normal }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentFound_UsesPrivateFlagFromList_WithoutRequestingProperties()
    {
        const string hash = "test-hash";
        QBitService sut = _fixture.CreateSut();

        TorrentInfo torrentInfo = new()
        {
            Hash = hash,
            Name = "Test Torrent",
            State = TorrentState.Downloading,
            AdditionalData = new Dictionary<string, JToken>
            {
                { "private", JToken.FromObject(true) }
            }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(new[]
            {
                new TorrentContent { Index = 0, Priority = TorrentContentPriority.Normal }
            });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task TorrentPropertiesNotFound_ReturnsEmptyResult()
    {
        // Arrange
        const string hash = "test-hash";
        var sut = _fixture.CreateSut();

        var torrentInfo = new TorrentInfo
        {
            Hash = hash,
            Name = "Test Torrent",
            State = TorrentState.Downloading
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns((TorrentProperties?)null); // Properties not found

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.IsPrivate.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        result.DeleteFromClient.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentListIsNull_ReturnsEmptyResult()
    {
        // Arrange
        const string hash = "test-hash";
        QBitService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Any<TorrentListQuery>())
            .Returns((IReadOnlyList<TorrentInfo>?)null);

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task TorrentDeleted_ReturnsEmptyResult_WithoutRequestingTrackers()
    {
        // Arrange
        const string hash = "test-hash";
        QBitService sut = _fixture.CreateSut();

        TorrentInfo torrentInfo = new()
        {
            Hash = hash,
            Name = "Deleted Torrent",
            State = TorrentState.Downloading,
            AdditionalData = new Dictionary<string, JToken>
            {
                { "private", JToken.FromObject(false) }
            }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns((IReadOnlyList<TorrentContent>?)null);

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(hash);
    }

    [Fact]
    public async Task TrackersNotFound_WithIgnoreList_ReturnsEmptyResult()
    {
        const string hash = "test-hash";
        QBitService sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns([new TorrentInfo { Hash = hash, Name = "Deleted Torrent", State = TorrentState.Downloading }]);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns((IReadOnlyList<TorrentTracker>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, ["other-category"]);

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeFalse();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(Arg.Any<string>());
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task TorrentWithOnlyPseudoTrackers_IsFound()
    {
        // Arrange
        const string hash = "test-hash";
        QBitService sut = _fixture.CreateSut();

        TorrentInfo torrentInfo = new()
        {
            Hash = hash,
            Name = "Trackerless Torrent",
            State = TorrentState.Downloading
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(new TorrentTracker[]
            {
                new() { Url = "** [DHT] **", TrackerStatus = TorrentTrackerStatus.Working }
            });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(new TorrentProperties
            {
                AdditionalData = new Dictionary<string, Newtonsoft.Json.Linq.JToken>
                {
                    { "is_private", Newtonsoft.Json.Linq.JToken.FromObject(false) }
                }
            });

        // Act
        QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, ["other-category"]);
        DownloadCheckResult result = lookup.Result;

        // Assert
        result.Found.ShouldBeTrue();
        ((ITorrentItemWrapper)result.Item!).TrackerDomains.ShouldBeEmpty();
    }
}
