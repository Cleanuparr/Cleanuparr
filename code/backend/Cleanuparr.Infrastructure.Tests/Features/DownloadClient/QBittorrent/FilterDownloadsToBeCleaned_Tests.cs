using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class FilterDownloadsToBeCleaned_Tests : QBitServiceDCTests
{
    public FilterDownloadsToBeCleaned_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void MatchesCategories()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "movies" }, Array.Empty<TorrentTracker>(), false),
            new QBitItemWrapper(new TorrentInfo { Hash = "hash2", Category = "tv" }, Array.Empty<TorrentTracker>(), false),
            new QBitItemWrapper(new TorrentInfo { Hash = "hash3", Category = "music" }, Array.Empty<TorrentTracker>(), false)
        };

        var categories = new List<ISeedingRule>
        {
            new QBitSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true },
            new QBitSeedingRule { Name = "tv", Categories = ["tv"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
        };

        // Act
        var result = sut.FilterDownloadsToBeCleaned(downloads, categories);

        // Assert
        result.ShouldNotBeNull();
        result.Count.ShouldBe(2);
        result.ShouldContain(x => x.Category == "movies");
        result.ShouldContain(x => x.Category == "tv");
    }

    [Fact]
    public void IsCaseInsensitive()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "Movies" }, Array.Empty<TorrentTracker>(), false)
        };

        var categories = new List<ISeedingRule>
        {
            new QBitSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
        };

        // Act
        var result = sut.FilterDownloadsToBeCleaned(downloads, categories);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
    }

    [Fact]
    public void SkipsDownloadsWithEmptyHash()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "", Category = "movies" }, Array.Empty<TorrentTracker>(), false),
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "movies" }, Array.Empty<TorrentTracker>(), false)
        };

        var categories = new List<ISeedingRule>
        {
            new QBitSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
        };

        // Act
        var result = sut.FilterDownloadsToBeCleaned(downloads, categories);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public void ReturnsEmptyList_WhenNoMatches()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "music" }, Array.Empty<TorrentTracker>(), false)
        };

        var categories = new List<ISeedingRule>
        {
            new QBitSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
        };

        // Act
        var result = sut.FilterDownloadsToBeCleaned(downloads, categories);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }
}
