using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

[Collection("ConfigPathState")]
public class DeleteDownload_Scenarios : SabnzbdServiceTests
{
    public DeleteDownload_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task HistoryItem_CallsDeleteFromHistoryAsync()
    {
        var sut = _fixture.CreateSut();
        var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed" });

        await sut.DeleteDownload(torrent, true);

        await _fixture.ClientWrapper.Received(1).DeleteFromHistoryAsync("nzo1", true);
        await _fixture.ClientWrapper.DidNotReceive().DeleteFromQueueAsync(Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task QueueItem_CallsDeleteFromQueueAsync()
    {
        var sut = _fixture.CreateSut();
        var torrent = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Test", Status = "Downloading" });

        await sut.DeleteDownload(torrent, false);

        await _fixture.ClientWrapper.Received(1).DeleteFromQueueAsync("nzo2", false);
        await _fixture.ClientWrapper.DidNotReceive().DeleteFromHistoryAsync(Arg.Any<string>(), Arg.Any<bool>());
    }

    [Fact]
    public async Task CompletedWithDeleteFiles_DeletesStorageFolderFromDisk()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = tempDir });

            await sut.DeleteDownload(torrent, true);

            Directory.Exists(tempDir).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public async Task CompletedSingleFileJob_LastFileInFolder_KeepsTheFolder()
    {
        // With job folders off, the file sits straight in complete_dir; emptying it must not remove complete_dir.
        var sut = _fixture.CreateSut();
        string completeDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;
        string storagePath = Path.Combine(completeDir, "file.mkv");
        await File.WriteAllTextAsync(storagePath, "x");

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = storagePath });

            await sut.DeleteDownload(torrent, true);

            File.Exists(storagePath).ShouldBeFalse();
            Directory.Exists(completeDir).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(completeDir, true);
        }
    }

    [Fact]
    public async Task CompletedSingleFileJob_SharedParentWithSiblingFile_DeletesOnlyTheJobFile()
    {
        // SAB sorting can put another job's file in the same folder; the folder must survive.
        var sut = _fixture.CreateSut();
        string sharedParent = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;
        string storagePath = Path.Combine(sharedParent, "file.mkv");
        string siblingPath = Path.Combine(sharedParent, "other-job.mkv");
        await File.WriteAllTextAsync(storagePath, "x");
        await File.WriteAllTextAsync(siblingPath, "y");

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = storagePath });

            await sut.DeleteDownload(torrent, true);

            File.Exists(storagePath).ShouldBeFalse();
            File.Exists(siblingPath).ShouldBeTrue();
            Directory.Exists(sharedParent).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(sharedParent, true);
        }
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("Test.1")]
    public async Task CompletedSingleFileJob_EmptiedJobFolder_RemovesTheFolder(string jobFolderName)
    {
        SabnzbdService sut = _fixture.CreateSut();
        string completeDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;
        string jobFolder = Path.Combine(completeDir, jobFolderName);
        string storagePath = Path.Combine(jobFolder, "file.mkv");
        Directory.CreateDirectory(jobFolder);
        await File.WriteAllTextAsync(storagePath, "x");

        try
        {
            SabnzbdItemWrapper torrent = new(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = storagePath });

            await sut.DeleteDownload(torrent, true);

            Directory.Exists(jobFolder).ShouldBeFalse();
            Directory.Exists(completeDir).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(completeDir, true);
        }
    }

    [Fact]
    public async Task CompletedSingleFileJob_JobFolderWithLeftoverFile_KeepsTheFolder()
    {
        SabnzbdService sut = _fixture.CreateSut();
        string completeDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;
        string jobFolder = Path.Combine(completeDir, "Test");
        string storagePath = Path.Combine(jobFolder, "file.mkv");
        string leftoverPath = Path.Combine(jobFolder, "file.nfo");
        Directory.CreateDirectory(jobFolder);
        await File.WriteAllTextAsync(storagePath, "x");
        await File.WriteAllTextAsync(leftoverPath, "y");

        try
        {
            SabnzbdItemWrapper torrent = new(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = storagePath });

            await sut.DeleteDownload(torrent, true);

            File.Exists(storagePath).ShouldBeFalse();
            File.Exists(leftoverPath).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(completeDir, true);
        }
    }

    [Fact]
    public async Task CompletedSingleFileJob_NoJobName_KeepsTheFolder()
    {
        // An empty name prefixes every folder, so it must not count as a match.
        SabnzbdService sut = _fixture.CreateSut();
        string completeDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;
        string storagePath = Path.Combine(completeDir, "file.mkv");
        await File.WriteAllTextAsync(storagePath, "x");

        try
        {
            SabnzbdItemWrapper torrent = new(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "", Status = "Completed", Storage = storagePath });

            await sut.DeleteDownload(torrent, true);

            File.Exists(storagePath).ShouldBeFalse();
            Directory.Exists(completeDir).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(completeDir, true);
        }
    }

    [Fact]
    public async Task FailedStatus_DoesNotDeleteFromDisk()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Failed", Storage = tempDir });

            await sut.DeleteDownload(torrent, true);

            Directory.Exists(tempDir).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task DeleteFilesFalse_DoesNotDeleteFromDisk()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = tempDir });

            await sut.DeleteDownload(torrent, false);

            Directory.Exists(tempDir).ShouldBeTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task QueueItem_NeverDeletesFromDisk()
    {
        var sut = _fixture.CreateSut();
        var torrent = new SabnzbdItemWrapper(new SabnzbdQueueSlot { NzoId = "nzo2", Filename = "Test", Status = "Downloading" });

        await sut.DeleteDownload(torrent, true);

        await _fixture.DryRunInterceptor.DidNotReceive().InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>());
    }

    [Fact]
    public async Task MissingStoragePath_DoesNotThrow()
    {
        var sut = _fixture.CreateSut();
        var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = null });

        await Should.NotThrowAsync(() => sut.DeleteDownload(torrent, true));

        await _fixture.ClientWrapper.Received(1).DeleteFromHistoryAsync("nzo1", true);
    }

    [Fact]
    public async Task CompletedWithDeleteFiles_DeletesFilesBeforeClearingHistory()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-delete-order-").FullName;
        bool filesGoneBeforeHistoryDelete = false;

        _fixture.ClientWrapper
            .DeleteFromHistoryAsync("nzo1", true)
            .Returns(_ =>
            {
                filesGoneBeforeHistoryDelete = !Directory.Exists(tempDir);
                return Task.CompletedTask;
            });

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = tempDir });

            await sut.DeleteDownload(torrent, true);

            filesGoneBeforeHistoryDelete.ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public async Task FileDeleteFails_ThrowsAndDoesNotClearHistory()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-delete-fail-").FullName;
        await File.WriteAllTextAsync(Path.Combine(tempDir, "file.mkv"), "x");

        // No write permission on the folder itself blocks deleting its entries.
        File.SetUnixFileMode(tempDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = tempDir });

            await Should.ThrowAsync<IOException>(() => sut.DeleteDownload(torrent, true));

            await _fixture.ClientWrapper.DidNotReceive().DeleteFromHistoryAsync(Arg.Any<string>(), Arg.Any<bool>());
        }
        finally
        {
            File.SetUnixFileMode(tempDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task DryRun_SkipsDiskDelete_ButStillDeletesFromHistory()
    {
        var sut = _fixture.CreateSut();
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-delete-test-").FullName;

        try
        {
            var torrent = new SabnzbdItemWrapper(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = tempDir });

            _fixture.DryRunInterceptor
                .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
                .Returns(Task.CompletedTask);

            await sut.DeleteDownload(torrent, true);

            Directory.Exists(tempDir).ShouldBeTrue();
            await _fixture.ClientWrapper.Received(1).DeleteFromHistoryAsync("nzo1", true);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
