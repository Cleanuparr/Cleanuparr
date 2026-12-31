using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class BlockUnwantedFilesAsyncScenarios : RTorrentServiceTests
{
    public BlockUnwantedFilesAsyncScenarios(RTorrentServiceFixture fixture) : base(fixture)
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

    private static RTorrentTorrent MakeDownload(string hash, bool isPrivate = false) => new()
    {
        Hash = hash,
        Name = "Malware Torrent",
        IsPrivate = isPrivate ? 1 : 0,
        State = 1,
        Complete = 0,
        DownRate = 1000,
        SizeBytes = 1000,
        CompletedBytes = 500,
    };

    private void StubClient(string hash, IReadOnlyList<RTorrentFile> files, bool isPrivate = false)
    {
        _fixture.ClientWrapper.GetTorrentAsync(hash).Returns(MakeDownload(hash, isPrivate));
        _fixture.ClientWrapper.GetTrackersAsync(hash).Returns(new List<string>());
        _fixture.ClientWrapper.GetTorrentFilesAsync(hash).Returns(files.ToList());
    }

    [Fact]
    public async Task TorrentGoneBeforeItsTrackers_ReturnsNotFoundWithPrivateFlag()
    {
        const string hash = "GONE-HASH";
        RTorrentService sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetTorrentAsync(hash).Returns(MakeDownload(hash, isPrivate: true));
        _fixture.ClientWrapper.GetTrackersAsync(hash).Returns((List<string>?)null);

        FileBlockingLookup lookup = await sut.FindForFileBlockingAsync(hash, ["other-category"]);

        lookup.ShouldBeOfType<DecidedFileBlocking>();
        lookup.Result.Found.ShouldBeFalse();
        lookup.Result.Item.ShouldBeNull();
        lookup.Result.IsPrivate.ShouldBeTrue();
    }

    [Fact]
    public async Task AllFilesAreMalware_MarksForRemoval_WithAllFilesBlockedReason()
    {
        const string hash = "ALL-MALWARE-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "malware.exe", Priority = 1 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilePriorityAsync(hash, 0, 0);
    }

    [Fact]
    public async Task AllFilesAreMalware_PriorityUpdateThrows_StillMarksForRemoval()
    {
        const string hash = "ALL-MALWARE-PRIORITY-THROWS-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "malware.exe", Priority = 1 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        _fixture.ClientWrapper
            .SetFilePriorityAsync(hash, 0, 0)
            .ThrowsAsync(new HttpRequestException("rejected"));

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilePriorityAsync(hash, 0, 0);
    }

    [Fact]
    public async Task PartialMalware_CallsSetFilePriority_AndDoesNotMarkForRemoval()
    {
        const string hash = "PARTIAL-MALWARE-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 },
            new RTorrentFile { Index = 1, Path = "installer.exe", Priority = 1 },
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
            .SetFilePriorityAsync(hash, 1, 0);
    }

    [Fact]
    public async Task PartialMalware_WithDeleteIfAnyFileBlocked_MarksForRemoval_AndSkipsSetFilePriority()
    {
        const string hash = "PARTIAL-MALWARE-ANY-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash,
        [
            new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 },
            new RTorrentFile { Index = 1, Path = "installer.exe", Priority = 1 },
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
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task NoUnwantedFiles_DoesNotMarkForRemoval()
    {
        const string hash = "CLEAN-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task AlreadySkippedFile_DoesNotTriggerEarlyReturn_WhenDeleteIfAnyFileBlocked()
    {
        const string hash = "ALREADY-SKIPPED-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash,
        [
            new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 },
            new RTorrentFile { Index = 1, Path = "installer.exe", Priority = 0 },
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
    public async Task PrivateTorrent_WithIgnorePrivate_SkipsFileCheck_NeverEvaluatesFilenames()
    {
        const string hash = "IGNORE-PRIVATE-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { IgnorePrivate = true });

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "installer.exe", Priority = 1 }], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task DryRun_AllFilesMalware_StillMarksForRemoval_SkipsPriorityCall()
    {
        const string hash = "DRY-RUN-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "malware.exe", Priority = 1 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        _fixture.DryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(Task.CompletedTask);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilePriorityAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>());
    }

    [Fact]
    public async Task PartialMalware_MultipleUnwantedFiles_CallsSetFilePriorityForExactIndicesOnly()
    {
        const string hash = "MULTI-PARTIAL-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 },
            new RTorrentFile { Index = 1, Path = "malware1.exe", Priority = 1 },
            new RTorrentFile { Index = 2, Path = "malware2.exe", Priority = 1 },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);
        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.StartsWith("malware")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper.Received(1).SetFilePriorityAsync(hash, 1, 0);
        await _fixture.ClientWrapper.Received(1).SetFilePriorityAsync(hash, 2, 0);
        await _fixture.ClientWrapper.DidNotReceive().SetFilePriorityAsync(hash, 0, 0);
    }

    [Fact]
    public async Task NestedFilePath_ValidatesBareFilename()
    {
        const string hash = "NESTED-PATH-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "Season 01/Episode.01.mkv", Priority = 1 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        _fixture.FilenameEvaluator
            .Received(1)
            .IsValid("Episode.01.mkv", Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsNotFound()
    {
        const string hash = "NOT-FOUND-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper.GetTorrentAsync(hash).Returns((RTorrentTorrent?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .GetTorrentFilesAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task IgnoredDownload_SkipsFileCheck()
    {
        const string hash = "IGNORED-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new RTorrentFile { Index = 0, Path = "malware.exe", Priority = 1 }]);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, [hash]);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .GetTorrentFilesAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task GetTorrentFilesThrows_LeavesVerdictOpen()
    {
        const string hash = "FILES-THROW-HASH";
        RTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, []);
        _fixture.ClientWrapper
            .GetTorrentFilesAsync(hash)
            .ThrowsAsync(new InvalidOperationException("files failed"));

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }

    [Fact]
    public async Task NoFiles_SkipsFileCheck()
    {
        const string hash = "NO-FILES-HASH";
        RTorrentService sut = _fixture.CreateSut();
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
