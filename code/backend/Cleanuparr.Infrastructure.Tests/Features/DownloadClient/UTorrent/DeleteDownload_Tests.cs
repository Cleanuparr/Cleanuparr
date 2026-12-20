using Cleanuparr.Domain.Entities;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class DeleteDownload_Tests : UTorrentServiceDCTests
{
    public DeleteDownload_Tests(UTorrentServiceFixture fixture) : base(fixture)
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
            .RemoveTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("test-hash")), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .RemoveTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("test-hash")), true);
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
            .RemoveTorrentsAsync(Arg.Any<List<string>>(), true)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .RemoveTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("uppercase-hash")), true);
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
            .RemoveTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("test-hash")), false)
            .Returns(Task.CompletedTask);

        // Act
        await sut.DeleteDownload(mockTorrent, false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .RemoveTorrentsAsync(Arg.Is<List<string>>(h => h.Contains("test-hash")), false);
    }
}
