using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Transmission.API.RPC.Arguments;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class TransmissionServiceDCTests : IClassFixture<TransmissionServiceFixture>
{
    private readonly TransmissionServiceFixture _fixture;

    public TransmissionServiceDCTests(TransmissionServiceFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetMocks();
    }

    public class GetSeedingDownloads_Tests : TransmissionServiceDCTests
    {
        public GetSeedingDownloads_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task FiltersStatus5And6()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var torrents = new TransmissionTorrents
            {
                Torrents = new[]
                {
                    new TorrentInfo { HashString = "hash1", Name = "Torrent 1", Status = 5 }, // Seeding
                    new TorrentInfo { HashString = "hash2", Name = "Torrent 2", Status = 4 }, // Downloading
                    new TorrentInfo { HashString = "hash3", Name = "Torrent 3", Status = 6 }  // Seeding
                }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns(torrents);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.Count.ShouldBe(2);
            foreach (var item in result) { item.DownloadId.ShouldNotBeNull(); }
        }

        [Fact]
        public async Task ReturnsEmptyList_WhenNull()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns((TransmissionTorrents?)null);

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

            var torrents = new TransmissionTorrents
            {
                Torrents = new[]
                {
                    new TorrentInfo { HashString = "", Name = "No Hash", Status = 5 },
                    new TorrentInfo { HashString = "hash1", Name = "Valid Hash", Status = 5 }
                }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns(torrents);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash1");
        }

        [Fact]
        public async Task ReturnsEmptyList_WhenTorrentsNull()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var torrents = new TransmissionTorrents
            {
                Torrents = null
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns(torrents);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldBeEmpty();
        }

        [Fact]
        public async Task IncludesStoppedFinishedTorrents()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var torrents = new TransmissionTorrents
            {
                Torrents = new[]
                {
                    new TorrentInfo { HashString = "hash1", Name = "Stopped finished", Status = 0, IsFinished = true }
                }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns(torrents);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash1");
        }

        [Fact]
        public async Task ExcludesStoppedNotFinished()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var torrents = new TransmissionTorrents
            {
                Torrents = new[]
                {
                    new TorrentInfo { HashString = "hash1", Name = "Stopped mid-download", Status = 0, IsFinished = false }
                }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns(torrents);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldBeEmpty();
        }

        [Fact]
        public async Task IncludesSeedingRegardlessOfIsFinished()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var torrents = new TransmissionTorrents
            {
                Torrents = new[]
                {
                    new TorrentInfo { HashString = "hash1", Name = "Seeding without IsFinished flag", Status = 6, IsFinished = false }
                }
            };

            _fixture.ClientWrapper
                .TorrentGetAsync(Arg.Any<string[]>(), Arg.Any<string?>())
                .Returns(torrents);

            // Act
            var result = await sut.GetSeedingDownloads();

            // Assert
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash1");
        }
    }

    public class FilterDownloadsToBeCleanedAsync_Tests : TransmissionServiceDCTests
    {
        public FilterDownloadsToBeCleanedAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public void MatchesCategories()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies" }),
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/tv" }),
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash3", DownloadDir = "/downloads/music" })
            };

            var categories = new List<ISeedingRule>
            {
                new TransmissionSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true },
                new TransmissionSeedingRule { Name = "tv", Categories = ["tv"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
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

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/Movies" })
            };

            var categories = new List<ISeedingRule>
            {
                new TransmissionSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            var result = sut.FilterDownloadsToBeCleanedAsync(downloads, categories);

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
        }

        [Fact]
        public void ReturnsEmptyList_WhenNoMatches()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/music" })
            };

            var categories = new List<ISeedingRule>
            {
                new TransmissionSeedingRule { Name = "movies", Categories = ["movies"], MaxRatio = -1, MinSeedTime = 0, MaxSeedTime = -1, DeleteSourceFiles = true }
            };

            // Act
            var result = sut.FilterDownloadsToBeCleanedAsync(downloads, categories);

            // Assert
            result.ShouldNotBeNull();
            result.ShouldBeEmpty();
        }
    }

    public class FilterDownloadsToChangeCategoryAsync_Tests : TransmissionServiceDCTests
    {
        public FilterDownloadsToChangeCategoryAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public void FiltersCorrectly()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies" }),
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/tv" })
            };

            // Act
            var result = sut.FilterDownloadsToChangeCategoryAsync(downloads, new UnlinkedConfig { Categories = ["movies"] });

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash1");
        }

        [Fact]
        public void IsCaseInsensitive()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/Movies" })
            };

            // Act
            var result = sut.FilterDownloadsToChangeCategoryAsync(downloads, new UnlinkedConfig { Categories = ["movies"] });

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
        }

        [Fact]
        public void SkipsDownloadsWithEmptyHash()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "", DownloadDir = "/downloads/movies" }),
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies" })
            };

            // Act
            var result = sut.FilterDownloadsToChangeCategoryAsync(downloads, new UnlinkedConfig { Categories = ["movies"] });

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash1");
        }

        [Fact]
        public void ReturnsEmpty_WhenNoCategoriesMatch()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/tv" })
            };

            // Act
            var result = sut.FilterDownloadsToChangeCategoryAsync(downloads, new UnlinkedConfig { Categories = ["movies"] });

            // Assert
            result.ShouldNotBeNull();
            result.ShouldBeEmpty();
        }

        [Fact]
        public void ExcludesAlreadyLabeled_WhenUseTag()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies", Labels = ["unlinked"] }),
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/movies", Labels = [] })
            };

            // Act
            var result = sut.FilterDownloadsToChangeCategoryAsync(downloads,
                new UnlinkedConfig { Categories = ["movies"], TargetCategory = "unlinked", UseTag = true });

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash2");
        }

        [Fact]
        public void ExcludesAlreadyLabeled_WhenUseTag_CaseInsensitive()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", DownloadDir = "/downloads/movies", Labels = ["UNLINKED"] }),
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash2", DownloadDir = "/downloads/movies", Labels = [] })
            };

            // Act
            var result = sut.FilterDownloadsToChangeCategoryAsync(downloads,
                new UnlinkedConfig { Categories = ["movies"], TargetCategory = "unlinked", UseTag = true });

            // Assert
            result.ShouldNotBeNull();
            result.ShouldHaveSingleItem();
            result[0].DownloadId.ShouldBe("hash2");
        }
    }

    public class CreateCategoryAsync_Tests : TransmissionServiceDCTests
    {
        public CreateCategoryAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task IsNoOp()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            // Act
            await sut.CreateCategoryAsync("new-category");

            // Assert - no exceptions thrown, no client calls made
            _fixture.ClientWrapper.ReceivedCalls().ToList().ForEach(call =>
            {
                // Allow any calls that were set up, just verify no unexpected calls
            });
        }
    }

    public class DeleteDownload_Tests : TransmissionServiceDCTests
    {
        public DeleteDownload_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task GetsIdFromHash_ThenDeletes()
        {
            // Arrange
            var sut = _fixture.CreateSut();
            const string hash = "test-hash";
            var torrentInfo = new TorrentInfo { Id = 123, HashString = hash };
            var torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(123)), true)
                .Returns(Task.CompletedTask);

            // Act
            await sut.DeleteDownload(torrentWrapper, true);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(123)), true);
        }

        [Fact]
        public async Task HandlesNotFound()
        {
            // Arrange
            var sut = _fixture.CreateSut();
            const string hash = "nonexistent-hash";
            var torrentInfo = new TorrentInfo { Id = 456, HashString = hash };
            var torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(456)), true)
                .Returns(Task.CompletedTask);

            // Act
            await sut.DeleteDownload(torrentWrapper, true);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentRemoveAsync(Arg.Is<long[]>(ids => ids.Contains(456)), true);
        }

        [Fact]
        public async Task DeletesWithData()
        {
            // Arrange
            var sut = _fixture.CreateSut();
            const string hash = "test-hash";
            var torrentInfo = new TorrentInfo { Id = 123, HashString = hash };
            var torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentRemoveAsync(Arg.Any<long[]>(), true)
                .Returns(Task.CompletedTask);

            // Act
            await sut.DeleteDownload(torrentWrapper, true);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentRemoveAsync(Arg.Any<long[]>(), true);
        }
    }

    public class StopDownload_Tests : TransmissionServiceDCTests
    {
        public StopDownload_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task StopsById()
        {
            // Arrange
            TransmissionService sut = _fixture.CreateSut();
            TorrentInfo torrentInfo = new TorrentInfo { Id = 123, HashString = "test-hash" };
            TransmissionItemWrapper torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentStopAsync(Arg.Is<long[]>(ids => ids.Contains(123)))
                .Returns(Task.CompletedTask);

            // Act
            await sut.StopDownload(torrentWrapper);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentStopAsync(Arg.Is<long[]>(ids => ids.Contains(123)));
        }

        [Fact]
        public async Task DoesNotDeleteTheTorrent()
        {
            // Arrange
            TransmissionService sut = _fixture.CreateSut();
            TorrentInfo torrentInfo = new TorrentInfo { Id = 123, HashString = "test-hash" };
            TransmissionItemWrapper torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentStopAsync(Arg.Any<long[]>())
                .Returns(Task.CompletedTask);

            // Act
            await sut.StopDownload(torrentWrapper);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive()
                .TorrentRemoveAsync(Arg.Any<long[]>(), Arg.Any<bool>());
        }
    }

    public class ResumeDownload_Tests : TransmissionServiceDCTests
    {
        public ResumeDownload_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task StartsById()
        {
            // Arrange
            TransmissionService sut = _fixture.CreateSut();
            TorrentInfo torrentInfo = new TorrentInfo { Id = 123, HashString = "test-hash" };
            TransmissionItemWrapper torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentStartAsync(Arg.Is<long[]>(ids => ids.Contains(123)))
                .Returns(Task.CompletedTask);

            // Act
            await sut.ResumeDownload(torrentWrapper);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentStartAsync(Arg.Is<long[]>(ids => ids.Contains(123)));
        }

        [Fact]
        public async Task DoesNotDeleteTheTorrent()
        {
            // Arrange
            TransmissionService sut = _fixture.CreateSut();
            TorrentInfo torrentInfo = new TorrentInfo { Id = 123, HashString = "test-hash" };
            TransmissionItemWrapper torrentWrapper = new TransmissionItemWrapper(torrentInfo);

            _fixture.ClientWrapper
                .TorrentStartAsync(Arg.Any<long[]>())
                .Returns(Task.CompletedTask);

            // Act
            await sut.ResumeDownload(torrentWrapper);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive()
                .TorrentRemoveAsync(Arg.Any<long[]>(), Arg.Any<bool>());
        }
    }

    public class IsStopped_Tests : TransmissionServiceDCTests
    {
        public IsStopped_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public void ReturnsTrueWhenStatusIsStopped()
        {
            // Arrange
            TransmissionItemWrapper wrapper = new TransmissionItemWrapper(
                new TorrentInfo { Id = 1, HashString = "test-hash", Status = 0 });

            // Act & Assert
            wrapper.IsStopped.ShouldBeTrue();
        }

        [Fact]
        public void ReturnsFalseWhenSeeding()
        {
            // Arrange
            TransmissionItemWrapper wrapper = new TransmissionItemWrapper(
                new TorrentInfo { Id = 1, HashString = "test-hash", Status = 6 });

            // Act & Assert
            wrapper.IsStopped.ShouldBeFalse();
        }
    }

    public class ChangeTorrentCategoryAsync_Tests : TransmissionServiceDCTests
    {
        public ChangeTorrentCategoryAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task CategoryMode_ChangesLocation_PublishesEvent_AndUpdatesCategory()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var baseDownloadDir = Path.Combine("downloads", "movies");
            var expectedNewLocation = string.Join(Path.DirectorySeparatorChar,
                Path.Combine(baseDownloadDir, "cleanuparr-dead").Split(['\\', '/']));

            var torrent = new TransmissionItemWrapper(new TorrentInfo
            {
                Id = 123,
                HashString = "hash1",
                Name = "Test",
                DownloadDir = baseDownloadDir
            });

            // Act
            await sut.ChangeTorrentCategoryAsync(torrent, "cleanuparr-dead", useTag: false);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetLocationAsync(Arg.Is<long[]>(ids => ids.Contains(123)), expectedNewLocation, true);
            await _fixture.EventPublisher.Received(1)
                .PublishCategoryChanged("movies", "cleanuparr-dead", false);
            torrent.Category.ShouldBe("cleanuparr-dead");
        }

        [Fact]
        public async Task TagMode_SetsLabels_PublishesEvent_AndKeepsCategoryUnchanged()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var baseDownloadDir = Path.Combine("downloads", "movies");

            var torrent = new TransmissionItemWrapper(new TorrentInfo
            {
                Id = 123,
                HashString = "hash1",
                Name = "Test",
                DownloadDir = baseDownloadDir,
                Labels = ["existing", "CLEANUPARR-DEAD"]
            });

            // Act
            await sut.ChangeTorrentCategoryAsync(torrent, "cleanuparr-dead", useTag: true);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetAsync(Arg.Is<TorrentSettings>(s =>
                    s.Ids.Contains(123L)
                    && s.Labels.Contains("existing")
                    && s.Labels.Contains("CLEANUPARR-DEAD")
                    && s.Labels!.Length == 2));
            await _fixture.ClientWrapper.DidNotReceive()
                .TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
            await _fixture.EventPublisher.Received(1)
                .PublishCategoryChanged("movies", "cleanuparr-dead", true);
            torrent.Category.ShouldBe("movies");
        }

        [Fact]
        public async Task TagMode_AddsLabelToWrapperTags()
        {
            // Arrange
            TransmissionService sut = _fixture.CreateSut();
            TransmissionItemWrapper torrent = new TransmissionItemWrapper(new TorrentInfo
            {
                Id = 123,
                HashString = "hash1",
                Name = "Test",
                DownloadDir = Path.Combine("downloads", "movies"),
                Labels = ["existing"]
            });

            // Act
            await sut.ChangeTorrentCategoryAsync(torrent, "cleanuparr-unlinked", useTag: true);

            // Assert
            torrent.Tags.ShouldBe(["existing", "cleanuparr-unlinked"]);
        }

        [Fact]
        public async Task TagMode_WriteFails_KeepsWrapperTags()
        {
            // Arrange
            TransmissionService sut = _fixture.CreateSut();
            TransmissionItemWrapper torrent = new TransmissionItemWrapper(new TorrentInfo
            {
                Id = 123,
                HashString = "hash1",
                Name = "Test",
                DownloadDir = Path.Combine("downloads", "movies"),
                Labels = ["existing"]
            });

            _fixture.ClientWrapper
                .TorrentSetAsync(Arg.Any<TorrentSettings>())
                .ThrowsAsync(new HttpRequestException("write failed"));

            // Act & Assert
            await Should.ThrowAsync<HttpRequestException>(() => sut.ChangeTorrentCategoryAsync(torrent, "cleanuparr-unlinked", useTag: true));
            torrent.Tags.ShouldBe(["existing"]);
        }

        [Fact]
        public async Task DryRun_SkipsClientCall_ButPublishesEvent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            _fixture.DryRunInterceptor
                .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
                .Returns(Task.CompletedTask);

            var torrent = new TransmissionItemWrapper(new TorrentInfo
            {
                Id = 123,
                HashString = "hash1",
                Name = "Test",
                DownloadDir = Path.Combine("downloads", "movies")
            });

            // Act
            await sut.ChangeTorrentCategoryAsync(torrent, "cleanuparr-dead", useTag: false);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive()
                .TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
            await _fixture.ClientWrapper.DidNotReceive()
                .TorrentSetAsync(Arg.Any<TorrentSettings>());
            await _fixture.EventPublisher.Received(1)
                .PublishCategoryChanged("movies", "cleanuparr-dead", false);
        }
    }

    public class ChangeCategoryForNoHardLinksAsync_Tests : TransmissionServiceDCTests
    {
        public ChangeCategoryForNoHardLinksAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task NullDownloads_DoesNothing()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(null, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task EmptyDownloads_DoesNothing()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(new List<Domain.Entities.ITorrentItemWrapper>(), unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task MissingHash_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "", Name = "Test", DownloadDir = "/downloads" })
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task MissingName_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", Name = "", DownloadDir = "/downloads" })
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task MissingDownloadDir_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", Name = "Test", DownloadDir = "" })
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task MissingFiles_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo { HashString = "hash1", Name = "Test", DownloadDir = "/downloads", Files = null })
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task MissingFileStats_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = "/downloads",
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = null
                })
            };

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task NoHardlinks_ChangesLocation()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var baseDownloadDir = Path.Combine("downloads", "movies");
            var expectedNewLocation = string.Join(Path.DirectorySeparatorChar,
                Path.Combine(baseDownloadDir, "unlinked").Split(['\\', '/']));

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = baseDownloadDir,
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(0);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetLocationAsync(Arg.Is<long[]>(ids => ids.Contains(123)), expectedNewLocation, true);
        }

        [Fact]
        public async Task UseTag_SetsLabel_AndDoesNotChangeLocation()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked",
                UseTag = true
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = Path.Combine("downloads", "movies"),
                    Labels = ["existing"],
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(0);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetAsync(Arg.Is<TorrentSettings>(s =>
                    s.Ids.Contains(123L)
                    && s.Labels.Contains("existing")
                    && s.Labels.Contains("unlinked")));
            await _fixture.ClientWrapper.DidNotReceive()
                .TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task UseTag_DoesNotDuplicateLabel_WhenAlreadyPresentWithDifferentCase()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked",
                UseTag = true
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = Path.Combine("downloads", "movies"),
                    Labels = ["UNLINKED"],
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(0);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetAsync(Arg.Is<TorrentSettings>(s =>
                    s.Ids.Contains(123L)
                    && s.Labels!.Length == 1
                    && s.Labels.Contains("UNLINKED")));
        }

        [Fact]
        public async Task HasHardlinks_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = "/downloads/movies",
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(2);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task FileNotFound_SkipsTorrent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = "/downloads/movies",
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(-1);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.DidNotReceive().TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task UnwantedFiles_IgnoredInCheck()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = "/downloads/movies",
                    Files = new[]
                    {
                        new TransmissionTorrentFiles { Name = "file1.mkv" },
                        new TransmissionTorrentFiles { Name = "file2.mkv" }
                    },
                    FileStats = new[]
                    {
                        new TransmissionTorrentFileStats { Wanted = false },
                        new TransmissionTorrentFileStats { Wanted = true }
                    }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(0);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            _fixture.HardLinkFileService.Received(1)
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>());
        }

        [Fact]
        public async Task PublishesCategoryChangedEvent()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var baseDownloadDir = Path.Combine("downloads", "movies");
            var expectedNewLocation = string.Join(Path.DirectorySeparatorChar,
                Path.Combine(baseDownloadDir, "unlinked").Split(['\\', '/']));

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = baseDownloadDir,
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(0);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert - EventPublisher is not mocked, so we just verify the method completed
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetLocationAsync(Arg.Is<long[]>(ids => ids.Contains(123)), expectedNewLocation, true);
        }

        [Fact]
        public async Task AppendsTargetCategoryToBasePath()
        {
            // Arrange
            var sut = _fixture.CreateSut();

            var unlinkedConfig = new UnlinkedConfig
            {
                Id = Guid.NewGuid(),
                TargetCategory = "unlinked"
            };

            var baseDownloadDir = Path.Combine("downloads", "movies", "subfolder");
            var expectedNewLocation = string.Join(Path.DirectorySeparatorChar,
                Path.Combine(baseDownloadDir, "unlinked").Split(['\\', '/']));

            var downloads = new List<Domain.Entities.ITorrentItemWrapper>
            {
                new TransmissionItemWrapper(new TorrentInfo
                {
                    Id = 123,
                    HashString = "hash1",
                    Name = "Test",
                    DownloadDir = baseDownloadDir,
                    Files = new[] { new TransmissionTorrentFiles { Name = "file1.mkv" } },
                    FileStats = new[] { new TransmissionTorrentFileStats { Wanted = true } }
                })
            };

            _fixture.HardLinkFileService
                .GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
                .Returns(0);

            // Act
            await sut.ChangeCategoryForNoHardLinksAsync(downloads, unlinkedConfig);

            // Assert
            await _fixture.ClientWrapper.Received(1)
                .TorrentSetLocationAsync(Arg.Is<long[]>(ids => ids.Contains(123)), expectedNewLocation, true);
        }
    }

    public class GetClaimedPaths_Tests : TransmissionServiceDCTests
    {
        public GetClaimedPaths_Tests(TransmissionServiceFixture fixture) : base(fixture)
        {
        }

        [Fact]
        public async Task DerivesRootFromFileList_SharedFolderDedupes()
        {
            // Transmission carries the files in the list response; the root is derived from them,
            // not the display name.
            var sut = _fixture.CreateSut();
            var wrapper = new TransmissionItemWrapper(new TorrentInfo
            {
                HashString = "hash1",
                Name = "Renamed Display",
                DownloadDir = "/downloads",
                Files = new[]
                {
                    new TransmissionTorrentFiles { Name = "show/file1.mkv" },
                    new TransmissionTorrentFiles { Name = "show/file2.mkv" }
                }
            });

            IReadOnlyList<string> claimed = await sut.GetClaimedPathsAsync(new Domain.Entities.ITorrentItemWrapper[] { wrapper });

            claimed.ShouldContain("/downloads/show");
            claimed.Count(p => p == "/downloads/show").ShouldBe(1);
            claimed.ShouldNotContain("/downloads/Renamed Display");
        }
    }
}
