using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class ChangeCategoryInClientAsync_Tests : UTorrentServiceDCTests
{
    public ChangeCategoryInClientAsync_Tests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task UseTagFalse_ChangesLabel()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "hash1", Name = "Test", Label = "movies" },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .SetTorrentLabelAsync("hash1", "target");
    }

    [Fact]
    public async Task UseTagTrue_BehavesLikeUseTagFalse_BecauseUTorrentDoesNotSupportTags()
    {
        // Arrange
        UTorrentService sut = _fixture.CreateSut();
        UTorrentItemWrapper wrapper = new UTorrentItemWrapper(
            new UTorrentItem { Hash = "hash1", Name = "Test", Label = "movies" },
            new UTorrentProperties { Hash = "hash1", Pex = 1, Trackers = "" }, TimeProvider.System);

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .SetTorrentLabelAsync("hash1", "target");
    }
}
