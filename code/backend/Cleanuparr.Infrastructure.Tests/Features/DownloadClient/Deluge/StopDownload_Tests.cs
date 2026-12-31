using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class StopDownload_Tests : DelugeServiceDCTests
{
    public StopDownload_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CallsClientPause()
    {
        // Arrange
        DelugeService sut = _fixture.CreateSut();
        const string hash = "TEST-HASH";
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .PauseTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")))
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .PauseTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")));
    }

    [Fact]
    public async Task NormalizesHashToLowercase()
    {
        // Arrange
        DelugeService sut = _fixture.CreateSut();
        const string hash = "UPPERCASE-HASH";
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .PauseTorrents(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .PauseTorrents(Arg.Is<List<string>>(h => h.Contains("uppercase-hash")));
    }

    [Fact]
    public async Task DoesNotDeleteTheTorrent()
    {
        // Arrange
        DelugeService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .PauseTorrents(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.DidNotReceive()
            .DeleteTorrents(Arg.Any<List<string>>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task ThrowsDownloadNotFoundWhenTorrentIsMissing()
    {
        DelugeService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .PauseTorrents(Arg.Any<List<string>>())
            .ThrowsAsync(new DelugeClientException(
                "Failure: [Failure instance: Traceback (failure with no frames): <class 'deluge.error.WrappedException'>: [Errno 32] Broken pipe\nKeyError: 'test-hash'"));

        await Should.ThrowAsync<DownloadNotFoundException>(
            () => sut.StopDownload(mockTorrent));
    }

    [Fact]
    public async Task PropagatesOtherClientErrors()
    {
        DelugeService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .PauseTorrents(Arg.Any<List<string>>())
            .ThrowsAsync(new DelugeClientException("Not authenticated"));

        await Should.ThrowAsync<DelugeClientException>(
            () => sut.StopDownload(mockTorrent));
    }
}
