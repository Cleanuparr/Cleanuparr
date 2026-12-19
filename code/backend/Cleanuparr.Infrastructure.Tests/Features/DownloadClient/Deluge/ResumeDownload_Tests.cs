using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class ResumeDownload_Tests : DelugeServiceDCTests
{
    public ResumeDownload_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CallsClientResume()
    {
        // Arrange
        DelugeService sut = _fixture.CreateSut();
        const string hash = "TEST-HASH";
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .ResumeTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")))
            .Returns(Task.CompletedTask);

        // Act
        await sut.ResumeDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .ResumeTorrents(Arg.Is<List<string>>(h => h.Contains("test-hash")));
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
            .ResumeTorrents(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.ResumeDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .ResumeTorrents(Arg.Is<List<string>>(h => h.Contains("uppercase-hash")));
    }

    [Fact]
    public async Task DoesNotDeleteTheTorrent()
    {
        // Arrange
        DelugeService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .ResumeTorrents(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.ResumeDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.DidNotReceive()
            .DeleteTorrents(Arg.Any<List<string>>(), Arg.Any<bool>());
    }
}
