using Cleanuparr.Domain.Entities;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class DeleteDownload_Tests : QBitServiceDCTests
{
    public DeleteDownload_Tests(QBitServiceFixture fixture) : base(fixture)
    {
        _fixture.SetupExistingTorrent("test-hash");
    }

    [Fact]
    public async Task CallsClientDelete()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "test-hash";
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .DeleteAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(hash)), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .DeleteAsync(Arg.Is<IEnumerable<string>>(h => h.Contains(hash)), true);
    }

    [Fact]
    public async Task DeletesWithData()
    {
        // Arrange
        var sut = _fixture.CreateSut();
        const string hash = "test-hash";
        var mockTorrent = Substitute.For<ITorrentItemWrapper>();
        mockTorrent.DownloadId.Returns(hash);

        _fixture.ClientWrapper
            .DeleteAsync(Arg.Any<IEnumerable<string>>(), Arg.Any<bool>())
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .DeleteAsync(Arg.Any<IEnumerable<string>>(), true);
    }
}
