using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class AmuleServiceDCTests : IDisposable
{
    private readonly AmuleServiceFixture _fixture = new();

    public AmuleServiceDCTests()
    {
        _fixture.ResetMocks();
    }

    public void Dispose()
    {
        _fixture.Dispose();
    }

    private static AmuleItemWrapper Finished(string directory = "/downloads/incoming/radarr", string name = "Movie.mkv", string category = "radarr") =>
        new(AmuleTestData.SharedDetail(directory: directory, name: name), category, DateTimeOffset.UtcNow);

    private void ArrangeShared(params AmuleSharedFileDetail[] details)
    {
        _fixture.ClientWrapper.GetSharedAsync().Returns(details
            .Select(x => new AmuleSharedFile { Hash = x.Hash, Name = x.Name, Incomplete = x.Incomplete })
            .ToList());

        foreach (AmuleSharedFileDetail detail in details)
        {
            _fixture.ClientWrapper.GetSharedFileAsync(detail.Hash!).Returns(detail);
        }
    }

    #region Seeding downloads

    [Fact]
    public async Task GetSeedingDownloads_ReadsFinishedSharedFiles_WithDetailAndCategory()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns(
        [
            AmuleTestData.Category(0, "Default", "/downloads/incoming"),
            AmuleTestData.Category(1, "radarr", "/downloads/incoming/radarr/"),
        ]);
        ArrangeShared(AmuleTestData.SharedDetail(hash: "aa", directory: "/downloads/incoming/radarr", sharedSince: 100, uploadedTotal: 4000, size: 2000));

        List<ITorrentItemWrapper> result = await _fixture.CreateSut().GetSeedingDownloads();

        ITorrentItemWrapper item = result.ShouldHaveSingleItem();
        item.DownloadId.ShouldBe("aa");
        item.Category.ShouldBe("radarr");
        item.SavePath.ShouldBe("/downloads/incoming/radarr");
        item.Ratio.ShouldBe(2);
    }

    [Fact]
    public async Task GetSeedingDownloads_SkipsIncompleteAndHashlessRows()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([]);
        _fixture.ClientWrapper.GetSharedAsync().Returns(
        [
            new AmuleSharedFile { Hash = "part", Incomplete = true },
            new AmuleSharedFile { Hash = "", Incomplete = false },
            new AmuleSharedFile { Hash = null, Incomplete = false },
        ]);

        List<ITorrentItemWrapper> result = await _fixture.CreateSut().GetSeedingDownloads();

        result.ShouldBeEmpty();
        await _fixture.ClientWrapper.DidNotReceive().GetSharedFileAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task GetSeedingDownloads_FileGoneBeforeDetail_IsSkipped()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([]);
        _fixture.ClientWrapper.GetSharedAsync().Returns([new AmuleSharedFile { Hash = "gone" }, new AmuleSharedFile { Hash = "here" }]);
        _fixture.ClientWrapper.GetSharedFileAsync("gone").Returns((AmuleSharedFileDetail?)null);
        _fixture.ClientWrapper.GetSharedFileAsync("here").Returns(AmuleTestData.SharedDetail(hash: "here"));

        List<ITorrentItemWrapper> result = await _fixture.CreateSut().GetSeedingDownloads();

        result.ShouldHaveSingleItem().DownloadId.ShouldBe("here");
    }

    [Fact]
    public async Task GetSeedingDownloads_DirectoryOfNoCategory_GivesEmptyCategory()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(0, "Default", "/downloads/incoming")]);
        ArrangeShared(AmuleTestData.SharedDetail(directory: "/elsewhere"));

        List<ITorrentItemWrapper> result = await _fixture.CreateSut().GetSeedingDownloads();

        result.ShouldHaveSingleItem().Category.ShouldBe(string.Empty);
    }

    [Fact]
    public async Task GetSeedingDownloads_CategoriesSharingADirectory_LowestIndexWins()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns(
        [
            AmuleTestData.Category(3, "later", "/downloads/incoming"),
            AmuleTestData.Category(0, "Default", "/downloads/incoming/"),
            AmuleTestData.Category(2, "middle", "/downloads/incoming"),
        ]);
        ArrangeShared(AmuleTestData.SharedDetail(directory: "/downloads/incoming"));

        List<ITorrentItemWrapper> result = await _fixture.CreateSut().GetSeedingDownloads();

        result.ShouldHaveSingleItem().Category.ShouldBe("Default");
    }

    [Fact]
    public async Task GetSeedingDownloads_PathCompareIsCaseSensitive()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(0, "Default", "/Downloads/Incoming")]);
        ArrangeShared(AmuleTestData.SharedDetail(directory: "/downloads/incoming"));

        List<ITorrentItemWrapper> result = await _fixture.CreateSut().GetSeedingDownloads();

        result.ShouldHaveSingleItem().Category.ShouldBe(string.Empty);
    }

    [Fact]
    public async Task GetSeedingDownloads_NoSharedList_ReturnsEmpty()
    {
        _fixture.ClientWrapper.GetSharedAsync().Returns((List<AmuleSharedFile>?)null);

        (await _fixture.CreateSut().GetSeedingDownloads()).ShouldBeEmpty();
    }

    #endregion

    #region All downloads

    [Fact]
    public async Task GetAllDownloadsLite_NoDownloadList_Throws()
    {
        _fixture.ClientWrapper.GetDownloadsAsync().Returns((List<AmuleDownload>?)null);
        _fixture.ClientWrapper.GetSharedAsync().Returns([]);

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().GetAllDownloadsLite());
    }

    [Fact]
    public async Task GetAllDownloadsLite_NoSharedList_Throws()
    {
        _fixture.ClientWrapper.GetDownloadsAsync().Returns([]);
        _fixture.ClientWrapper.GetSharedAsync().Returns((List<AmuleSharedFile>?)null);

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().GetAllDownloadsLite());
    }

    [Fact]
    public async Task GetAllDownloadsLite_NothingInTheClient_ReturnsEmpty()
    {
        _fixture.ClientWrapper.GetDownloadsAsync().Returns([]);
        _fixture.ClientWrapper.GetSharedAsync().Returns([]);

        (await _fixture.CreateSut().GetAllDownloadsLite()).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetAllDownloadsLite_MergesActiveDownloadsAndFinishedFiles()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(0, "Default", "/downloads/incoming")]);
        _fixture.ClientWrapper.GetDownloadsAsync().Returns([AmuleTestData.Download(hash: "active")]);
        ArrangeShared(AmuleTestData.SharedDetail(hash: "done"));

        List<IDownloadItem> result = await _fixture.CreateSut().GetAllDownloadsLite();

        result.Count.ShouldBe(2);
        result.Single(x => x.DownloadId == "active").SavePath.ShouldBe("/downloads/incoming");
        result.Single(x => x.DownloadId == "done").SavePath.ShouldBe("/downloads/incoming");
    }

    [Fact]
    public async Task GetAllDownloadsLite_FinishedFileStillInTheQueue_AppearsOnce()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([]);
        _fixture.ClientWrapper.GetDownloadsAsync().Returns([AmuleTestData.Download(hash: "done", status: "completed")]);
        ArrangeShared(AmuleTestData.SharedDetail(hash: "done", directory: "/downloads/incoming/radarr"));

        List<IDownloadItem> result = await _fixture.CreateSut().GetAllDownloadsLite();

        result.ShouldHaveSingleItem().SavePath.ShouldBe("/downloads/incoming/radarr");
    }

    [Fact]
    public async Task GetAllDownloadsLite_ActiveRowWithoutHash_Throws()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([]);
        _fixture.ClientWrapper.GetDownloadsAsync().Returns([AmuleTestData.Download(hash: "")]);
        _fixture.ClientWrapper.GetSharedAsync().Returns([]);

        await Should.ThrowAsync<InvalidOperationException>(() => _fixture.CreateSut().GetAllDownloadsLite());
    }

    [Fact]
    public async Task GetAllDownloadsLite_FinishedFileWithoutDetail_Throws()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([]);
        _fixture.ClientWrapper.GetDownloadsAsync().Returns([]);
        _fixture.ClientWrapper.GetSharedAsync().Returns([new AmuleSharedFile { Hash = "gone" }]);
        _fixture.ClientWrapper.GetSharedFileAsync("gone").Returns((AmuleSharedFileDetail?)null);

        await Should.ThrowAsync<InvalidOperationException>(() => _fixture.CreateSut().GetAllDownloadsLite());
    }

    private void ArrangePreferences(string? tempPath = "/downloads/temp", string? incomingPath = "/downloads/incoming")
    {
        _fixture.ClientWrapper.GetPreferencesAsync().Returns(new AmulePreferencesResponse
        {
            Directories = new AmuleDirectoriesPreferences { TempPath = tempPath, IncomingPath = incomingPath },
        });
    }

    [Fact]
    public async Task GetClaimedPaths_ClaimsTheDirectoryTheFileAndTheAmuleDirectories()
    {
        ArrangePreferences();

        IReadOnlyList<string> claimed = await _fixture.CreateSut().GetClaimedPathsAsync([Finished()]);

        claimed.ShouldBe(
            ["/downloads/incoming/radarr", "/downloads/incoming/radarr/Movie.mkv", "/downloads/temp", "/downloads/incoming"],
            ignoreOrder: true);
    }

    [Fact]
    public async Task GetClaimedPaths_ItemWithoutSavePath_ClaimsOnlyTheAmuleDirectories()
    {
        ArrangePreferences();
        AmuleItemWrapper noPath = new(AmuleTestData.Download(), "", "");

        (await _fixture.CreateSut().GetClaimedPathsAsync([noPath])).ShouldBe(["/downloads/temp", "/downloads/incoming"], ignoreOrder: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GetClaimedPaths_NoTempPath_Throws(string? tempPath)
    {
        ArrangePreferences(tempPath);

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().GetClaimedPathsAsync([Finished()]));
    }

    [Fact]
    public async Task GetClaimedPaths_NoPreferences_Throws()
    {
        _fixture.ClientWrapper.GetPreferencesAsync().Returns((AmulePreferencesResponse?)null);

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().GetClaimedPathsAsync([Finished()]));
    }

    #endregion

    #region Delete, stop, resume

    [Fact]
    public async Task DeleteDownload_ActiveDownload_DeletesFromTheQueueWithoutBody()
    {
        AmuleItemWrapper item = new(AmuleTestData.Download(), "Default", "/downloads/incoming", "arr-id00000000");

        await _fixture.CreateSut().DeleteDownload(item, true);

        await _fixture.ClientWrapper.Received(1).DeleteDownloadAsync(AmuleTestData.Hash);
        await _fixture.ClientWrapper.DidNotReceive().DeleteSharedFileAsync(Arg.Any<string>(), Arg.Any<AmuleSharedConfirmedTarget>());
    }

    [Fact]
    public async Task DeleteDownload_FinishedFile_DeletesTheSharedFileWithItsConfirmedTarget()
    {
        AmuleItemWrapper item = new(
            AmuleTestData.SharedDetail(ecid: 7, name: "Movie.mkv", directory: "/downloads/incoming/radarr"), "radarr", DateTimeOffset.UtcNow);

        await _fixture.CreateSut().DeleteDownload(item, true);

        await _fixture.ClientWrapper.Received(1).DeleteSharedFileAsync(
            AmuleTestData.Hash,
            Arg.Is<AmuleSharedConfirmedTarget>(x => x.Ecid == 7 && x.Name == "Movie.mkv" && x.Directory == "/downloads/incoming/radarr" && !x.Incomplete));
        await _fixture.ClientWrapper.DidNotReceive().DeleteDownloadAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task DeleteDownload_CompletedRowStillInTheQueue_DeletesTheSharedFile()
    {
        AmuleItemWrapper item = new(AmuleTestData.Download(status: "completed"), "Default", "/downloads/incoming");
        _fixture.ClientWrapper.GetSharedFileAsync(AmuleTestData.Hash).Returns(AmuleTestData.SharedDetail(ecid: 9));

        await _fixture.CreateSut().DeleteDownload(item, true);

        await _fixture.ClientWrapper.Received(1).DeleteSharedFileAsync(AmuleTestData.Hash, Arg.Is<AmuleSharedConfirmedTarget>(x => x.Ecid == 9));
        await _fixture.ClientWrapper.DidNotReceive().DeleteDownloadAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task DeleteDownload_CompletedRowNoLongerShared_DeletesNothing()
    {
        AmuleItemWrapper item = new(AmuleTestData.Download(status: "completed"), "Default", "/downloads/incoming");
        _fixture.ClientWrapper.GetSharedFileAsync(AmuleTestData.Hash).Returns((AmuleSharedFileDetail?)null);

        await _fixture.CreateSut().DeleteDownload(item, true);

        await _fixture.ClientWrapper.DidNotReceive().DeleteDownloadAsync(Arg.Any<string>());
        await _fixture.ClientWrapper.DidNotReceive().DeleteSharedFileAsync(Arg.Any<string>(), Arg.Any<AmuleSharedConfirmedTarget>());
    }

    [Fact]
    public async Task DeleteDownload_SelectionChanged_Throws()
    {
        _fixture.ClientWrapper
            .DeleteSharedFileAsync(Arg.Any<string>(), Arg.Any<AmuleSharedConfirmedTarget>())
            .ThrowsAsync(new AmuleClientException("409 selection_changed"));

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().DeleteDownload(Finished(), true));
    }

    [Fact]
    public async Task StopDownload_StopsByLowercaseHash()
    {
        await _fixture.CreateSut().StopDownload(new AmuleItemWrapper(AmuleTestData.Download(hash: AmuleTestData.Hash.ToUpperInvariant()), "", ""));

        await _fixture.ClientWrapper.Received(1).SetActionAsync(AmuleTestData.Hash, "stop");
    }

    [Fact]
    public async Task ResumeDownload_ResumesByHashNotByArrId()
    {
        AmuleItemWrapper item = new(AmuleTestData.Download(), "", "", "arr-id00000000");

        await _fixture.CreateSut().ResumeDownload(item);

        await _fixture.ClientWrapper.Received(1).SetActionAsync(AmuleTestData.Hash, "resume");
    }

    #endregion

    #region Categories

    [Fact]
    public async Task CreateCategory_NewName_CreatesIt()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(0, "Default", "/downloads/incoming")]);

        await _fixture.CreateSut().CreateCategoryAsync("cleanuparr-unlinked");

        await _fixture.ClientWrapper.Received(1).CreateCategoryAsync("cleanuparr-unlinked");
    }

    [Theory]
    [InlineData("radarr")]
    [InlineData("RADARR")]
    public async Task CreateCategory_ExistingNameInAnyCase_DoesNothing(string name)
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(1, "Radarr", "/x")]);

        await _fixture.CreateSut().CreateCategoryAsync(name);

        await _fixture.ClientWrapper.DidNotReceive().CreateCategoryAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task ChangeTorrentCategory_KnownCategory_SetsItsIndex()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns(
        [
            AmuleTestData.Category(0, "Default", "/a"),
            AmuleTestData.Category(4, "Unlinked", "/b"),
        ]);
        AmuleItemWrapper item = Finished();

        await _fixture.CreateSut().ChangeTorrentCategoryAsync(item, "unlinked", false);

        await _fixture.ClientWrapper.Received(1).SetCategoryAsync(AmuleTestData.Hash, 4);
        item.Category.ShouldBe("unlinked");
    }

    [Fact]
    public async Task ChangeTorrentCategory_UnknownCategory_Throws()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(0, "Default", "/a")]);

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() =>
            _fixture.CreateSut().ChangeTorrentCategoryAsync(Finished(), "missing", false));

        exception.Message.ShouldContain("missing");
        await _fixture.ClientWrapper.DidNotReceive().SetCategoryAsync(Arg.Any<string>(), Arg.Any<int>());
    }

    #endregion

    #region Hardlinks

    private static UnlinkedConfig Unlinked() => new() { Id = Guid.NewGuid(), TargetCategory = "unlinked" };

    [Fact]
    public async Task ChangeCategoryForNoHardLinks_FinishedFileWithoutLinks_MovesIt()
    {
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(2, "unlinked", "/u")]);
        _fixture.HardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);

        await _fixture.CreateSut().ChangeCategoryForNoHardLinksAsync([Finished()], Unlinked());

        _fixture.HardLinkFileService.Received(1).GetHardLinkCount(Path.Combine("/downloads/incoming/radarr", "Movie.mkv"), false);
        await _fixture.ClientWrapper.Received(1).SetCategoryAsync(AmuleTestData.Hash, 2);
    }

    [Fact]
    public async Task ChangeCategoryForNoHardLinks_FinishedFileWithLinks_KeepsIt()
    {
        _fixture.HardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(1);

        await _fixture.CreateSut().ChangeCategoryForNoHardLinksAsync([Finished()], Unlinked());

        await _fixture.ClientWrapper.DidNotReceive().SetCategoryAsync(Arg.Any<string>(), Arg.Any<int>());
    }

    [Fact]
    public async Task ChangeCategoryForNoHardLinks_ActiveDownload_IsSkipped()
    {
        AmuleItemWrapper active = new(AmuleTestData.Download(), "radarr", "/downloads/incoming");

        await _fixture.CreateSut().ChangeCategoryForNoHardLinksAsync([active], Unlinked());

        _fixture.HardLinkFileService.DidNotReceive().GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>());
        await _fixture.ClientWrapper.DidNotReceive().SetCategoryAsync(Arg.Any<string>(), Arg.Any<int>());
    }

    [Fact]
    public async Task ChangeCategoryForNoHardLinks_RemapsThePathToTheTarget()
    {
        DownloadClientConfig config = new()
        {
            Id = Guid.NewGuid(),
            Name = "amule",
            TypeName = Domain.Enums.DownloadClientTypeName.Amule,
            Type = Domain.Enums.DownloadClientType.Torrent,
            Host = new Uri("http://localhost:4711"),
            DownloadDirectorySource = "/downloads",
            DownloadDirectoryTarget = "/data",
        };
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(2, "unlinked", "/u")]);
        _fixture.HardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);

        await _fixture.CreateSut(config).ChangeCategoryForNoHardLinksAsync([Finished()], Unlinked());

        _fixture.HardLinkFileService.Received(1).GetHardLinkCount(Path.Combine("/data/incoming/radarr", "Movie.mkv"), false);
    }

    #endregion
}
