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

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class TransmissionServiceTests : IClassFixture<TransmissionServiceFixture>
{
    private readonly TransmissionServiceFixture _fixture;

    public TransmissionServiceTests(TransmissionServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }

    public class FindQueueItemAsync_BasicScenarios : TransmissionServiceTests
    {
        public FindQueueItemAsync_BasicScenarios(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task TorrentNotFound_ReturnsEmptyResult()
        {
            const string hash = "nonexistent";
            var sut = _fixture.CreateSut();

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns((TransmissionTorrents?)null);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
            lookup.ShouldBeOfType<DecidedLookup>();
            DownloadCheckResult result = lookup.Result;

            result.Found.ShouldBeFalse();
            result.ShouldRemove.ShouldBeFalse();
            result.DeleteReason.ShouldBe(DeleteReason.None);
        }

        [Fact]
        public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPrivate()
        {
            const string hash = "test-hash";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = true,
                FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
            DownloadCheckResult result = lookup.Result;

            result.Found.ShouldBeTrue();
            result.IsPrivate.ShouldBeTrue();
        }

        [Fact]
        public async Task TorrentFound_SetsIsPrivateCorrectly_WhenPublic()
        {
            const string hash = "test-hash";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = false,
                FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
            DownloadCheckResult result = lookup.Result;

            result.Found.ShouldBeTrue();
            result.IsPrivate.ShouldBeFalse();
        }
    }

    public class FindQueueItemAsync_AllFilesSkippedScenarios : TransmissionServiceTests
    {
        public FindQueueItemAsync_AllFilesSkippedScenarios(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task AllFilesUnwanted_DeletesFromClient()
        {
            const string hash = "test-hash";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = false,
                FileStats = new[]
                {
                    new TransmissionTorrentFileStats { Wanted = false },
                    new TransmissionTorrentFileStats { Wanted = false }
                }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
            lookup.ShouldBeOfType<DecidedLookup>();
            DownloadCheckResult result = lookup.Result;

            result.ShouldRemove.ShouldBeTrue();
            result.DeleteReason.ShouldBe(DeleteReason.AllFilesSkipped);
            result.DeleteFromClient.ShouldBeTrue();
        }

        [Fact]
        public async Task SomeFilesWanted_DoesNotRemove()
        {
            const string hash = "test-hash";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = false,
                RateDownload = 1000,
                FileStats = new[]
                {
                    new TransmissionTorrentFileStats { Wanted = false },
                    new TransmissionTorrentFileStats { Wanted = true }
                }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
            lookup.ShouldBeOfType<EvaluateLookup>();
            DownloadCheckResult result = lookup.Result;

            result.ShouldRemove.ShouldBeFalse();
        }
    }

    public class FindQueueItemAsync_IgnoredDownloadScenarios : TransmissionServiceTests
    {
        public FindQueueItemAsync_IgnoredDownloadScenarios(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task TorrentIgnoredByHash_ReturnsEmptyResult()
        {
            const string hash = "test-hash";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = false,
                FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { hash });
            lookup.ShouldBeOfType<DecidedLookup>();
            DownloadCheckResult result = lookup.Result;

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeFalse();
            _fixture.Logger.HasLogContainingAtLeastOnce(LogLevel.Information, "download is ignored").ShouldBeTrue();
        }

        [Fact]
        public async Task TorrentIgnoredByCategory_ReturnsEmptyResult()
        {
            const string hash = "test-hash";
            const string category = "test-category";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = false,
                DownloadDir = $"/downloads/{category}",
                FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, new[] { category });
            DownloadCheckResult result = lookup.Result;

            lookup.ShouldBeOfType<DecidedLookup>();
            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeFalse();
        }

    }

    public class FindQueueItemAsync_MissingFileStatsScenarios : TransmissionServiceTests
    {
        public FindQueueItemAsync_MissingFileStatsScenarios(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task FilesWithMissingWantedStatus_DoesNotRemove()
        {
            const string hash = "test-hash";
            var sut = _fixture.CreateSut();

            var torrentInfo = new TorrentInfo
            {
                Id = 1,
                HashString = hash,
                Name = "Test Torrent",
                Status = 4,
                IsPrivate = false,
                RateDownload = 1000,
                FileStats = new[]
                {
                    new TransmissionTorrentFileStats { Wanted = null },
                    new TransmissionTorrentFileStats { Wanted = false }
                }
            };

            var torrents = new TransmissionTorrents
            {
                Torrents = new[] { torrentInfo }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), hash)
                .Returns(torrents);

            QueueItemLookup lookup = await sut.FindQueueItemAsync(hash, Array.Empty<string>());
            lookup.ShouldBeOfType<EvaluateLookup>();
            DownloadCheckResult result = lookup.Result;

            result.ShouldRemove.ShouldBeFalse();
        }
    }

    public class AltSpeedScenarios : TransmissionServiceTests
    {
        public AltSpeedScenarios(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task IsAltSpeedLimitActiveAsync_ReportsTheSessionStateAndCachesIt()
        {
            TransmissionService sut = _fixture.CreateSut();
            _fixture.ClientWrapper
                .GetSessionInformationAsync()
                .Returns(new SessionInfo { AlternativeSpeedEnabled = true });

            bool first = await sut.IsAltSpeedLimitActiveAsync();
            bool second = await sut.IsAltSpeedLimitActiveAsync();

            first.ShouldBeTrue();
            second.ShouldBeTrue();
            await _fixture.ClientWrapper.Received(1).GetSessionInformationAsync();
        }

        [Fact]
        public async Task IsAltSpeedLimitActiveAsync_ClientThrows_Rethrows()
        {
            TransmissionService sut = _fixture.CreateSut();
            _fixture.ClientWrapper
                .GetSessionInformationAsync()
                .ThrowsAsync(new InvalidOperationException("unreachable"));

            await Should.ThrowAsync<InvalidOperationException>(() => sut.IsAltSpeedLimitActiveAsync());
        }
    }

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
}
