using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class StopDownload_Tests : UTorrentServiceDCTests
{
    public StopDownload_Tests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CallsClientStop()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();
        const string hash = "TEST-HASH";
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .StopTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("test-hash")))
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .StopTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("test-hash")));
    }

    [Fact]
    public async Task NormalizesHashToLowercase()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();
        const string hash = "UPPERCASE-HASH";
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .StopTorrentsAsync(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .StopTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("uppercase-hash")));
    }

    [Fact]
    public async Task DoesNotDeleteTheTorrent()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("TEST-HASH");

        _fixture.ClientWrapper
            .StopTorrentsAsync(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.DidNotReceive()
            .RemoveTorrentsAsync(Arg.Any<List<string>>(), Arg.Any<bool>());
    }
}
