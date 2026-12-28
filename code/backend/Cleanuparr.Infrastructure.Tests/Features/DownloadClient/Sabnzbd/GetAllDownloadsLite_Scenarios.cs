using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Sabnzbd;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

public class GetAllDownloadsLite_Scenarios : SabnzbdServiceTests
{
    public GetAllDownloadsLite_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task NullQueue_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns((SabnzbdQueueData?)null);
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData { Slots = [] });

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetAllDownloadsLite());
    }

    [Fact]
    public async Task NullHistory_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData { Slots = [] });
        _fixture.ClientWrapper.GetHistoryAsync().Returns((SabnzbdHistoryData?)null);

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetAllDownloadsLite());
    }

    [Fact]
    public async Task QueueWithoutSlots_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData());
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData { Slots = [] });

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetAllDownloadsLite());
    }

    [Fact]
    public async Task HistoryWithoutSlots_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData { Slots = [] });
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData());

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetAllDownloadsLite());
    }

    [Fact]
    public async Task EmptyQueueAndHistorySlots_ReturnsEmpty()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData { Slots = [] });
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData { Slots = [] });

        (await sut.GetAllDownloadsLite()).ShouldBeEmpty();
    }

    [Fact]
    public async Task BlankNzoId_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData
        {
            Slots = [new SabnzbdQueueSlot { NzoId = "", Filename = "Blank.Release", Status = "Downloading" }]
        });
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData { Slots = [] });

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetAllDownloadsLite());
    }

    [Fact]
    public async Task HealthyResponse_ReturnsEveryRow()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData
        {
            Slots = [new SabnzbdQueueSlot { NzoId = "nzo1", Filename = "Queued.Release", Status = "Downloading" }]
        });
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData
        {
            Slots = [new SabnzbdHistorySlot { NzoId = "nzo2", Name = "Done.Release", Status = "Completed" }]
        });

        List<IDownloadItem> items = await sut.GetAllDownloadsLite();

        items.Count.ShouldBe(2);
        items.Select(x => x.DownloadId).ShouldBe(["nzo1", "nzo2"], ignoreOrder: true);
    }

    [Fact]
    public async Task HealthyResponse_ReadsQueueBeforeHistory()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetQueueAsync().Returns(new SabnzbdQueueData { Slots = [] });
        _fixture.ClientWrapper.GetHistoryAsync().Returns(new SabnzbdHistoryData { Slots = [] });

        await sut.GetAllDownloadsLite();

        Received.InOrder(() =>
        {
            _fixture.ClientWrapper.GetQueueAsync();
            _fixture.ClientWrapper.GetHistoryAsync();
        });
    }
}
