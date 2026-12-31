using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class UTorrentServiceListReuseTests : UTorrentServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public UTorrentServiceListReuseTests(UTorrentServiceFixture fixture) : base(fixture)
    {
    }

    private static UTorrentItem Torrent(string hash) => new()
    {
        Hash = hash,
        Name = $"Torrent {hash}",
        Status = 9,
        DownloadSpeed = 1000,
    };

    private void StubTorrent(string hash)
    {
        _fixture.ClientWrapper.GetTorrentPropertiesAsync(hash)
            .Returns(new UTorrentProperties { Hash = hash, Pex = 1, Trackers = string.Empty });
        _fixture.ClientWrapper.GetTorrentFilesAsync(hash)
            .Returns([new UTorrentFile { Name = "video.mkv", Index = 0, Priority = 1, Size = 1000, Downloaded = 500 }]);
    }

    private static ITorrentItemWrapper Item(string downloadId)
    {
        ITorrentItemWrapper item = Substitute.For<ITorrentItemWrapper>();
        item.DownloadId.Returns(downloadId);

        return item;
    }

    [Fact]
    public async Task QueueCheck_SeveralEmptyFileLists_RefreshListOncePerRun()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        string[] hashes = ["hash-a", "hash-b", "hash-c"];
        _fixture.ClientWrapper.GetTorrentsAsync()
            .Returns(hashes.Select(Torrent).ToList());

        foreach (string hash in hashes)
        {
            _fixture.ClientWrapper.GetTorrentPropertiesAsync(hash)
                .Returns(new UTorrentProperties { Hash = hash, Pex = 1, Trackers = string.Empty });
            _fixture.ClientWrapper.GetTorrentFilesAsync(hash)
                .Returns(new List<UTorrentFile>());
        }

        foreach (string hash in hashes)
        {
            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, []);

            lookup.Result.Found.ShouldBeTrue();
            lookup.Result.ShouldRemove.ShouldBeFalse();
        }

        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task QueueCheck_RepeatedLookups_LoadListOnce()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        StubTorrent("hash-b");
        _fixture.ClientWrapper.GetTorrentsAsync()
            .Returns([Torrent("hash-a"), Torrent("hash-b")]);

        QueueItemLookup first = await sut.FindQueueItemAsync("hash-a", []);
        QueueItemLookup second = await sut.FindQueueItemAsync("hash-b", []);
        QueueItemLookup third = await sut.FindQueueItemAsync("hash-a", []);

        first.Result.Found.ShouldBeTrue();
        second.Result.Found.ShouldBeTrue();
        third.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
    }

    [Fact]
    public async Task QueueCheck_ListOlderThanTenSeconds_LoadsAgain()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);

        await sut.FindQueueItemAsync("hash-a", []);
        time.Advance(TimeSpan.FromSeconds(10) + TimeSpan.FromMilliseconds(1));
        await sut.FindQueueItemAsync("hash-a", []);

        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task QueueCheck_FailedListLoad_IsRetried()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync()
            .ThrowsAsync(new InvalidOperationException("list load failed"));

        await Should.ThrowAsync<UTorrentException>(() => sut.FindQueueItemAsync("hash-a", []));

        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);
        QueueItemLookup lookup = await sut.FindQueueItemAsync("hash-a", []);

        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task QueueCheck_Miss_ReusesList()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);

        QueueItemLookup first = await sut.FindQueueItemAsync("missing", []);
        QueueItemLookup second = await sut.FindQueueItemAsync("missing", []);

        first.Result.Found.ShouldBeFalse();
        second.Result.Found.ShouldBeFalse();
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
    }

    [Fact]
    public async Task FileBlocking_RepeatedLookups_LoadListOnce()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);

        FileBlockingLookup first = await sut.FindForFileBlockingAsync("hash-a", []);
        FileBlockingLookup second = await sut.FindForFileBlockingAsync("hash-a", []);

        first.Result.Found.ShouldBeTrue();
        second.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
    }

    [Fact]
    public async Task QueueCheckAndFileBlocking_ShareLoadedList()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);

        await sut.FindQueueItemAsync("hash-a", []);
        FileBlockingLookup lookup = await sut.FindForFileBlockingAsync("hash-a", []);

        lookup.Result.Found.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetTorrentsAsync();
    }

    [Fact]
    public async Task Removal_DropsKeptList()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);
        _fixture.ClientWrapper.RemoveTorrentsAsync(Arg.Any<List<string>>(), Arg.Any<bool>())
            .Returns(Task.CompletedTask);

        await sut.FindQueueItemAsync("hash-a", []);
        await sut.DeleteDownload(Item("hash-a"), true);
        await sut.FindQueueItemAsync("hash-a", []);

        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task Stop_DropsKeptList()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);
        _fixture.ClientWrapper.StopTorrentsAsync(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        await sut.FindQueueItemAsync("hash-a", []);
        await sut.StopDownload(Item("hash-a"));
        await sut.FindQueueItemAsync("hash-a", []);

        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task Resume_DropsKeptList()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);
        _fixture.ClientWrapper.StartTorrentsAsync(Arg.Any<List<string>>())
            .Returns(Task.CompletedTask);

        await sut.FindQueueItemAsync("hash-a", []);
        await sut.ResumeDownload(Item("hash-a"));
        await sut.FindQueueItemAsync("hash-a", []);

        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task CategoryChange_DropsKeptList()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([Torrent("hash-a")]);
        _fixture.ClientWrapper.SetTorrentLabelAsync(Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.CompletedTask);
        UTorrentItemWrapper item = new(Torrent("hash-a"), new UTorrentProperties { Hash = "hash-a" }, time);

        await sut.FindQueueItemAsync("hash-a", []);
        await sut.ChangeCategoryInClientAsync(item, "target", useTag: false);
        await sut.FindQueueItemAsync("hash-a", []);

        await _fixture.ClientWrapper.Received(2).GetTorrentsAsync();
    }

    [Fact]
    public async Task SeedingAndFullList_AlwaysLoadFreshLists()
    {
        FakeTimeProvider time = new(Start);
        UTorrentService sut = _fixture.CreateSut(timeProvider: time);
        UTorrentItem seeding = Torrent("hash-a");
        seeding.DateCompleted = 1000;
        StubTorrent("hash-a");
        _fixture.ClientWrapper.GetTorrentsAsync().Returns([seeding]);

        await sut.FindQueueItemAsync("hash-a", []);
        await sut.GetSeedingDownloads(true);
        await sut.GetSeedingDownloads(true);
        await sut.GetAllDownloadsLite();
        await sut.GetAllDownloadsLite();

        await _fixture.ClientWrapper.Received(5).GetTorrentsAsync();
    }
}
