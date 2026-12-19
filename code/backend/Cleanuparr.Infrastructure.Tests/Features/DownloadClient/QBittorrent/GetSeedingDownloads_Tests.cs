using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class GetSeedingDownloads_Tests : QBitServiceDCTests
{
    public GetSeedingDownloads_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task ReturnsCompletedTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrentList = new[]
        {
            new TorrentInfo { Hash = "hash1", Name = "Torrent 1", State = TorrentState.Uploading },
            new TorrentInfo { Hash = "hash2", Name = "Torrent 2", State = TorrentState.Uploading }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash2")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(Arg.Any<string>())
            .Returns(new TorrentProperties
            {
                AdditionalData = new Dictionary<string, Newtonsoft.Json.Linq.JToken>
                {
                    { "is_private", Newtonsoft.Json.Linq.JToken.FromObject(false) }
                }
            });

        // Act
        var result = await sut.GetSeedingDownloads();

        // Assert
        result.Count.ShouldBe(2);
        foreach (var item in result) { item.DownloadId.ShouldNotBeNull(); }
    }

    [Fact]
    public async Task SetsIsPrivateCorrectly_WhenPrivate()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrentList = new[]
        {
            new TorrentInfo { Hash = "hash1", Name = "Private Torrent", State = TorrentState.Uploading }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(new TorrentProperties
            {
                AdditionalData = new Dictionary<string, Newtonsoft.Json.Linq.JToken>
                {
                    { "is_private", Newtonsoft.Json.Linq.JToken.FromObject(true) }
                }
            });

        // Act
        var result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].IsPrivate.ShouldBeTrue();
    }

    [Fact]
    public async Task SetsIsPrivateCorrectly_WhenPublic()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrentList = new[]
        {
            new TorrentInfo { Hash = "hash1", Name = "Public Torrent", State = TorrentState.Uploading }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(new TorrentProperties
            {
                AdditionalData = new Dictionary<string, Newtonsoft.Json.Linq.JToken>
                {
                    { "is_private", Newtonsoft.Json.Linq.JToken.FromObject(false) }
                }
            });

        // Act
        var result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].IsPrivate.ShouldBeFalse();
    }

    [Fact]
    public async Task ReturnsEmptyList_WhenNoTorrents()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns((TorrentInfo[]?)null);

        // Act
        var result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task SkipsTorrentsWithEmptyHash()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var torrentList = new[]
        {
            new TorrentInfo { Hash = "", Name = "No Hash", State = TorrentState.Uploading },
            new TorrentInfo { Hash = "hash1", Name = "Valid Hash", State = TorrentState.Uploading }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(new TorrentProperties
            {
                AdditionalData = new Dictionary<string, Newtonsoft.Json.Linq.JToken>
                {
                    { "is_private", Newtonsoft.Json.Linq.JToken.FromObject(false) }
                }
            });

        // Act
        var result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public async Task SkipsTorrent_WhenTrackersAreNull()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();

        TorrentInfo[] torrentList =
        [
            new TorrentInfo { Hash = "hash1", Name = "Deleted Torrent", State = TorrentState.Uploading },
            new TorrentInfo { Hash = "hash2", Name = "Live Torrent", State = TorrentState.Uploading }
        ];

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns((IReadOnlyList<TorrentTracker>?)null);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash2")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(Arg.Any<string>())
            .Returns(PublicProperties());

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash2");
    }

    [Fact]
    public async Task SkipsTorrent_WhenPropertiesAreNull()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();

        TorrentInfo[] torrentList =
        [
            new TorrentInfo { Hash = "hash1", Name = "Deleted Torrent", State = TorrentState.Uploading }
        ];

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns((TorrentProperties?)null);

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepsTorrent_WhenOnlyPseudoTrackersArePresent()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();

        TorrentInfo[] torrentList =
        [
            new TorrentInfo { Hash = "hash1", Name = "Trackerless Torrent", State = TorrentState.Uploading }
        ];

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(new TorrentTracker[]
            {
                new() { Url = "** [DHT] **", TrackerStatus = TorrentTrackerStatus.Working },
                new() { Url = "** [PeX] **", TrackerStatus = TorrentTrackerStatus.Working },
                new() { Url = "** [LSD] **", TrackerStatus = TorrentTrackerStatus.Working }
            });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(PublicProperties());

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].TrackerDomains.ShouldBeEmpty();
        result[0].TrackerHealth.ShouldBe(TrackerHealth.Unsupported);
    }

    [Fact]
    public async Task KeepsTorrent_WhenATrackerUrlIsNull()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();

        TorrentInfo[] torrentList =
        [
            new TorrentInfo { Hash = "hash1", Name = "Torrent 1", State = TorrentState.Uploading }
        ];

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Filter == TorrentListFilter.Completed))
            .Returns(torrentList);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync("hash1")
            .Returns(new TorrentTracker[]
            {
                new() { Url = null!, TrackerStatus = TorrentTrackerStatus.Working },
                new() { Url = "http://tracker.example.com/announce", TrackerStatus = TorrentTrackerStatus.Working }
            });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync("hash1")
            .Returns(PublicProperties());

        // Act
        List<ITorrentItemWrapper> result = await sut.GetSeedingDownloads();

        // Assert
        result.ShouldHaveSingleItem();
        result[0].TrackerDomains.ShouldHaveSingleItem();
    }

    private static TorrentProperties PublicProperties() => new()
    {
        AdditionalData = new Dictionary<string, Newtonsoft.Json.Linq.JToken>
        {
            { "is_private", Newtonsoft.Json.Linq.JToken.FromObject(false) }
        }
    };
}
