using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class IsErrored_Tests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AlwaysReturnsFalse_SinceRTorrentReportsNoErrorState(int state)
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test", State = state };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.IsErrored();

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void ErrorMessage_ReturnsNull()
    {
        // Arrange
        var torrent = new RTorrentTorrent { Hash = "HASH1", Name = "Test" };
        RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

        // Act
        var result = wrapper.ErrorMessage;

        // Assert
        result.ShouldBeNull();
    }
}
