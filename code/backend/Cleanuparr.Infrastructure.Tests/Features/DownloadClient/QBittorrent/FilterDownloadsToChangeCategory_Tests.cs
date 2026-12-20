using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class FilterDownloadsToChangeCategory_Tests : QBitServiceDCTests
{
    public FilterDownloadsToChangeCategory_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void ExcludesAlreadyTagged_WhenTagModeEnabled()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var unlinkedConfig = new UnlinkedConfig
        {
            Id = Guid.NewGuid(),
            UseTag = true,
            TargetCategory = "unlinked",
            Categories = ["movies"]
        };

        var torrentInfo1 = new TorrentInfo { Hash = "hash1", Category = "movies", Tags = new[] { "unlinked" } };
        var torrentInfo2 = new TorrentInfo { Hash = "hash2", Category = "movies", Tags = Array.Empty<string>() };

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(torrentInfo1, Array.Empty<TorrentTracker>(), false),
            new QBitItemWrapper(torrentInfo2, Array.Empty<TorrentTracker>(), false)
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, unlinkedConfig);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash2");
    }

    [Fact]
    public void IncludesAll_WhenCategoryModeEnabled()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var unlinkedConfig = new UnlinkedConfig
        {
            Id = Guid.NewGuid(),
            UseTag = false,
            TargetCategory = "unlinked",
            Categories = ["movies"]
        };

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "movies" }, Array.Empty<TorrentTracker>(), false),
            new QBitItemWrapper(new TorrentInfo { Hash = "hash2", Category = "movies" }, Array.Empty<TorrentTracker>(), false)
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, unlinkedConfig);

        // Assert
        result.ShouldNotBeNull();
        result.Count.ShouldBe(2);
    }

    [Fact]
    public void IsCaseInsensitive()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var unlinkedConfig = new UnlinkedConfig
        {
            Id = Guid.NewGuid(),
            UseTag = false,
            Categories = ["movies"]
        };

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "Movies" }, Array.Empty<TorrentTracker>(), false)
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, unlinkedConfig);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
    }

    [Fact]
    public void SkipsDownloadsWithEmptyHash()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var unlinkedConfig = new UnlinkedConfig
        {
            Id = Guid.NewGuid(),
            UseTag = false,
            Categories = ["movies"]
        };

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "", Category = "movies" }, Array.Empty<TorrentTracker>(), false),
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "movies" }, Array.Empty<TorrentTracker>(), false)
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, unlinkedConfig);

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public void ReturnsEmpty_WhenNoCategoriesMatch()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new QBitItemWrapper(new TorrentInfo { Hash = "hash1", Category = "tv" }, Array.Empty<TorrentTracker>(), false)
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, new UnlinkedConfig { Categories = ["movies"] });

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }
}
