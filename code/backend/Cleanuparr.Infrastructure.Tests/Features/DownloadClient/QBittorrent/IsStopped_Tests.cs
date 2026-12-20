using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class IsStopped_Tests : QBitServiceDCTests
{
    public IsStopped_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Theory]
    [InlineData(TorrentState.PausedUpload)]
    [InlineData(TorrentState.PausedDownload)]
    public void ReturnsTrueForPausedStates(TorrentState state)
    {
        // Arrange
        QBitItemWrapper wrapper = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", State = state }, Array.Empty<TorrentTracker>(), false);

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Theory]
    [InlineData(TorrentState.Uploading)]
    [InlineData(TorrentState.Downloading)]
    [InlineData(TorrentState.StalledUpload)]
    public void ReturnsFalseForRunningStates(TorrentState state)
    {
        // Arrange
        QBitItemWrapper wrapper = new QBitItemWrapper(
            new TorrentInfo { Hash = "hash1", State = state }, Array.Empty<TorrentTracker>(), false);

        // Act & Assert
        wrapper.IsStopped.ShouldBeFalse();
    }
}
