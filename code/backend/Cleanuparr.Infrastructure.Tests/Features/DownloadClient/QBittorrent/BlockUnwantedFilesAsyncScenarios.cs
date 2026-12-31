using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Newtonsoft.Json.Linq;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class BlockUnwantedFilesAsyncScenarios : QBitServiceTests
{
    public BlockUnwantedFilesAsyncScenarios(QBitServiceFixture fixture) : base(fixture)
    {
    }

    private void SetMalwareBlockerContext(ContentBlockerConfig? config = null)
    {
        ContextProvider.Set(config ?? new ContentBlockerConfig());
        ContextProvider.Set(nameof(InstanceType), (object)InstanceType.Sonarr);

        _fixture.BlocklistProvider
            .GetBlocklistType(Arg.Any<InstanceType>())
            .Returns(BlocklistType.Blacklist);
        _fixture.BlocklistProvider
            .GetPatterns(Arg.Any<InstanceType>())
            .Returns(new ConcurrentBag<string>());
        _fixture.BlocklistProvider
            .GetRegexes(Arg.Any<InstanceType>())
            .Returns(new ConcurrentBag<Regex>());
    }

    private static TorrentInfo MakeTorrentInfo(string hash) => new()
    {
        Hash = hash,
        Name = "Malware Torrent",
        State = TorrentState.Downloading,
        DownloadSpeed = 1000,
        Tags = [],
    };

    private static TorrentProperties MakeTorrentProperties(bool isPrivate = false) => new()
    {
        AdditionalData = new Dictionary<string, JToken>
        {
            { "is_private", JToken.FromObject(isPrivate) },
        },
    };

    private void StubClient(string hash, IReadOnlyList<TorrentContent> files, bool isPrivate = false)
    {
        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { MakeTorrentInfo(hash) });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns(MakeTorrentProperties(isPrivate));

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(files);
    }

    [Fact]
    public async Task AllFilesAreMalware_MarksForRemoval_WithAllFilesBlockedReason()
    {
        const string hash = "all-malware-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilePriorityAsync(hash, 0, TorrentContentPriority.Skip);
    }

    [Fact]
    public async Task AllFilesAreMalware_PriorityUpdateThrows_StillMarksForRemoval()
    {
        const string hash = "all-malware-priority-throws-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        _fixture.ClientWrapper
            .SetFilePriorityAsync(hash, 0, TorrentContentPriority.Skip)
            .ThrowsAsync(new HttpRequestException("rejected"));

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilePriorityAsync(hash, 0, TorrentContentPriority.Skip);
    }

    [Fact]
    public async Task PartialMalware_CallsSetFilePriority_AndDoesNotMarkForRemoval()
    {
        const string hash = "partial-malware-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "movie.mkv", Index = 0, Priority = TorrentContentPriority.Normal },
            new TorrentContent { Name = "installer.exe", Index = 1, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("installer.exe")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);
        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilePriorityAsync(hash, 1, TorrentContentPriority.Skip);
    }

    [Fact]
    public async Task PartialMalware_WithDeleteIfAnyFileBlocked_MarksForRemoval_AndSkipsSetFilePriority()
    {
        const string hash = "partial-malware-any-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash,
        [
            new TorrentContent { Name = "movie.mkv", Index = 0, Priority = TorrentContentPriority.Normal },
            new TorrentContent { Name = "installer.exe", Index = 1, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("installer.exe")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);
        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AtLeastOneFileBlocked);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TorrentContentPriority>());
    }

    [Fact]
    public async Task NoUnwantedFiles_DoesNotMarkForRemoval()
    {
        const string hash = "clean-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "movie.mkv", Index = 0, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TorrentContentPriority>());
    }

    [Fact]
    public async Task AlreadySkippedFile_DoesNotTriggerEarlyReturn_WhenDeleteIfAnyFileBlocked()
    {
        const string hash = "already-skipped-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash,
        [
            new TorrentContent { Name = "movie.mkv", Index = 0, Priority = TorrentContentPriority.Normal },
            new TorrentContent { Name = "installer.exe", Index = 1, Priority = TorrentContentPriority.Skip },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task AllFilesAlreadySkipped_NoNewMalware_DoesNotMarkForRemoval()
    {
        const string hash = "all-skipped-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "movie.mkv", Index = 0, Priority = TorrentContentPriority.Skip },
            new TorrentContent { Name = "installer.exe", Index = 1, Priority = TorrentContentPriority.Skip },
        ]);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task TorrentListIsNull_ReturnsNotFound()
    {
        const string hash = "deleted-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Any<TorrentListQuery>())
            .Returns((IReadOnlyList<TorrentInfo>?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task TrackersNotFound_ReturnsNotFound()
    {
        const string hash = "deleted-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { MakeTorrentInfo(hash) });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns((IReadOnlyList<TorrentTracker>?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, ["other-category"]);

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(Arg.Any<string>());
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(Arg.Any<string>());
        await _fixture.ClientWrapper.DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TorrentContentPriority>());
    }

    [Fact]
    public async Task OnlyPseudoTrackers_StillChecksFiles()
    {
        const string hash = "trackerless-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "installer.exe", Index = 0, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(new TorrentTracker[]
            {
                new() { Url = "** [DHT] **", TrackerStatus = TorrentTrackerStatus.Working }
            });

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, ["other-category"]);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
    }

    [Fact]
    public async Task IgnoredDownload_ReportsFoundAndNotRemoved()
    {
        const string hash = "ignored-hash";
        const string ignoredCategory = "ignored-category";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal }], isPrivate: true);
        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { new TorrentInfo { Hash = hash, Name = "Malware Torrent", Category = ignoredCategory, Tags = [] } });

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, [ignoredCategory]);

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.Item.ShouldNotBeNull();
        result.ShouldRemove.ShouldBeFalse();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentContentsAsync(hash);
    }

    [Fact]
    public async Task NullCategory_WithIgnoredList_DoesNotThrowAndScansFiles()
    {
        const string hash = "null-category-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new TorrentContent { Name = "movie.mkv", Index = 0, Priority = TorrentContentPriority.Normal }]);
        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { new TorrentInfo { Hash = hash, Name = "Movie", Category = null, Tags = [] } });
        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, ["ignored-category"]);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        await _fixture.ClientWrapper.Received(1).GetTorrentContentsAsync(hash);
    }

    [Fact]
    public async Task IgnorePrivate_PrivateTorrent_SkipsFileCheck()
    {
        const string hash = "private-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { IgnorePrivate = true });

        StubClient(hash,
        [
            new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal },
        ], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TorrentContentPriority>());
        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }

    [Fact]
    public async Task FileWithNullIndex_ExcludedFromTotals_MalwareFileStillMarksAllFilesBlocked()
    {
        const string hash = "null-index-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "unindexed.mkv", Index = null, Priority = TorrentContentPriority.Normal },
            new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilePriorityAsync(hash, 0, TorrentContentPriority.Skip);
        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(hash, Arg.Is<int>(i => i != 0), Arg.Any<TorrentContentPriority>());
    }

    [Fact]
    public async Task DryRun_AllFilesMalware_VerdictSet_ButNoSetFilePriorityCall()
    {
        const string hash = "dry-run-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(Task.CompletedTask);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<TorrentContentPriority>());
    }

    [Fact]
    public async Task UsesPrivateFlagFromList_WithoutRequestingProperties()
    {
        const string hash = "list-flag-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        TorrentInfo torrentInfo = MakeTorrentInfo(hash);
        torrentInfo.AdditionalData = new Dictionary<string, JToken>
        {
            { "private", JToken.FromObject(true) }
        };

        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[] { torrentInfo });

        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(Array.Empty<TorrentTracker>());

        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns(new[]
            {
                new TorrentContent { Name = "video.mkv", Index = 0, Priority = TorrentContentPriority.Normal }
            });

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task PropertiesNull_ReturnsNotFound()
    {
        const string hash = "no-properties-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal }]);
        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns((TorrentProperties?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .GetTorrentContentsAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData("ignored-hash")]
    [InlineData("tracker.example.com")]
    public async Task IgnoredDownload_SkipsFileCheck(string ignoredValue)
    {
        const string hash = "ignored-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new TorrentContent { Name = "malware.exe", Index = 0, Priority = TorrentContentPriority.Normal }]);
        _fixture.ClientWrapper
            .GetTorrentListAsync(Arg.Is<TorrentListQuery>(q => q.Hashes != null && q.Hashes.Contains(hash)))
            .Returns(new[]
            {
                new TorrentInfo { Hash = hash, Name = "Malware Torrent", Category = "", Tags = new List<string>(), State = TorrentState.Downloading }
            });
        _fixture.ClientWrapper
            .GetTorrentTrackersAsync(hash)
            .Returns(new TorrentTracker[]
            {
                new() { Url = "https://tracker.example.com/announce", TrackerStatus = TorrentTrackerStatus.Working }
            });

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, [ignoredValue]);

        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .GetTorrentContentsAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task NullFileContents_SkipsFileCheck()
    {
        const string hash = "null-contents-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, []);
        _fixture.ClientWrapper
            .GetTorrentContentsAsync(hash)
            .Returns((IReadOnlyList<TorrentContent>?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }

    [Fact]
    public async Task EmptyFileContents_SkipsFileCheck()
    {
        const string hash = "empty-contents-hash";
        QBitService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, []);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }
}
