using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using NSubstitute;
using Transmission.API.RPC.Entity;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class DeleteDownload_Tests : TransmissionServiceDCTests
{
    public DeleteDownload_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task GetsIdFromHash_ThenDeletes()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "test-hash";
        var torrentInfo = new TorrentInfo { Id = 123, HashString = hash };
        var torrentWrapper = new TransmissionItemWrapper(torrentInfo);

        _fixture.ClientWrapper
            .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(123)), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(torrentWrapper, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(123)), true);
    }

    [Fact]
    public async Task HandlesNotFound()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "nonexistent-hash";
        var torrentInfo = new TorrentInfo { Id = 456, HashString = hash };
        var torrentWrapper = new TransmissionItemWrapper(torrentInfo);

        _fixture.ClientWrapper
            .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(456)), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(torrentWrapper, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(456)), true);
    }

    [Fact]
    public async Task DeletesWithData()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "test-hash";
        var torrentInfo = new TorrentInfo { Id = 123, HashString = hash };
        var torrentWrapper = new TransmissionItemWrapper(torrentInfo);

        _fixture.ClientWrapper
            .TorrentRemoveAsync(Arg.Any<long[]>(), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(torrentWrapper, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .TorrentRemoveAsync(Arg.Any<long[]>(), true);
    }
}
