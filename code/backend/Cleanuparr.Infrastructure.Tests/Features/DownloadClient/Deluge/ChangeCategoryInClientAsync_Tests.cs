using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class ChangeCategoryInClientAsync_Tests : DelugeServiceTests
{
    public ChangeCategoryInClientAsync_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task UseTagFalse_ChangesLabel()
    {
        var sut = _fixture.CreateSut();
        var torrent = new DelugeItemWrapper(new DownloadStatus
        {
            Hash = "hash1",
            Name = "Test",
            Label = "movies",
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        });

        await sut.ChangeCategoryInClientAsync(torrent, "target", false);

        await _fixture.ClientWrapper.Received(1).SetTorrentLabel("hash1", "target");
    }

    [Fact]
    public async Task UseTagTrue_BehavesLikeUseTagFalse_BecauseDelugeHasNoTags()
    {
        var sut = _fixture.CreateSut();
        var torrent = new DelugeItemWrapper(new DownloadStatus
        {
            Hash = "hash1",
            Name = "Test",
            Label = "movies",
            Trackers = new List<Tracker>(),
            DownloadLocation = "/downloads"
        });

        await sut.ChangeCategoryInClientAsync(torrent, "target", true);

        await _fixture.ClientWrapper.Received(1).SetTorrentLabel("hash1", "target");
    }
}
