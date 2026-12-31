using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using NSubstitute;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public sealed class QueueTrackerRequestTests
{
    private const string Hash = "test-hash";

    [Fact]
    public async Task QBitQueueLookup_WithEmptyIgnoreList_DoesNotRequestTrackers()
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Test Torrent",
                    State = TorrentState.Downloading,
                    AdditionalData = new Dictionary<string, JToken> { ["private"] = JToken.FromObject(false) }
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());
        fixture.ClientWrapper
            .GetTorrentContentsAsync(Hash)
            .Returns([new TorrentContent { Index = 0, Priority = TorrentContentPriority.Normal }]);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(Hash, Array.Empty<string>());

        lookup.Result.Found.ShouldBeTrue();
        await fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task QBitFileBlockingLookup_WithEmptyIgnoreList_DoesNotRequestTrackers()
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Test Torrent",
                    State = TorrentState.Downloading,
                    AdditionalData = new Dictionary<string, JToken> { ["private"] = JToken.FromObject(false) }
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());

        FileBlockingLookup lookup = await sut.FindForFileBlockingAsync(Hash, Array.Empty<string>());

        lookup.Result.Found.ShouldBeTrue();
        await fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QBitQueueLookup_DeletedTorrent_WithPrivateFlagInList_KeepsFlagWithoutChecks(bool isPrivate)
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Deleted Torrent",
                    State = TorrentState.Downloading,
                    AdditionalData = new Dictionary<string, JToken> { ["private"] = JToken.FromObject(isPrivate) }
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());
        fixture.ClientWrapper
            .GetTorrentContentsAsync(Hash)
            .Returns((IReadOnlyList<TorrentContent>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(Hash, Array.Empty<string>());

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeFalse();
        lookup.Result.Item.ShouldBeNull();
        lookup.Result.IsPrivate.ShouldBe(isPrivate);
        lookup.Result.ShouldRemove.ShouldBeFalse();
        lookup.Result.DeleteReason.ShouldBe(DeleteReason.None);
        await fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
        await fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QBitQueueLookup_TorrentDeletedBeforeTrackerRequest_KeepsPrivateFlagWithoutChecks(bool isPrivate)
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Deleted Torrent",
                    State = TorrentState.Downloading,
                    AdditionalData = new Dictionary<string, JToken> { ["private"] = JToken.FromObject(isPrivate) }
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns((IReadOnlyList<TorrentTracker>?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(Hash, ["other-category"]);

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeFalse();
        lookup.Result.Item.ShouldBeNull();
        lookup.Result.IsPrivate.ShouldBe(isPrivate);
        lookup.Result.ShouldRemove.ShouldBeFalse();
        await fixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task QBitQueueLookup_DeletedTorrent_WithPropertiesFallback_ReturnsNotFoundWithoutTrackers()
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Deleted Torrent",
                    State = TorrentState.Downloading
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());
        fixture.ClientWrapper
            .GetTorrentPropertiesAsync(Hash)
            .Returns((TorrentProperties?)null);

        QueueItemLookup lookup = await sut.FindQueueItemAsync(Hash, Array.Empty<string>());

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeFalse();
        lookup.Result.ShouldRemove.ShouldBeFalse();
        await fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QBitFileBlocking_DeletedTorrent_WithPrivateFlagInList_DoesNotRemove(bool isPrivate)
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        ContextProvider.Set(new ContentBlockerConfig());
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Deleted Torrent",
                    State = TorrentState.Downloading,
                    AdditionalData = new Dictionary<string, JToken> { ["private"] = JToken.FromObject(isPrivate) }
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());
        fixture.ClientWrapper
            .GetTorrentContentsAsync(Hash)
            .Returns((IReadOnlyList<TorrentContent>?)null);

        BlockFilesResult result = await fixture.BlockFilesAsync(sut, Hash, Array.Empty<string>());

        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
        await fixture.ClientWrapper.DidNotReceive().SetFilePriorityAsync(
            Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TorrentContentPriority>());
    }

    [Fact]
    public async Task QBitFileBlocking_DeletedTorrent_WithPropertiesFallback_ReturnsNotFoundWithoutTrackers()
    {
        QBitServiceFixture fixture = new();
        QBitService sut = fixture.CreateSut();
        ContextProvider.Set(new ContentBlockerConfig());
        fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(Hash)))
            .Returns(
            [
                new TorrentInfo
                {
                    Hash = Hash,
                    Name = "Deleted Torrent",
                    State = TorrentState.Downloading
                }
            ]);
        fixture.ClientWrapper
            .GetTorrentTrackersAsync(Hash)
            .Returns(Array.Empty<TorrentTracker>());
        fixture.ClientWrapper
            .GetTorrentPropertiesAsync(Hash)
            .Returns((TorrentProperties?)null);

        BlockFilesResult result = await fixture.BlockFilesAsync(sut, Hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        await fixture.ClientWrapper.DidNotReceive().GetTorrentTrackersAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task RTorrentQueueLookup_WithEmptyIgnoreList_DoesNotRequestTrackers()
    {
        RTorrentServiceFixture fixture = new();
        RTorrentService sut = fixture.CreateSut();
        string upperHash = Hash.ToUpperInvariant();
        fixture.ClientWrapper
            .GetTorrentAsync(upperHash)
            .Returns(new RTorrentTorrent
            {
                Hash = upperHash,
                Name = "Test Torrent",
                IsPrivate = 0,
                State = 1,
                Complete = 0
            });
        fixture.ClientWrapper
            .GetTrackersAsync(upperHash)
            .Returns(new List<string>());
        fixture.ClientWrapper
            .GetTorrentFilesAsync(upperHash)
            .Returns(new List<RTorrentFile>());

        QueueItemLookup lookup = await sut.FindQueueItemAsync(Hash, Array.Empty<string>());

        lookup.Result.Found.ShouldBeTrue();
        await fixture.ClientWrapper.DidNotReceive().GetTrackersAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task RTorrentFileBlockingLookup_WithEmptyIgnoreList_DoesNotRequestTrackers()
    {
        RTorrentServiceFixture fixture = new();
        RTorrentService sut = fixture.CreateSut();
        string upperHash = Hash.ToUpperInvariant();
        fixture.ClientWrapper
            .GetTorrentAsync(upperHash)
            .Returns(new RTorrentTorrent
            {
                Hash = upperHash,
                Name = "Test Torrent",
                IsPrivate = 0,
                State = 1,
                Complete = 0
            });
        fixture.ClientWrapper
            .GetTrackersAsync(upperHash)
            .Returns(new List<string>());

        FileBlockingLookup lookup = await sut.FindForFileBlockingAsync(Hash, Array.Empty<string>());

        lookup.Result.Found.ShouldBeTrue();
        await fixture.ClientWrapper.DidNotReceive().GetTrackersAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task RTorrentQueueLookup_WithTrackerOnIgnoreList_SkipsDownload()
    {
        RTorrentServiceFixture fixture = CreateRTorrentFixtureWithTracker();
        RTorrentService sut = fixture.CreateSut();

        QueueItemLookup lookup = await sut.FindQueueItemAsync(Hash, ["tracker.example.com"]);

        lookup.ShouldBeOfType<DecidedLookup>();
        lookup.Result.Found.ShouldBeTrue();
        await fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task RTorrentFileBlockingLookup_WithTrackerOnIgnoreList_SkipsDownload()
    {
        RTorrentServiceFixture fixture = CreateRTorrentFixtureWithTracker();
        RTorrentService sut = fixture.CreateSut();

        FileBlockingLookup lookup = await sut.FindForFileBlockingAsync(Hash, ["tracker.example.com"]);

        lookup.ShouldBeOfType<DecidedFileBlocking>();
        lookup.Result.Found.ShouldBeTrue();
    }

    private static RTorrentServiceFixture CreateRTorrentFixtureWithTracker()
    {
        RTorrentServiceFixture fixture = new();
        string upperHash = Hash.ToUpperInvariant();
        fixture.ClientWrapper
            .GetTorrentAsync(upperHash)
            .Returns(new RTorrentTorrent
            {
                Hash = upperHash,
                Name = "Test Torrent",
                IsPrivate = 0,
                State = 1,
                Complete = 0
            });
        fixture.ClientWrapper
            .GetTrackersAsync(upperHash)
            .Returns(new List<string> { "https://tracker.example.com/announce" });
        return fixture;
    }
}
