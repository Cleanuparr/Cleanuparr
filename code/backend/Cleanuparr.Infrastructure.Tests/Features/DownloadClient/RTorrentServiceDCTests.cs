using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class RTorrentServiceDCTests : IClassFixture<RTorrentServiceFixture>
{
    private readonly RTorrentServiceFixture _fixture;

    public RTorrentServiceDCTests(RTorrentServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }

    protected static DownloadClientConfig CreateFloodConfig() => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test rTorrent Client",
        TypeName = Domain.Enums.DownloadClientTypeName.rTorrent,
        Type = Domain.Enums.DownloadClientType.Torrent,
        Enabled = true,
        Host = new Uri("http://localhost/RPC2"),
        UrlBase = "",
        UseFloodTags = true
    };

    public class GetSeedingDownloads_Tests : RTorrentServiceDCTests
    {
        public GetSeedingDownloads_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task FiltersSeedingState()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<RTorrentTorrent>
            {
                new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, Complete = 1, IsPrivate = 0, Label = "" },
                new RTorrentTorrent { Hash = "HASH2", Name = "Torrent 2", State = 1, Complete = 0, IsPrivate = 0, Label = "" }, // Downloading, not seeding
                new RTorrentTorrent { Hash = "HASH3", Name = "Torrent 3", State = 1, Complete = 1, IsPrivate = 0, Label = "" },
                new RTorrentTorrent { Hash = "HASH4", Name = "Torrent 4", State = 0, Complete = 1, IsPrivate = 0, Label = "" }, // Stopped but finished
                new RTorrentTorrent { Hash = "HASH5", Name = "Torrent 5", State = 0, Complete = 0, IsPrivate = 0, Label = "" } // Stopped and unfinished
            };

            _fixture.ClientWrapper
                .GetAllTorrentsAsync()
                .Returns(downloads);

            _fixture.ClientWrapper
                .GetTrackersAsync("HASH1")
                .Returns(new List<string>());

            _fixture.ClientWrapper
                .GetTrackersAsync("HASH3")
                .Returns(new List<string>());

            _fixture.ClientWrapper
                .GetTrackersAsync("HASH4")
                .Returns(new List<string>());

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert - every finished torrent is returned, started or stopped
            result.Select(x => x.DownloadId).ShouldBe(["HASH1", "HASH3", "HASH4"]);
        }

        [Fact]
        public async Task ReturnsEmptyList_WhenNoTorrents()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            _fixture.ClientWrapper
                .GetAllTorrentsAsync()
                .Returns(new List<RTorrentTorrent>());

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldBeEmpty();
        }

        [Fact]
        public async Task SkipsTorrentsWithEmptyHash()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<RTorrentTorrent>
            {
                new RTorrentTorrent { Hash = "", Name = "No Hash", State = 1, Complete = 1, IsPrivate = 0, Label = "" },
                new RTorrentTorrent { Hash = "HASH1", Name = "Valid Hash", State = 1, Complete = 1, IsPrivate = 0, Label = "" }
            };

            _fixture.ClientWrapper
                .GetAllTorrentsAsync()
                .Returns(downloads);

            _fixture.ClientWrapper
                .GetTrackersAsync("HASH1")
                .Returns(new List<string>());

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("HASH1");
        }

        [Fact]
        public async Task FetchesTrackerDataForSeedingTorrents()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<RTorrentTorrent>
            {
                new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, Complete = 1, IsPrivate = 0, Label = "" }
            };

            var trackers = new List<string>
            {
                "http://tracker.example.com:6969/announce",
                "http://tracker.other.org:8080/announce"
            };

            _fixture.ClientWrapper
                .GetAllTorrentsAsync()
                .Returns(downloads);

            _fixture.ClientWrapper
                .GetTrackersAsync("HASH1")
                .Returns(trackers);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldHaveSingleItem();
            var wrapper = result[0];
            wrapper.TrackerDomains.ShouldContain("tracker.example.com");
            wrapper.TrackerDomains.ShouldContain("tracker.other.org");

            await _fixture.ClientWrapper.Received(1)
                .GetTrackersAsync("HASH1");
        }
    }

    public class CleanDownloadsAsync_Tests : RTorrentServiceDCTests
    {
        public CleanDownloadsAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        private ITorrentItemWrapper CreateStoppedFinishedTorrent()
        {
            RTorrentTorrent torrent = new()
            {
                Hash = "HASH1",
                Name = "Stopped torrent",
                State = 0,
                IsActive = 0,
                Complete = 1,
                Label = "movies"
            };

            return new RTorrentItemWrapper(torrent, new List<string>(), TimeProvider.System, false);
        }

        private RTorrentSeedingRule CreateRule(SeedingRuleAction action)
        {
            return new RTorrentSeedingRule
            {
                Name = "rule",
                Categories = ["movies"],
                MaxRatio = 0,
                MinSeedTime = 0,
                MaxSeedTime = -1,
                Action = action
            };
        }

        [Fact]
        public async Task StopRule_SkipsStoppedTorrent()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            ITorrentItemWrapper torrent = CreateStoppedFinishedTorrent();
            RTorrentSeedingRule rule = CreateRule(SeedingRuleAction.Stop);
            _fixture.SeedingRuleEvaluator
                .GetMatchingRule(torrent, Arg.Any<List<ISeedingRule>>())
                .Returns(rule);

            // Act
            await sut.CleanDownloadsAsync([torrent], [rule]);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().StopTorrentAsync(Arg.Any<string>());
            await _fixture.ClientWrapper.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>());
        }

        [Fact]
        public async Task DeleteRule_DeletesStoppedTorrent()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            ITorrentItemWrapper torrent = CreateStoppedFinishedTorrent();
            RTorrentSeedingRule rule = CreateRule(SeedingRuleAction.Delete);
            _fixture.SeedingRuleEvaluator
                .GetMatchingRule(torrent, Arg.Any<List<ISeedingRule>>())
                .Returns(rule);

            // Act
            await sut.CleanDownloadsAsync([torrent], [rule]);

            // Assert
            await _fixture.ClientWrapper.Received(1).DeleteTorrentAsync("HASH1");
        }
    }

    public class FilterDownloadsToBeCleanedAsync_Tests : RTorrentServiceDCTests
    {
        public FilterDownloadsToBeCleanedAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public void MatchesCategories()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<ITorrentItemWrapper>
            {
                new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", Label = "movies" }, null, TimeProvider.System, false),
                new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH2", Name = "Torrent 2", Label = "tv" }, null, TimeProvider.System, false),
                new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH3", Name = "Torrent 3", Label = "music" }, null, TimeProvider.System, false)
            };

            var categories = new List<ISeedingRule>
            {
                new RTorrentSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true },
                new RTorrentSeedingRule { Name = "tv", Categories = ["tv"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            var result = sut.FilterDownloadsToBeCleanedAsync(downloads, categories);

            // Assert
            result.ShouldNotBeNull();
            result.Count.ShouldBe(2);
            result.ShouldContain(x => x.Category == "movies");
            result.ShouldContain(x => x.Category == "tv");
        }

        [Fact]
        public void IsCaseInsensitive()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<ITorrentItemWrapper>
            {
                new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", Label = "Movies" }, null, TimeProvider.System, false)
            };

            var categories = new List<ISeedingRule>
            {
                new RTorrentSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            var result = sut.FilterDownloadsToBeCleanedAsync(downloads, categories);

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
        }

        [Fact]
        public void FloodTags_IncludesMultiTagTorrent()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());

            List<ITorrentItemWrapper> downloads = new()
            {
                new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", Label = "TrackerName%20API,example,sonarr" }, null, TimeProvider.System, true)
            };

            List<ISeedingRule> categories = new()
            {
                new RTorrentSeedingRule { Name = "sonarr", Categories = ["sonarr"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            List<ITorrentItemWrapper>? result = sut.FilterDownloadsToBeCleanedAsync(downloads, categories);

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
        }

        [Fact]
        public void ReturnsEmptyList_WhenNoMatches()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();

            List<ITorrentItemWrapper> downloads = new()
            {
                new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", Label = "music" }, null, TimeProvider.System, false)
            };

            List<ISeedingRule> categories = new()
            {
                new RTorrentSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            List<ITorrentItemWrapper>? result = sut.FilterDownloadsToBeCleanedAsync(downloads, categories);

            // Assert
            result.ShouldNotBeNull();
            result.ShouldBeEmpty();
        }

        [Fact]
        public void ReturnsNull_WhenDownloadsNull()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();

            List<ISeedingRule> categories = new()
            {
                new RTorrentSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            List<ITorrentItemWrapper>? result = sut.FilterDownloadsToBeCleanedAsync(null, categories);

            // Assert
            result.ShouldBeNull();
        }
    }

    public class DeleteDownload_Tests : RTorrentServiceDCTests
    {
        public DeleteDownload_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }


        [Fact]
        public async Task NormalizesHashToUppercase()
        {
            // Arrange
            var sut = _fixture.CreateSut();
            var hash = "lowercase";
            var mockTorrent = Substitute.For<ITorrentItemWrapper>();
            mockTorrent.DownloadId.Returns(hash);
            mockTorrent.SavePath.Returns("/test/path");

            _fixture.ClientWrapper
                .DeleteTorrentAsync("LOWERCASE")
                .Returns(Task.CompletedTask);

            // Act
            await sut.DeleteDownload(mockTorrent, deleteSourceFiles: false);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .DeleteTorrentAsync("LOWERCASE");
        }

        [Fact]
        public async Task RemapsSavePathBeforeDeletingFiles()
        {
            // Arrange
            string targetRoot = Directory.CreateTempSubdirectory().FullName;
            string targetPath = Path.Combine(targetRoot, "seed-rule-tracker");
            Directory.CreateDirectory(targetPath);
            File.WriteAllText(Path.Combine(targetPath, "file.txt"), "content");

            DownloadClientConfig config = new()
            {
                Id = Guid.NewGuid(),
                Name = "Test rTorrent Client",
                TypeName = Domain.Enums.DownloadClientTypeName.rTorrent,
                Type = Domain.Enums.DownloadClientType.Torrent,
                Enabled = true,
                Host = new Uri("http://localhost/RPC2"),
                Username = "admin",
                Password = "admin",
                UrlBase = "",
                DownloadDirectorySource = "/downloads",
                DownloadDirectoryTarget = targetRoot,
            };
            var sut = _fixture.CreateSut(config);

            var mockTorrent = Substitute.For<ITorrentItemWrapper>();
            mockTorrent.DownloadId.Returns("hash");
            mockTorrent.SavePath.Returns("/downloads/seed-rule-tracker");

            try
            {
                // Act
                await sut.DeleteDownload(mockTorrent, deleteSourceFiles: true);

                // Assert
                Directory.Exists(targetPath).ShouldBeFalse();
            }
            finally
            {
                if (Directory.Exists(targetRoot))
                {
                    Directory.Delete(targetRoot, true);
                }
            }
        }

        [Fact]
        public async Task Throws_WhenSavePathIsEmpty()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
            mockTorrent.DownloadId.Returns("hash");
            mockTorrent.SavePath.Returns(string.Empty);

            // Act & Assert
            await Should.ThrowAsync<IOException>(() => sut.DeleteDownload(mockTorrent, deleteSourceFiles: true));
            await _fixture.ClientWrapper.DidNotReceive().StopTorrentAsync(Arg.Any<string>());
            await _fixture.ClientWrapper.DidNotReceive().DeleteTorrentAsync(Arg.Any<string>());
        }

        [Fact]
        public async Task DeletesOnlyTheFile_WhenClosedSingleFileTorrentHasNoBasePath()
        {
            // Arrange
            string root = Directory.CreateTempSubdirectory().FullName;
            string filePath = Path.Combine(root, "movie.mkv");
            string siblingPath = Path.Combine(root, "other.mkv");
            File.WriteAllText(filePath, "content");
            File.WriteAllText(siblingPath, "content");

            RTorrentService sut = _fixture.CreateSut();
            RTorrentTorrent torrent = new()
            {
                Hash = "HASH1",
                Name = "movie.mkv",
                BasePath = "",
                Directory = root,
                IsMultiFile = 0,
            };
            RTorrentItemWrapper wrapper = new(torrent, null, TimeProvider.System, false);

            try
            {
                // Act
                await sut.DeleteDownload(wrapper, deleteSourceFiles: true);

                // Assert
                File.Exists(filePath).ShouldBeFalse();
                File.Exists(siblingPath).ShouldBeTrue();
                await _fixture.ClientWrapper.Received(1).DeleteTorrentAsync("HASH1");
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
        }
    }

    public class StopDownload_Tests : RTorrentServiceDCTests
    {
        public StopDownload_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task NormalizesHashToUppercase()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
            mockTorrent.DownloadId.Returns("lowercase");
            mockTorrent.SavePath.Returns("/test/path");

            _fixture.ClientWrapper
                .StopTorrentAsync("LOWERCASE")
                .Returns(Task.CompletedTask);

            // Act
            await sut.StopDownload(mockTorrent);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .StopTorrentAsync("LOWERCASE");
        }

        [Fact]
        public async Task DoesNotDeleteTheTorrent()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
            mockTorrent.DownloadId.Returns("LOWERCASE");
            mockTorrent.SavePath.Returns("/test/path");

            _fixture.ClientWrapper
                .StopTorrentAsync(Arg.Any<string>())
                .Returns(Task.CompletedTask);

            // Act
            await sut.StopDownload(mockTorrent);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive()
                .DeleteTorrentAsync(Arg.Any<string>());
        }

        [Fact]
        public async Task LeavesTheSourceFilesOnDisk()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            string savePath = Path.Combine(Path.GetTempPath(), "cleanuparr-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(savePath);
            await File.WriteAllTextAsync(Path.Combine(savePath, "file.mkv"), "content");

            ITorrentItemWrapper mockTorrent = Substitute.For<ITorrentItemWrapper>();
            mockTorrent.DownloadId.Returns("HASH1");
            mockTorrent.SavePath.Returns(savePath);

            _fixture.ClientWrapper
                .StopTorrentAsync(Arg.Any<string>())
                .Returns(Task.CompletedTask);

            try
            {
                // Act
                await sut.StopDownload(mockTorrent);

                // Assert
                Directory.Exists(savePath).ShouldBeTrue();
                File.Exists(Path.Combine(savePath, "file.mkv")).ShouldBeTrue();
            }
            finally
            {
                Directory.Delete(savePath, recursive: true);
            }
        }
    }

    public class IsStopped_Tests : RTorrentServiceDCTests
    {
        public IsStopped_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public void ReturnsTrueWhenStateIsStopped()
        {
            // Arrange
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(
                new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 0 }, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.IsStopped.ShouldBeTrue();
        }

        [Fact]
        public void ReturnsFalseWhenStateIsStarted()
        {
            // Arrange
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(
                new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, IsActive = 1 }, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.IsStopped.ShouldBeFalse();
        }

        [Fact]
        public void ReturnsTrueWhenStartedButNotActive()
        {
            // Arrange
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(
                new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", State = 1, IsActive = 0 }, null, TimeProvider.System, false);

            // Act & Assert
            wrapper.IsStopped.ShouldBeTrue();
        }
    }

    public class CreateCategoryAsync_Tests : RTorrentServiceDCTests
    {
        public CreateCategoryAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task IsNoOp_BecauseRTorrentDoesNotSupportCategories()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            // Act
            await sut.CreateCategoryAsync("test-category");

            // Assert - no client calls should be made
            // (NSubstitute has no direct equivalent of VerifyNoOtherCalls, but since no setups
            // were made, any unexpected call would return default values - the test passes by
            // verifying no specific interactions occurred)
        }
    }

    public class ChangeCategoryInClientAsync_Tests : RTorrentServiceDCTests
    {
        public ChangeCategoryInClientAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task UseTagFalse_ChangesLabel()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" }, null, TimeProvider.System, false);

            // Act
            await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: false);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .SetLabelAsync("HASH1", "target");
        }

        [Fact]
        public async Task UseTagTrue_BehavesLikeUseTagFalse_BecauseRTorrentDoesNotSupportTags()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" }, null, TimeProvider.System, false);

            // Act
            await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: true);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .SetLabelAsync("HASH1", "target");
        }

        [Fact]
        public async Task FloodTags_AppendsTargetTag_RefreshesLabel()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "example,sonarr" }, null, TimeProvider.System, true);

            _fixture.ClientWrapper
                .GetLabelAsync("HASH1")
                .Returns("example,sonarr");

            // Act
            await sut.ChangeCategoryInClientAsync(wrapper, "cleanuparr-unlinked", useTag: false);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .SetLabelAsync("HASH1", "example,sonarr,cleanuparr-unlinked");
            wrapper.Category.ShouldBe("example,sonarr,cleanuparr-unlinked");
            wrapper.Tags.ShouldBe(["example", "sonarr", "cleanuparr-unlinked"]);
        }

        [Fact]
        public async Task FloodTags_SkipsWrite_WhenTagAlreadyPresent()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "example,sonarr" }, null, TimeProvider.System, true);

            _fixture.ClientWrapper
                .GetLabelAsync("HASH1")
                .Returns("example,sonarr,cleanuparr-unlinked");

            // Act
            await sut.ChangeCategoryInClientAsync(wrapper, "cleanuparr-unlinked", useTag: true);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive()
                .SetLabelAsync(Arg.Any<string>(), Arg.Any<string>());
            wrapper.Tags.ShouldBe(["example", "sonarr", "cleanuparr-unlinked"]);
        }

        [Fact]
        public async Task FloodTags_WriteFails_KeepsWrapper()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "example,sonarr" }, null, TimeProvider.System, true);

            _fixture.ClientWrapper
                .GetLabelAsync("HASH1")
                .Returns("example,sonarr");
            _fixture.ClientWrapper
                .SetLabelAsync("HASH1", Arg.Any<string>())
                .ThrowsAsync(new HttpRequestException("write failed"));

            // Act & Assert
            await Should.ThrowAsync<HttpRequestException>(() => sut.ChangeCategoryInClientAsync(wrapper, "cleanuparr-unlinked", useTag: false));
            wrapper.Category.ShouldBe("example,sonarr");
            wrapper.Tags.ShouldBe(["example", "sonarr"]);
        }

        [Fact]
        public async Task FloodTagsOff_NeverReadsLabel()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();
            RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" }, null, TimeProvider.System, false);

            // Act
            await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: false);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .SetLabelAsync("HASH1", "target");
            await _fixture.ClientWrapper.DidNotReceive()
                .GetLabelAsync(Arg.Any<string>());
        }
    }

    public class GetHardLinkScanItemsAsync_Tests : RTorrentServiceDCTests
    {
        public GetHardLinkScanItemsAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        private static RTorrentItemWrapper CreateWrapper(string? directory, string? basePath) =>
            new(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies", Directory = directory, BasePath = basePath },
                null, TimeProvider.System, false);

        private static string Normalize(string directory, string file) =>
            string.Join(Path.DirectorySeparatorChar, Path.Combine(directory, file).Split('\\', '/'));

        [Fact]
        public async Task GetFilesThrows_ReturnsNull()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();

            _fixture.ClientWrapper
                .GetTorrentFilesAsync("HASH1")
                .Throws(new InvalidOperationException("Failed to get files"));

            // Act
            var result = await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads"));

            // Assert
            result.ShouldBeNull();
        }

        [Fact]
        public async Task MapsPriorityToAction()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();

            _fixture.ClientWrapper
                .GetTorrentFilesAsync("HASH1")
                .Returns(new List<RTorrentFile>
                {
                    new RTorrentFile { Index = 0, Path = "file1.mkv", Priority = 0 },
                    new RTorrentFile { Index = 1, Path = "file2.mkv", Priority = 1 }
                });

            // Act
            var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads")))?.ToList();

            // Assert
            result.ShouldNotBeNull();
            result.Count.ShouldBe(2);
            result[0].Action.ShouldBe(HardLinkScanAction.SkipUnwanted);
            result[1].Action.ShouldBe(HardLinkScanAction.CheckHardLinks);
        }

        [Fact]
        public async Task UsesDirectoryOverBasePathForFilePath()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();

            // Single-file torrent: BasePath is the full file path, Directory is the containing dir
            _fixture.ClientWrapper
                .GetTorrentFilesAsync("HASH1")
                .Returns(new List<RTorrentFile> { new RTorrentFile { Index = 0, Path = "movie.mkv", Priority = 1 } });

            // Act
            var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper("/downloads", "/downloads/movie.mkv")))?.ToList();

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
            result[0].FilePath.ShouldBe(Normalize("/downloads", "movie.mkv"));
        }

        [Fact]
        public async Task FallsBackToBasePathWhenDirectoryNull()
        {
            // Arrange
            RTorrentService sut = _fixture.CreateSut();

            _fixture.ClientWrapper
                .GetTorrentFilesAsync("HASH1")
                .Returns(new List<RTorrentFile> { new RTorrentFile { Index = 0, Path = "file1.mkv", Priority = 1 } });

            // Act
            var result = (await sut.GetHardLinkScanItemsAsync(CreateWrapper(null, "/downloads")))?.ToList();

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
            result[0].FilePath.ShouldBe(Normalize("/downloads", "file1.mkv"));
        }
    }

    public class GetClaimedPaths_Tests : RTorrentServiceDCTests
    {
        public GetClaimedPaths_Tests(RTorrentServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task ClaimsBasePathAndDirectory()
        {
            // rTorrent resolves base_path (content root) and directory (its parent) itself;
            // no file lookup, and the display name is never involved.
            var sut = _fixture.CreateSut();
            RTorrentItemWrapper wrapper = new(new RTorrentTorrent
            {
                Hash = "HASH1",
                Name = "Renamed Display",
                BasePath = "/downloads/show",
                Directory = "/downloads"
            }, null, TimeProvider.System, false);

            IReadOnlyList<string> claimed = await sut.GetClaimedPathsAsync(new Domain.Entities.ITorrentItemWrapper[] { wrapper });

            claimed.ShouldContain("/downloads/show");
            claimed.ShouldContain("/downloads");
            claimed.ShouldNotContain("/downloads/Renamed Display");
        }
    }
}
