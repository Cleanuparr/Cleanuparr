using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using NSubstitute;
using Transmission.API.RPC.Entity;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class StopDownload_Tests : TransmissionServiceDCTests
{
    public StopDownload_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task StopsById()
    {
        // Arrange
        TransmissionService sut = _fixture.CreateSut();
        TorrentInfo torrentInfo = new TorrentInfo { Id = 123, HashString = "test-hash" };
        TransmissionItemWrapper torrentWrapper = new TransmissionItemWrapper(torrentInfo);

        _fixture.ClientWrapper
            .TorrentStopAsync(Arg.Is<long[]>(ids => ids.Contains(123)))
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(torrentWrapper);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .TorrentStopAsync(Arg.Is<long[]>(ids => ids.Contains(123)));
    }

    [Fact]
    public async Task DoesNotDeleteTheTorrent()
    {
        // Arrange
        TransmissionService sut = _fixture.CreateSut();
        TorrentInfo torrentInfo = new TorrentInfo { Id = 123, HashString = "test-hash" };
        TransmissionItemWrapper torrentWrapper = new TransmissionItemWrapper(torrentInfo);

        _fixture.ClientWrapper
            .TorrentStopAsync(Arg.Any<long[]>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.StopDownload(torrentWrapper);

        // Assert
        await _fixture.ClientWrapper.DidNotReceive()
            .TorrentRemoveAsync(Arg.Any<long[]>(), Arg.Any<bool>());
    }
}
