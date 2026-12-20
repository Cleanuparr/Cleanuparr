using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class IsStopped_Tests : RTorrentServiceDCTests
{
    public IsStopped_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void ReturnsTrueWhenStateIsStopped()
    {
        // Arrange
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 0 }, null, TimeProvider.System, false);

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalseWhenStateIsStarted()
    {
        // Arrange
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, IsActive = 1 }, null, TimeProvider.System, false);

        // Act & Assert
        wrapper.IsStopped.ShouldBeFalse();
    }

    [Fact]
    public void ReturnsTrueWhenStartedButNotActive()
    {
        // Arrange
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(
            new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, IsActive = 0 }, null, TimeProvider.System, false);

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }
}
