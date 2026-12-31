using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

public class FindQueueItemAsync_Scenarios : SabnzbdServiceTests
{
    public FindQueueItemAsync_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task NotFoundInQueueOrHistory_ReturnsEmptyResult()
    {
        const string nzoId = "SABnzbd_nzo_missing";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns((SabnzbdQueueData?)null);
        _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns((SabnzbdHistoryData?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task MissingSlots_ReturnsNotFoundWithoutThrowing()
    {
        const string nzoId = "SABnzbd_nzo_no_slots";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData());
        _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData());

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task FoundInHistoryAsFailed_RemovesWithDownloadFailedReason_DeletesFromClient()
    {
        const string nzoId = "SABnzbd_nzo_failed";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns((SabnzbdQueueData?)null);
        _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
        {
            Slots =
            [
                new SabnzbdHistorySlot { NzoId = nzoId, Name = "Broken.Release", Status = "Failed", FailMessage = "not enough articles" }
            ]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.DownloadFailed);
        result.DeleteFromClient.ShouldBeTrue();
    }

    [Fact]
    public async Task CompletedInHistory_DoesNotRemove()
    {
        const string nzoId = "SABnzbd_nzo_completed";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns((SabnzbdQueueData?)null);
        _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
        {
            Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Good.Release", Status = "Completed", Storage = "/downloads/Good.Release" }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        lookup.ShouldBeOfType<DecidedLookup>();
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task IndividuallyPaused_NeverStrikes()
    {
        // A job paused on its own (not via a global pause) is still a deliberate action, not a stall.
        const string nzoId = "SABnzbd_nzo_paused";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            KbPerSec = 0,
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Paused.Release", Status = "Paused", Mb = 100, MbLeft = 50 }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        lookup.ShouldBeOfType<DecidedLookup>();
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper.DidNotReceive().GetHistoryAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task QueueGloballyPaused_ItemWithPartialProgress_NeverStrikes()
    {
        // A global pause leaves the slot's own status unchanged (still "Queued"), but a deliberate pause must never strike.
        const string nzoId = "SABnzbd_nzo_globally_paused_active";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            Paused = true,
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Paused.Release", Status = "Queued", Mb = 1715.94, MbLeft = 287.42 }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        lookup.ShouldBeOfType<DecidedLookup>();
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task StatusDownloadingWithZeroThroughput_DoesNotRemove()
    {
        // SABnzbd fails a job that stops progressing on its own; a queue item is never struck directly.
        const string nzoId = "SABnzbd_nzo_zero_throughput";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            KbPerSec = 0,
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Stuck.Release", Status = "Downloading", Mb = 1000, MbLeft = 400 }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        lookup.ShouldBeOfType<DecidedLookup>();
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task QueuedDownloadingWithSpeed_DoesNotRemove()
    {
        const string nzoId = "SABnzbd_nzo_downloading";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            KbPerSec = 500,
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Downloading.Release", Status = "Downloading", Mb = 1000, MbLeft = 400 }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, Array.Empty<string>());
        DownloadCheckResult result = lookup.Result;

        lookup.ShouldBeOfType<DecidedLookup>();
        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task IgnoredByHash_ReturnsFoundButNotRemoved()
    {
        const string nzoId = "SABnzbd_nzo_ignored";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Ignored.Release", Status = "Downloading", Mb = 100, MbLeft = 50 }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, [nzoId]);
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsIgnored.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        _fixture.Logger.HasLogContainingAtLeastOnce(LogLevel.Information, "download is ignored").ShouldBeTrue();
    }

    [Fact]
    public async Task IgnoredByCategory_ReturnsFoundButNotRemoved()
    {
        const string nzoId = "SABnzbd_nzo_ignored_category";
        const string category = "ignored-category";
        SabnzbdService sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Ignored.Release", Status = "Downloading", Category = category, Mb = 100, MbLeft = 50 }]
        });

        QueueItemLookup lookup = await sut.FindQueueItemAsync(nzoId, [category]);
        lookup.ShouldBeOfType<DecidedLookup>();
        DownloadCheckResult result = lookup.Result;

        result.Found.ShouldBeTrue();
        result.IsIgnored.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }
}
