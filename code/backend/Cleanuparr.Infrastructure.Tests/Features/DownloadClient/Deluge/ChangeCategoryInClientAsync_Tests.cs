using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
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

    [Fact]
    public async Task ThrowsDownloadNotFoundWhenTorrentIsMissing()
    {
        DelugeService sut = _fixture.CreateSut();
        DelugeItemWrapper torrent = CreateTorrent();
        _fixture.ClientWrapper
            .SetTorrentLabel("hash1", "target")
            .ThrowsAsync(new DelugeClientException(
                "Failure: [Failure instance: Traceback (failure with no frames): <class 'deluge.error.WrappedException'>: Unknown Torrent\nException: Unknown Torrent\n\n]"));

        await Should.ThrowAsync<DownloadNotFoundException>(
            () => sut.ChangeCategoryInClientAsync(torrent, "target", false));
    }

    [Fact]
    public async Task PropagatesUnknownLabelError()
    {
        DelugeService sut = _fixture.CreateSut();
        DelugeItemWrapper torrent = CreateTorrent();
        _fixture.ClientWrapper
            .SetTorrentLabel("hash1", "target")
            .ThrowsAsync(new DelugeClientException(
                "Failure: [Failure instance: Traceback (failure with no frames): <class 'deluge.error.WrappedException'>: Unknown Label\nException: Unknown Label\n\n]"));

        await Should.ThrowAsync<DelugeClientException>(
            () => sut.ChangeCategoryInClientAsync(torrent, "target", false));
    }

    private static DelugeItemWrapper CreateTorrent() => new(new DownloadStatus
    {
        Hash = "hash1",
        Name = "Test",
        Label = "movies",
        Trackers = [],
        DownloadLocation = "/downloads"
    });
}
