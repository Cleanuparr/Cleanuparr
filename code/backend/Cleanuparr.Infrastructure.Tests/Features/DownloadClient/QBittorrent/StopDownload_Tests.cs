using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class StopDownload_Tests : QBitServiceDCTests
{
    public StopDownload_Tests(QBitServiceFixture fixture) : base(fixture)
    {
        _fixture.SetupExistingTorrent("test-hash");
    }

    [Fact]
    public async Task CallsClientPause()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();
        const string hash = "test-hash";
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .PauseAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(hash)))
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .PauseAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(hash)));
    }

    [Fact]
    public async Task DoesNotDeleteTheTorrent()
    {
        // Arrange
        QBitService sut = _fixture.CreateSut();
        ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns("test-hash");

        _fixture.ClientWrapper
            .PauseAsync(Arg.Any<IEnumerable<string>>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(mockTorrent);

        // Assert
        await _fixture.ClientWrapper.DidNotReceive()
            .DeleteAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<bool>());
    }
}
