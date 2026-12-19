using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

public class GetClientClaimedPathsAsync_Scenarios : SabnzbdServiceTests
{
    public GetClientClaimedPathsAsync_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task HistoryItem_ClaimsStoragePath()
    {
        var sut = _fixture.CreateSut();
        var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = "/downloads/complete/Test" });

        IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

        claimed.ShouldContain("/downloads/complete/Test");
    }

    [Fact]
    public async Task HistoryItem_RemapsStoragePath()
    {
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-claim-test-").FullName;

        try
        {
            DownloadClientConfig config = new()
            {
                Id = Guid.NewGuid(),
                Name = "Test Client",
                TypeName = Domain.Enums.DownloadClientTypeName.Sabnzbd,
                Type = Domain.Enums.DownloadClientType.Usenet,
                Enabled = true,
                Host = new Uri("http://localhost:8080"),
                ApiKey = "test-api-key",
                UrlBase = "",
                DownloadDirectorySource = "/downloads",
                DownloadDirectoryTarget = targetRoot,
            };
            var sut = _fixture.CreateSut(config);
            var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = "/downloads/complete/Test" });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldContain(Path.Combine(targetRoot, "complete", "Test"));
        }
        finally
        {
            Directory.Delete(targetRoot, true);
        }
    }

    [Fact]
    public async Task BusyQueue_ClaimsDownloadDirEntriesAndCompleteDir()
    {
        // SAB can rename a folder on a clash, so a busy queue claims every entry, not just name lookalikes.
        string downloadDir = Directory.CreateTempSubdirectory("sabnzbd-incomplete-").FullName;
        string completeDir = Directory.CreateTempSubdirectory("sabnzbd-complete-").FullName;

        try
        {
            string jobFolder = Directory.CreateDirectory(Path.Combine(downloadDir, "Downloading.Release")).FullName;
            string renamedFolder = Directory.CreateDirectory(Path.Combine(downloadDir, "Downloading.Release.1")).FullName;

            var sut = _fixture.CreateSut();
            _fixture.ClientWrapper.GetDownloadDirAsync().Returns(downloadDir);
            _fixture.ClientWrapper.GetCompleteDirAsync().Returns(completeDir);
            var item = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Downloading.Release", Status = "Downloading", Mb = 100, MbLeft = 50 });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldContain(downloadDir);
            claimed.ShouldContain(jobFolder);
            claimed.ShouldContain(renamedFolder);
            claimed.ShouldContain(completeDir);
        }
        finally
        {
            Directory.Delete(downloadDir, true);
            Directory.Delete(completeDir, true);
        }
    }

    [Fact]
    public async Task EmptyQueue_ClaimsNothingFromDownloadDir()
    {
        // Nothing is downloading, so download_dir leftovers count as orphans, not claims.
        string downloadDir = Directory.CreateTempSubdirectory("sabnzbd-incomplete-").FullName;

        try
        {
            Directory.CreateDirectory(Path.Combine(downloadDir, "Leftover.Release"));

            var sut = _fixture.CreateSut();
            _fixture.ClientWrapper.GetDownloadDirAsync().Returns(downloadDir);
            var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = "/downloads/complete/Test" });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldNotContain(Path.Combine(downloadDir, "Leftover.Release"));
        }
        finally
        {
            Directory.Delete(downloadDir, true);
        }
    }

    [Fact]
    public async Task HistoryOnlyPostProcessing_ClaimsEveryEntryInDownloadDir()
    {
        // SAB moves a job to history before post-processing finishes, so an empty queue with a busy history item must still claim.
        string downloadDir = Directory.CreateTempSubdirectory("sabnzbd-incomplete-").FullName;

        try
        {
            string jobFolder = Directory.CreateDirectory(Path.Combine(downloadDir, "Extracting.Release")).FullName;

            var sut = _fixture.CreateSut();
            _fixture.ClientWrapper.GetDownloadDirAsync().Returns(downloadDir);
            var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Extracting.Release", Status = "Extracting" });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldContain(jobFolder);
        }
        finally
        {
            Directory.Delete(downloadDir, true);
        }
    }

    [Fact]
    public async Task HistoryOnlyCompleted_ClaimsNothingFromDownloadDir()
    {
        string downloadDir = Directory.CreateTempSubdirectory("sabnzbd-incomplete-").FullName;

        try
        {
            Directory.CreateDirectory(Path.Combine(downloadDir, "Leftover.Release"));

            var sut = _fixture.CreateSut();
            _fixture.ClientWrapper.GetDownloadDirAsync().Returns(downloadDir);
            var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = "/downloads/complete/Test" });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldNotContain(Path.Combine(downloadDir, "Leftover.Release"));
        }
        finally
        {
            Directory.Delete(downloadDir, true);
        }
    }

    [Fact]
    public async Task BusyQueue_DownloadDirMissingOnDisk_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetDownloadDirAsync().Returns("/does/not/exist/on/disk");
        var item = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Downloading.Release", Status = "Downloading", Mb = 100, MbLeft = 50 });

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetClientClaimedPathsAsync([item]));
    }

    [Fact]
    public async Task BusyQueue_EmptyDownloadDir_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetDownloadDirAsync().Returns((string?)null);
        var item = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Downloading.Release", Status = "Downloading", Mb = 100, MbLeft = 50 });

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetClientClaimedPathsAsync([item]));
    }

    [Fact]
    public async Task BusyQueue_RelativeDownloadDir_Throws()
    {
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetDownloadDirAsync().Returns("incomplete");
        var item = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Downloading.Release", Status = "Downloading", Mb = 100, MbLeft = 50 });

        await Should.ThrowAsync<InvalidOperationException>(() => sut.GetClientClaimedPathsAsync([item]));
    }

    [Fact]
    public async Task IdleClient_UnresolvableDownloadDirAndCompleteDir_SkipsBothWithoutThrowing()
    {
        // An idle client never needs BuildIncompleteClaimsAsync's throwing resolve, so a missing dir is skipped.
        var sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetDownloadDirAsync().Returns((string?)null);
        _fixture.ClientWrapper.GetCompleteDirAsync().Returns("/does/not/exist/on/disk");
        var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = "/downloads/complete/Test" });

        IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

        claimed.ShouldContain("/downloads/complete/Test");
        claimed.ShouldNotContain("/does/not/exist/on/disk");
    }

    [Fact]
    public async Task IdleClient_EmptyHistory_ClaimsDownloadDirAndCompleteDirOnly()
    {
        string downloadDir = Directory.CreateTempSubdirectory("sabnzbd-incomplete-").FullName;
        string completeDir = Directory.CreateTempSubdirectory("sabnzbd-complete-").FullName;

        try
        {
            string leftover = Directory.CreateDirectory(Path.Combine(downloadDir, "Leftover.Release")).FullName;

            var sut = _fixture.CreateSut();
            _fixture.ClientWrapper.GetDownloadDirAsync().Returns(downloadDir);
            _fixture.ClientWrapper.GetCompleteDirAsync().Returns(completeDir);

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([]);

            claimed.ShouldContain(downloadDir);
            claimed.ShouldContain(completeDir);
            claimed.ShouldNotContain(leftover);
        }
        finally
        {
            Directory.Delete(downloadDir, true);
            Directory.Delete(completeDir, true);
        }
    }

    [Fact]
    public async Task BusyQueue_WindowsDownloadDirRemappedToExistingLinuxDir_ClaimsItsEntries()
    {
        // Remap happens before the rooted check, so a Windows SAB dir resolves through a configured remap.
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-incomplete-remap-").FullName;

        try
        {
            string jobFolder = Directory.CreateDirectory(Path.Combine(targetRoot, "Downloading.Release")).FullName;

            DownloadClientConfig config = new()
            {
                Id = Guid.NewGuid(),
                Name = "Test Client",
                TypeName = Domain.Enums.DownloadClientTypeName.Sabnzbd,
                Type = Domain.Enums.DownloadClientType.Usenet,
                Enabled = true,
                Host = new Uri("http://localhost:8080"),
                ApiKey = "test-api-key",
                UrlBase = "",
                DownloadDirectorySource = "D:\\incomplete",
                DownloadDirectoryTarget = targetRoot,
            };
            var sut = _fixture.CreateSut(config);
            _fixture.ClientWrapper.GetDownloadDirAsync().Returns("D:\\incomplete");
            var item = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Downloading.Release", Status = "Downloading", Mb = 100, MbLeft = 50 });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldContain(jobFolder);
        }
        finally
        {
            Directory.Delete(targetRoot, true);
        }
    }

    [Fact]
    public async Task CategorySubfolderHistoryItem_ClaimsOnlyTheJobFolder()
    {
        // The ancestors above the job folder (complete/tv, complete) are no longer claimed directly here;
        // the orphan scanner's ancestor-of-a-claim rule keeps them instead.
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-claim-test-").FullName;

        try
        {
            DownloadClientConfig config = new()
            {
                Id = Guid.NewGuid(),
                Name = "Test Client",
                TypeName = Domain.Enums.DownloadClientTypeName.Sabnzbd,
                Type = Domain.Enums.DownloadClientType.Usenet,
                Enabled = true,
                Host = new Uri("http://localhost:8080"),
                ApiKey = "test-api-key",
                UrlBase = "",
                DownloadDirectorySource = "/downloads",
                DownloadDirectoryTarget = targetRoot,
            };
            var sut = _fixture.CreateSut(config);
            var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot
            {
                NzoId = "nzo1", Name = "Job", Status = "Completed", Storage = "/downloads/complete/tv/Job"
            });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldContain(Path.Combine(targetRoot, "complete", "tv", "Job"));
            claimed.ShouldNotContain(Path.Combine(targetRoot, "complete", "tv"));
            claimed.ShouldNotContain(Path.Combine(targetRoot, "complete"));
        }
        finally
        {
            Directory.Delete(targetRoot, true);
        }
    }

    [Fact]
    public async Task SingleFileHistoryItem_ClaimsOnlyTheStorageFile()
    {
        // A single-file job reports `storage` as the file itself; its job folder is left to the scanner's
        // ancestor-of-a-claim rule rather than claimed here.
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-claim-test-").FullName;

        try
        {
            DownloadClientConfig config = new()
            {
                Id = Guid.NewGuid(),
                Name = "Test Client",
                TypeName = Domain.Enums.DownloadClientTypeName.Sabnzbd,
                Type = Domain.Enums.DownloadClientType.Usenet,
                Enabled = true,
                Host = new Uri("http://localhost:8080"),
                ApiKey = "test-api-key",
                UrlBase = "",
                DownloadDirectorySource = "/downloads",
                DownloadDirectoryTarget = targetRoot,
            };
            var sut = _fixture.CreateSut(config);
            var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot
            {
                NzoId = "nzo1", Name = "Job", Status = "Completed", Storage = "/downloads/complete/Job/file.mkv"
            });

            IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

            claimed.ShouldContain(Path.Combine(targetRoot, "complete", "Job", "file.mkv"));
            claimed.ShouldNotContain(Path.Combine(targetRoot, "complete", "Job"));
        }
        finally
        {
            Directory.Delete(targetRoot, true);
        }
    }

    [Fact]
    public async Task AbsoluteCategoryHistoryItem_ClaimsTheJobFolderOutsideCompleteDir()
    {
        // No download_dir mapping covers this storage path, so it needs no remapping.
        var sut = _fixture.CreateSut();
        var item = new SabnzbdItemWrapper(new SabnzbdHistorySlot
        {
            NzoId = "nzo1", Name = "Job", Status = "Completed", Storage = "/data/tv/Job"
        });

        IReadOnlyList<string> claimed = await sut.GetClientClaimedPathsAsync([item]);

        claimed.ShouldContain("/data/tv/Job");
    }
}
