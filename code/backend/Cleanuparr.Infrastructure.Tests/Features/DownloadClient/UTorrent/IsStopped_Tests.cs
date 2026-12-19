using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class IsStopped_Tests : UTorrentServiceDCTests
{
    public IsStopped_Tests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void ReturnsTrueWhenStartedBitIsClear()
    {
        // Arrange
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "hash1", Status = UTorrentStatus.Checked },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsTrueWhenPausedBitIsSet()
    {
        // Arrange
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(
            new UTorrentItem
            {
                Hash = "hash1",
                Status = UTorrentStatus.Started | UTorrentStatus.Checked | UTorrentStatus.Paused
            },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalseWhenStartedAndNotPaused()
    {
        // Arrange
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "hash1", Status = UTorrentStatus.Started | UTorrentStatus.Checked },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);

        // Act & Assert
        wrapper.IsStopped.ShouldBeFalse();
    }
}
