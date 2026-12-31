using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class DeleteDownload_Tests : DelugeServiceDCTests
{
    public DeleteDownload_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CallsClientDelete()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "TEST-HASH";
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .DeleteTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .DeleteTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")), true);
    }

    [Fact]
    public async Task NormalizesHashToLowercase()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "UPPERCASE-HASH";
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .DeleteTorrents(Arg.Any<List<string>>(), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .DeleteTorrents(Arg.Is<List<string>>(h => h.Contains("uppercase-hash")), true);
    }

    [Fact]
    public async Task CallsClientDeleteWithoutSourceFiles()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "TEST-HASH";
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .DeleteTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")), false)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .DeleteTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")), false);
    }

    [Fact]
    public async Task ThrowsDownloadNotFoundWhenTorrentIsNotInSession()
    {
        DelugeService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .DeleteTorrents(Arg.Any<List<string>>(), Arg.Any<bool>())
            .ThrowsAsync(new DelugeClientException(
                "Deluge did not remove 1 torrent(s) | test-hash: torrent_id test-hash not in session."));

        await Should.ThrowAsync<DownloadNotFoundException>(
            () => sut.DeleteDownload(mockTorrent, true));
    }

    [Fact]
    public async Task PropagatesOtherClientErrors()
    {
        DelugeService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .DeleteTorrents(Arg.Any<List<string>>(), Arg.Any<bool>())
            .ThrowsAsync(new DelugeClientException(
                "Deluge did not remove 1 torrent(s) | test-hash: [Errno 13] Permission denied"));

        await Should.ThrowAsync<DelugeClientException>(
            () => sut.DeleteDownload(mockTorrent, true));
    }
}
