using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class FilterDownloadsToChangeCategory_Tests : TransmissionServiceDCTests
{
    public FilterDownloadsToChangeCategory_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void FiltersCorrectly()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies" }),
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/tv" })
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, new UnlinkedConfig { Categories = ["movies"] });

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash1");
    }

    [Fact]
    public void IsCaseInsensitive()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/Movies" })
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, new UnlinkedConfig { Categories = ["movies"] });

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
            new TransmissionItemWrapper(new TorrentInfo { HashString = "", DownloadDir = "/downloads/movies" }),
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies" })
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, new UnlinkedConfig { Categories = ["movies"] });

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
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/tv" })
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads, new UnlinkedConfig { Categories = ["movies"] });

        // Assert
        result.ShouldNotBeNull();
        result.ShouldBeEmpty();
    }

    [Fact]
    public void ExcludesAlreadyLabeled_WhenUseTag()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies", Labels = ["unlinked"] }),
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/movies", Labels = [] })
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads,
            new UnlinkedConfig { Categories = ["movies"], TargetCategory = "unlinked", UseTag = true });

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash2");
    }

    [Fact]
    public void ExcludesAlreadyLabeled_WhenUseTag_CaseInsensitive()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var downloads = new List<Domain.Entities.ITorrentItemWrapper>
        {
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies", Labels = ["UNLINKED"] }),
            new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/movies", Labels = [] })
        };

        // Act
        var result = sut.FilterDownloadsToChangeCategory(downloads,
            new UnlinkedConfig { Categories = ["movies"], TargetCategory = "unlinked", UseTag = true });

        // Assert
        result.ShouldNotBeNull();
        result.ShouldHaveSingleItem();
        result[0].DownloadId.ShouldBe("hash2");
    }
}
