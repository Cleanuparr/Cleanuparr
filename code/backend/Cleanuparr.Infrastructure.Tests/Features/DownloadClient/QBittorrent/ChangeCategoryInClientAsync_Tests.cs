using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class ChangeCategoryInClientAsync_Tests : QBitServiceDCTests
{
    public ChangeCategoryInClientAsync_Tests(QBitServiceFixture fixture) : base(fixture)
    {
        _fixture.SetupExistingTorrent("hash1");
    }

    [Fact]
    public async Task CategoryMode_SetsCategory()
    {
        var sut = _fixture.CreateSut();
        var torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns("hash1");
        torrent.Name.Returns("Test");
        torrent.Category.Returns("movies");

        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-dead", useTag: false);

        await _fixture.ClientWrapper.Received(1)
            .SetTorrentCategoryAsync(Arg.Is<IEnumerable<string>>(h => h.Contains("hash1")), "cleanuparr-dead");
        await _fixture.ClientWrapper.DidNotReceive()
            .AddTorrentTagAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<string>());
    }

    [Fact]
    public async Task TagMode_AddsTag()
    {
        var sut = _fixture.CreateSut();
        var torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns("hash1");
        torrent.Name.Returns("Test");
        torrent.Category.Returns("movies");

        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-dead", useTag: true);

        await _fixture.ClientWrapper.Received(1)
            .AddTorrentTagAsync(Arg.Is<IEnumerable<string>>(h => h.Contains("hash1")), "cleanuparr-dead");
        await _fixture.ClientWrapper.DidNotReceive()
            .SetTorrentCategoryAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<string>());
    }

    [Fact]
    public async Task TagMode_AddsTagToWrapperTags()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();
        QBitItemWrapper torrent = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", Name = "Test", Category = "movies", Tags = ["existing"] },
            Array.Empty<TorrentTracker>(),
            false);

        // Act
        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-unlinked", useTag: true);

        // Assert
        torrent.Tags.ShouldBe(["existing", "cleanuparr-unlinked"]);
        torrent.Category.ShouldBe("movies");
    }

    [Fact]
    public async Task TagMode_TagAlreadyPresent_KeepsSingleTag()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();
        QBitItemWrapper torrent = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", Name = "Test", Category = "movies", Tags = ["CLEANUPARR-UNLINKED"] },
            Array.Empty<TorrentTracker>(),
            false);

        // Act
        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-unlinked", useTag: true);

        // Assert
        torrent.Tags.ShouldBe(["CLEANUPARR-UNLINKED"]);
    }

    [Fact]
    public async Task TagMode_WriteFails_KeepsWrapperTags()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();
        QBitItemWrapper torrent = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", Name = "Test", Category = "movies", Tags = ["existing"] },
            Array.Empty<TorrentTracker>(),
            false);

        _fixture.ClientWrapper
            .AddTorrentTagAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<string>())
            .ThrowsAsync(new HttpRequestException("write failed"));

        // Act & Assert
        await Should.ThrowAsync<HttpRequestException>(() => sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-unlinked", useTag: true));
        torrent.Tags.ShouldBe(["existing"]);
    }
}
