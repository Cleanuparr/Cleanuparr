using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Transmission.API.RPC.Arguments;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class BlockUnwantedFilesAsyncScenarios : TransmissionServiceTests
{
    public BlockUnwantedFilesAsyncScenarios(TransmissionServiceFixture fixture) : base(fixture)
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

    private void StubClient(string hash, (string Name, bool Wanted)[] files, bool isPrivate = false)
    {
        TorrentInfo torrentInfo = new()
        {
            Id = 42,
            HashString = hash,
            Name = "Malware Torrent",
            Status = 4,
            IsPrivate = isPrivate,
            Files = files.Select(f => new TransmissionTorrentFiles { Name = f.Name }).ToArray(),
            FileStats = files.Select(f => new TransmissionTorrentFileStats { Wanted = f.Wanted }).ToArray(),
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(new TransmissionTorrents { Torrents = new[] { torrentInfo } });
    }

    [Fact]
    public async Task AllFilesAreMalware_MarksForRemoval_WithAllFilesBlockedReason()
    {
        const string hash = "all-malware-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("malware.exe", true)]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task AllFilesAreMalware_PriorityUpdateThrows_StillMarksForRemoval()
    {
        const string hash = "all-malware-priority-throws-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("malware.exe", true)]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        _fixture.ClientWrapper
            .TorrentSetAsync(Arg.Any<TorrentSettings>())
            .ThrowsAsync(new HttpRequestException("rejected"));

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        await _fixture.ClientWrapper
            .Received(1)
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task PartialMalware_CallsTorrentSet_AndDoesNotMarkForRemoval()
    {
        const string hash = "partial-malware-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("movie.mkv", true), ("installer.exe", true)]);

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
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task PartialMalware_WithDeleteIfAnyFileBlocked_MarksForRemoval_AndSkipsTorrentSet()
    {
        const string hash = "partial-malware-any-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash, [("movie.mkv", true), ("installer.exe", true)]);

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
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task NoUnwantedFiles_DoesNotMarkForRemoval()
    {
        const string hash = "clean-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("movie.mkv", true)]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);

        await _fixture.ClientWrapper
            .DidNotReceive()
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task AlreadyUnwantedFile_DoesNotTriggerEarlyReturn_WhenDeleteIfAnyFileBlocked()
    {
        const string hash = "already-skipped-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });

        StubClient(hash, [("movie.mkv", true), ("installer.exe", false)]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task IgnoredDownload_ReportsFoundAndNotRemoved()
    {
        const string hash = "ignored-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("malware.exe", true)], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, [hash]);

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.Item.ShouldNotBeNull();
        result.ShouldRemove.ShouldBeFalse();
        _fixture.Logger.HasLogContainingAtLeastOnce(LogLevel.Information, "download is ignored").ShouldBeTrue();
        await _fixture.ClientWrapper.DidNotReceive().TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task IgnorePrivate_PrivateTorrent_SkipsFileCheck()
    {
        const string hash = "private-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext(new ContentBlockerConfig { IgnorePrivate = true });

        StubClient(hash, [("malware.exe", true)], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }

    [Fact]
    public async Task PartialMalware_TorrentSetContainsExactUnwantedIndices()
    {
        const string hash = "exact-indices-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("movie.mkv", true), ("installer.exe", true), ("readme.txt", true)]);

        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("installer.exe")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);
        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("readme.txt")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);
        _fixture.FilenameEvaluator
            .IsValid(Arg.Is<string>(name => name.EndsWith("movie.mkv")), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(true);

        await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        await _fixture.ClientWrapper
            .Received(1)
            .TorrentSetAsync(Arg.Is<TorrentSettings>(s =>
                s.FilesUnwanted != null
                && s.FilesUnwanted.Length == 2
                && s.FilesUnwanted.Contains(1L)
                && s.FilesUnwanted.Contains(2L)));
    }

    [Fact]
    public async Task MetadataPending_EmptyFilesAndFileStats_FoundTrue_SkipsFileCheck()
    {
        const string hash = "metadata-pending-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [], isPrivate: true);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper
            .DidNotReceive()
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task NullTorrent_ReturnsFoundFalse()
    {
        const string hash = "missing-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns((TransmissionTorrents?)null);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task DryRun_AllFilesMalware_VerdictSet_ButNoTorrentSetCall()
    {
        const string hash = "dry-run-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("malware.exe", true)]);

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
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task IgnoredDownload_SkipsFileCheck()
    {
        const string hash = "ignored-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        StubClient(hash, [("malware.exe", true)]);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, [hash]);

        result.ShouldRemove.ShouldBeFalse();

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());

        await _fixture.ClientWrapper
            .DidNotReceive()
            .TorrentSetAsync(Arg.Any<TorrentSettings>());
    }

    [Fact]
    public async Task FileWithNullWanted_ExcludedFromTotals()
    {
        const string hash = "null-wanted-hash";
        TransmissionService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        TorrentInfo torrentInfo = new()
        {
            Id = 42,
            HashString = hash,
            Name = "Malware Torrent",
            Status = 4,
            Files =
            [
                new TransmissionTorrentFiles { Name = "no-stats.mkv" },
                new TransmissionTorrentFiles { Name = "malware.exe" },
            ],
            FileStats =
            [
                new TransmissionTorrentFileStats { Wanted = null },
                new TransmissionTorrentFileStats { Wanted = true },
            ],
        };

        _fixture.ClientWrapper
            .TorrentGetAsync(Arg.Any<string[]>(), hash)
            .Returns(new TransmissionTorrents { Torrents = new[] { torrentInfo } });

        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(false);

        BlockFilesResult result = await _fixture.BlockFilesAsync(sut, hash, Array.Empty<string>());

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);

        _fixture.FilenameEvaluator
            .DidNotReceive()
            .IsValid("no-stats.mkv", Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());

        await _fixture.ClientWrapper
            .Received(1)
            .TorrentSetAsync(Arg.Is<TorrentSettings>(s => s.FilesUnwanted!.SequenceEqual(new long[] { 1 })));
    }
}
