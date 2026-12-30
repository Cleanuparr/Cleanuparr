using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class AmuleServiceListReuseTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly string HashA = new('a', 32);
    private static readonly string HashB = new('b', 32);
    private static readonly string Missing = new('c', 32);

    private readonly AmuleServiceFixture _fixture = new();

    public AmuleServiceListReuseTests()
    {
        _fixture.ResetMocks();
    }

    public void Dispose()
    {
        _fixture.Dispose();
    }

    private void StubDownloads(params AmuleDownload[] downloads)
    {
        _fixture.ClientWrapper.GetDownloadsAsync().Returns(downloads.ToList());
    }

    private void StubCategories()
    {
        _fixture.ClientWrapper.GetCategoriesAsync()
            .Returns([AmuleTestData.Category(0, "Default", "/downloads/incoming")]);
    }

    private void StubFinishedShared()
    {
        _fixture.ClientWrapper.GetSharedAsync().Returns([AmuleTestData.SharedFile(HashA)]);
        _fixture.ClientWrapper.GetSharedFileAsync(HashA).Returns(AmuleTestData.SharedDetail(HashA));
    }

    [Fact]
    public async Task QueueCheck_RepeatedLookups_LoadDownloadListOnce()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA), AmuleTestData.Download(hash: HashB));
        StubCategories();

        QueueItemLookup first = await sut.FindQueueItemAsync(HashA, []);
        QueueItemLookup second = await sut.FindQueueItemAsync(HashB, []);
        QueueItemLookup third = await sut.FindQueueItemAsync(HashA, []);

        first.Result.Found.ShouldBeTrue();
        second.Result.Found.ShouldBeTrue();
        third.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(1).GetCategoriesAsync();
        await _fixture.ClientWrapper.DidNotReceive().GetSharedAsync();
    }

    [Fact]
    public async Task FileBlocking_RepeatedLookups_LoadDownloadListOnce()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();

        FileBlockingLookup first = await sut.FindForFileBlockingAsync(HashA, []);
        FileBlockingLookup second = await sut.FindForFileBlockingAsync(HashA, []);

        first.Result.Found.ShouldBeTrue();
        second.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetDownloadsAsync();
    }

    [Fact]
    public async Task QueueCheckAndFileBlocking_ShareLoadedLists()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();

        await sut.FindQueueItemAsync(HashA, []);
        FileBlockingLookup lookup = await sut.FindForFileBlockingAsync(HashA, []);

        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(1).GetCategoriesAsync();
    }

    [Fact]
    public async Task Miss_ReusesDownloadAndSharedLists()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads();
        _fixture.ClientWrapper.GetSharedAsync().Returns([]);

        QueueItemLookup first = await sut.FindQueueItemAsync(Missing, []);
        QueueItemLookup second = await sut.FindQueueItemAsync(Missing, []);

        first.Result.Found.ShouldBeFalse();
        second.Result.Found.ShouldBeFalse();
        await _fixture.ClientWrapper.Received(1).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(1).GetSharedAsync();
        await _fixture.ClientWrapper.DidNotReceive().GetCategoriesAsync();
    }

    [Fact]
    public async Task FinishedSharedFile_RepeatedLookups_LoadListsOnceAndDetailEachTime()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads();
        StubFinishedShared();
        StubCategories();

        QueueItemLookup first = await sut.FindQueueItemAsync(HashA, []);
        QueueItemLookup second = await sut.FindQueueItemAsync(HashA + "00000000", []);

        first.Result.Found.ShouldBeTrue();
        second.Result.Found.ShouldBeTrue();
        first.Result.Item!.Category.ShouldBe("Default");
        second.Result.Item!.Category.ShouldBe("Default");
        await _fixture.ClientWrapper.Received(1).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(1).GetSharedAsync();
        await _fixture.ClientWrapper.Received(1).GetCategoriesAsync();
        await _fixture.ClientWrapper.Received(2).GetSharedFileAsync(HashA);
    }

    [Fact]
    public async Task ListsOlderThanTenSeconds_LoadAgain()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();

        await sut.FindQueueItemAsync(HashA, []);
        time.Advance(TimeSpan.FromSeconds(10) + TimeSpan.FromMilliseconds(1));
        await sut.FindQueueItemAsync(HashA, []);

        await _fixture.ClientWrapper.Received(2).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(2).GetCategoriesAsync();
    }

    [Fact]
    public async Task FailedDownloadListLoad_IsRetried()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        _fixture.ClientWrapper.GetDownloadsAsync()
            .ThrowsAsync(new AmuleClientException("list load failed"));

        await Should.ThrowAsync<AmuleClientException>(() => sut.FindQueueItemAsync(HashA, []));

        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();
        QueueItemLookup lookup = await sut.FindQueueItemAsync(HashA, []);

        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(2).GetDownloadsAsync();
    }

    [Fact]
    public async Task MissingSharedList_IsRetried()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads();
        _fixture.ClientWrapper.GetSharedAsync().Returns((List<AmuleSharedFile>?)null);

        QueueItemLookup first = await sut.FindQueueItemAsync(HashA, []);
        first.Result.Found.ShouldBeFalse();

        StubFinishedShared();
        StubCategories();
        QueueItemLookup second = await sut.FindQueueItemAsync(HashA, []);

        second.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(2).GetSharedAsync();
    }

    [Fact]
    public async Task MissingCategories_AreRetried()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        _fixture.ClientWrapper.GetCategoriesAsync().Returns((List<AmuleCategory>?)null);

        QueueItemLookup first = await sut.FindQueueItemAsync(HashA, []);
        first.Result.Item!.Category.ShouldBe(string.Empty);

        StubCategories();
        QueueItemLookup second = await sut.FindQueueItemAsync(HashA, []);

        second.Result.Item!.Category.ShouldBe("Default");
        await _fixture.ClientWrapper.Received(2).GetCategoriesAsync();
    }

    [Fact]
    public async Task Removal_DropsKeptLists()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();
        _fixture.ClientWrapper.DeleteDownloadAsync(Arg.Any<string>()).Returns(Task.CompletedTask);

        await sut.FindQueueItemAsync(HashA, []);
        await sut.DeleteDownload(new AmuleItemWrapper(AmuleTestData.Download(hash: HashA), "Default", "/downloads/incoming"), true);
        await sut.FindQueueItemAsync(HashA, []);

        await _fixture.ClientWrapper.Received(2).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(2).GetCategoriesAsync();
    }

    [Fact]
    public async Task StopAndResume_DropKeptLists()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();
        _fixture.ClientWrapper.SetActionAsync(Arg.Any<string>(), Arg.Any<string>()).Returns(Task.CompletedTask);
        AmuleItemWrapper item = new(AmuleTestData.Download(hash: HashA), "Default", "/downloads/incoming");

        await sut.FindQueueItemAsync(HashA, []);
        await sut.StopDownload(item);
        await sut.FindQueueItemAsync(HashA, []);
        await sut.ResumeDownload(item);
        await sut.FindQueueItemAsync(HashA, []);

        await _fixture.ClientWrapper.Received(3).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(3).GetCategoriesAsync();
    }

    [Fact]
    public async Task SeedingAndFullList_AlwaysLoadFreshLists()
    {
        FakeTimeProvider time = new(Start);
        AmuleService sut = _fixture.CreateSut(timeProvider: time);
        StubDownloads(AmuleTestData.Download(hash: HashA));
        StubCategories();
        _fixture.ClientWrapper.GetSharedAsync().Returns([]);

        await sut.FindQueueItemAsync(HashA, []);
        await sut.GetSeedingDownloads(true);
        await sut.GetSeedingDownloads(true);
        await sut.GetAllDownloadsLite();
        await sut.GetAllDownloadsLite();

        await _fixture.ClientWrapper.Received(3).GetDownloadsAsync();
        await _fixture.ClientWrapper.Received(4).GetSharedAsync();
        await _fixture.ClientWrapper.Received(5).GetCategoriesAsync();
    }
}
