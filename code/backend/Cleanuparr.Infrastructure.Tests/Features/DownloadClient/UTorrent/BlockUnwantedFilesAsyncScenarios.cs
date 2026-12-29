using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Entities.UTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class BlockUnwantedFilesAsyncScenarios : UTorrentServiceTests
{
    public BlockUnwantedFilesAsyncScenarios(UTorrentServiceFixture fixture) : base(fixture)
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

    private void StubClient(string hash, IReadOnlyList<UTorrentFile> files, bool isPrivate = false)
    {
        UTorrentItem item = new()
        {
            Hash = hash,
            Name = "Malware Torrent",
            Status = 9,
            DownloadSpeed = 1000,
        };
        UTorrentProperties properties = new()
        {
            Hash = hash,
            Pex = isPrivate ? -1 : 0,
            Trackers = string.Empty,
        };

        _fixture.ClientWrapper.GetTorrentsAsync().Returns(new List<UTorrentItem> { item });
        _fixture.ClientWrapper.GetTorrentPropertiesAsync(hash).Returns(properties);
        _fixture.ClientWrapper.GetTorrentFilesAsync(hash).Returns(files.ToList());
    }

    [Fact]
    public async Task AllFilesAreMalware_MarksForRemoval_WithAllFilesBlockedReason()
    {
        const string hash = "all-malware-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new UTorrentFile { Name = "malware.exe", Index = 0, Priority = 2, Size = 1024, Downloaded = 1024 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilesPriorityAsync(hash, Arg.Is<List<int>>(idx => idx.Count == 1 && idx[0] == 0), 0);
    }

    [Fact]
    public async Task AllFilesAreMalware_PriorityUpdateThrows_StillMarksForRemoval()
    {
        const string hash = "all-malware-priority-throws-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new UTorrentFile { Name = "malware.exe", Index = 0, Priority = 2, Size = 1024, Downloaded = 1024 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        _fixture.ClientWrapper
            .SetFilesPriorityAsync(hash, Arg.Is<List<int>>(idx => idx.Count == 1 && idx[0] == 0), 0)
            .ThrowsAsync(new HttpRequestException("rejected"));

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilesPriorityAsync(hash, Arg.Is<List<int>>(idx => idx.Count == 1 && idx[0] == 0), 0);
    }

    [Fact]
    public async Task PartialMalware_CallsSetFilesPriority_AndDoesNotMarkForRemoval()
    {
        const string hash = "partial-malware-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new UTorrentFile { Name = "movie.mkv", Index = 0, Priority = 2, Size = 32_768, Downloaded = 32_768 },
            new UTorrentFile { Name = "installer.exe", Index = 1, Priority = 2, Size = 1024, Downloaded = 1024 },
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
            .SetFilesPriorityAsync(hash, Arg.Is<List<int>>(idx => idx.Count == 1 && idx[0] == 1), 0);
    }

    [Fact]
    public async Task PartialMalware_WithDeleteIfAnyFileBlocked_MarksForRemoval_AndSkipsSetFilesPriority()
    {
        const string hash = "partial-malware-any-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash,
        [
            new UTorrentFile { Name = "movie.mkv", Index = 0, Priority = 2, Size = 32_768, Downloaded = 32_768 },
            new UTorrentFile { Name = "installer.exe", Index = 1, Priority = 2, Size = 1024, Downloaded = 1024 },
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
            .SetFilesPriorityAsync(Arg.Any<string>(), Arg.Any<List<int>>(), Arg.Any<int>());
    }

    [Fact]
    public async Task NoUnwantedFiles_DoesNotMarkForRemoval()
    {
        const string hash = "clean-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new UTorrentFile { Name = "movie.mkv", Index = 0, Priority = 2, Size = 32_768, Downloaded = 32_768 }]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilesPriorityAsync(Arg.Any<string>(), Arg.Any<List<int>>(), Arg.Any<int>());
    }

    [Fact]
    public async Task AlreadySkippedFile_DoesNotTriggerEarlyReturn_WhenDeleteIfAnyFileBlocked()
    {
        const string hash = "already-skipped-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash,
        [
            new UTorrentFile { Name = "movie.mkv", Index = 0, Priority = 2, Size = 32_768, Downloaded = 32_768 },
            new UTorrentFile { Name = "installer.exe", Index = 1, Priority = 0, Size = 1024, Downloaded = 1024 },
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
    public async Task PropertiesNotFound_ReturnsNotFound()
    {
        const string hash = "deleted-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem> { new UTorrentItem { Hash = hash, Name = "Deleted Torrent", Status = 9 } });

        _fixture.ClientWrapper
            .GetTorrentPropertiesAsync(hash)
            .Returns((UTorrentProperties?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(hash);
    }

    [Fact]
    public async Task TorrentNotFound_ReturnsNotFound()
    {
        const string hash = "missing-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper
            .GetTorrentsAsync()
            .Returns(new List<UTorrentItem>());

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentPropertiesAsync(hash);
    }

    [Fact]
    public async Task IgnoredDownload_SkipsFileCheck()
    {
        const string hash = "ignored-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new UTorrentFile { Name = "installer.exe", Index = 0, Priority = 2, Size = 1024, Downloaded = 1024 },
        ]);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, [hash]);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(hash);
    }

    [Fact]
    public async Task PrivateTorrent_WithIgnorePrivate_SkipsFileCheck()
    {
        const string hash = "private-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { IgnorePrivate = true });

        StubClient(hash,
        [
            new UTorrentFile { Name = "installer.exe", Index = 0, Priority = 2, Size = 1024, Downloaded = 1024 },
        ], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        await _fixture.ClientWrapper.DidNotReceive().GetTorrentFilesAsync(hash);
    }

    [Fact]
    public async Task NoFiles_SkipsFileCheck()
    {
        const string hash = "no-files-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, []);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _fixture.ClientWrapper.DidNotReceive()
            .SetFilesPriorityAsync(Arg.Any<string>(), Arg.Any<List<int>>(), Arg.Any<int>());
    }

    [Fact]
    public async Task PrivateTorrent_WithIgnorePrivate_NeverEvaluatesFilenames()
    {
        const string hash = "ignore-private-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { IgnorePrivate = true });

        StubClient(hash,
        [
            new UTorrentFile { Name = "installer.exe", Index = 0, Priority = 2, Size = 1024, Downloaded = 1024 },
        ], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.IsPrivate.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());

        await _fixture.ClientWrapper
            .DidNotReceive()
            .SetFilesPriorityAsync(Arg.Any<string>(), Arg.Any<List<int>>(), Arg.Any<int>());
    }

    [Fact]
    public async Task DryRun_AllFilesMalware_StillMarksForRemoval_SkipsPriorityCall()
    {
        const string hash = "dry-run-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [new UTorrentFile { Name = "malware.exe", Index = 0, Priority = 2, Size = 1024, Downloaded = 1024 }]);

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
            .SetFilesPriorityAsync(Arg.Any<string>(), Arg.Any<List<int>>(), Arg.Any<int>());
    }

    [Fact]
    public async Task PartialMalware_MultipleUnwantedFiles_CallsSetFilesPriorityWithExactIndicesOnly()
    {
        const string hash = "multi-partial-hash";
        UTorrentService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash,
        [
            new UTorrentFile { Name = "movie.mkv", Index = 0, Priority = 2, Size = 32_768, Downloaded = 32_768 },
            new UTorrentFile { Name = "malware1.exe", Index = 1, Priority = 2, Size = 1024, Downloaded = 1024 },
            new UTorrentFile { Name = "malware2.exe", Index = 2, Priority = 2, Size = 1024, Downloaded = 1024 },
        ]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);
        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.StartsWith("malware")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .Received(1)
            .SetFilesPriorityAsync(hash, Arg.Is<List<int>>(idx => idx.Count == 2 && idx.Contains(1) && idx.Contains(2) && !idx.Contains(0)), 0);
    }
}
