using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

[Collection("ConfigPathState")]
public class BlockUnwantedFilesAsync_Scenarios : SabnzbdServiceTests
{
    public BlockUnwantedFilesAsync_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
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

    [Fact]
    public async Task NotInQueueOrHistory_ReturnsNotFound()
    {
        const string nzoId = "SABnzbd_nzo_missing";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns((SabnzbdQueueData?)null);
        _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns((SabnzbdHistoryData?)null);

        var result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

        result.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task StillInQueue_ReturnsFoundWithoutFileScan()
    {
        const string nzoId = "SABnzbd_nzo_inprogress";
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper.GetQueueAsync(nzoId).Returns(new SabnzbdQueueData
        {
            Slots = [new SabnzbdQueueSlot { NzoId = nzoId, Filename = "Downloading.Release", Status = "Downloading", Mb = 1000, MbLeft = 400 }]
        });

        var result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();

        await _fixture.ClientWrapper.DidNotReceive().GetHistoryAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task CompletedWithMissingStorageDirectory_ReturnsFoundButNoFileScan()
    {
        const string nzoId = "SABnzbd_nzo_nodir";
        var sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
        {
            Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = "/does/not/exist/on/disk" }]
        });

        var result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task CompletedWithMalwareFile_DeletesFileAndMarksAllFilesBlocked()
    {
        const string nzoId = "SABnzbd_nzo_malware";
        var sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            string malwarePath = Path.Combine(tempDir, "malware.exe");
            await File.WriteAllTextAsync(malwarePath, "dummy");

            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = tempDir }]
            });

            _fixture.FilenameEvaluator
                .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
                .Returns(false);

            var result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeTrue();
            result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);
            File.Exists(malwarePath).ShouldBeFalse();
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
    public async Task CompletedSingleFileJob_WithMalwareFile_DeletesFileAndMarksAllFilesBlocked()
    {
        const string nzoId = "SABnzbd_nzo_malware_singlefile";
        SabnzbdService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            string malwarePath = Path.Combine(tempDir, "malware.exe");
            await File.WriteAllTextAsync(malwarePath, "dummy");

            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = malwarePath }]
            });

            _fixture.FilenameEvaluator
                .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
                .Returns(false);

            BlockFilesResult result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeTrue();
            result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);
            File.Exists(malwarePath).ShouldBeFalse();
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
    public async Task FailedHistoryItem_ReturnsFoundWithoutFileScan()
    {
        const string nzoId = "SABnzbd_nzo_failed";
        SabnzbdService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            string malwarePath = Path.Combine(tempDir, "malware.exe");
            await File.WriteAllTextAsync(malwarePath, "dummy");

            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Failed", Storage = tempDir }]
            });

            BlockFilesResult result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeFalse();
            File.Exists(malwarePath).ShouldBeTrue();

            _fixture.FilenameEvaluator
                .DidNotReceive()
                .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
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
    public async Task IgnoredDownload_SkipsFileCheck()
    {
        const string nzoId = "SABnzbd_nzo_ignored";
        SabnzbdService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            string malwarePath = Path.Combine(tempDir, "malware.exe");
            await File.WriteAllTextAsync(malwarePath, "dummy");

            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = tempDir }]
            });

            _fixture.FilenameEvaluator
                .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
                .Returns(false);

            BlockFilesResult result = await _fixture.BlockFilesAsync(sut, nzoId, [nzoId]);

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeFalse();
            File.Exists(malwarePath).ShouldBeTrue();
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
    public async Task EmptyStorageDirectory_SkipsFileCheck()
    {
        const string nzoId = "SABnzbd_nzo_empty";
        SabnzbdService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = tempDir }]
            });

            BlockFilesResult result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeFalse();

            _fixture.FilenameEvaluator
                .DidNotReceive()
                .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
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
    public async Task PartialMalware_DeletesOnlyBlockedFile()
    {
        const string nzoId = "SABnzbd_nzo_partial";
        SabnzbdService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            string malwarePath = Path.Combine(tempDir, "malware.exe");
            string moviePath = Path.Combine(tempDir, "movie.mkv");
            await File.WriteAllTextAsync(malwarePath, "dummy");
            await File.WriteAllTextAsync(moviePath, "dummy");

            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = tempDir }]
            });

            _fixture.FilenameEvaluator
                .IsValid("movie.mkv", Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
                .Returns(true);

            BlockFilesResult result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

            result.Found.ShouldBeTrue();
            result.ShouldRemove.ShouldBeFalse();
            File.Exists(malwarePath).ShouldBeFalse();
            File.Exists(moviePath).ShouldBeTrue();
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
    public async Task DryRun_PartialMalware_DoesNotDeleteFile()
    {
        const string nzoId = "SABnzbd_nzo_dryrun";
        SabnzbdService sut = _fixture.CreateSut();
        SetMalwareBlockerContext();

        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-cb-test-").FullName;
        try
        {
            string malwarePath = Path.Combine(tempDir, "malware.exe");
            string moviePath = Path.Combine(tempDir, "movie.mkv");
            await File.WriteAllTextAsync(malwarePath, "dummy");
            await File.WriteAllTextAsync(moviePath, "dummy");

            _fixture.ClientWrapper.GetHistoryAsync(nzoId).Returns(new SabnzbdHistoryData
            {
                Slots = [new SabnzbdHistorySlot { NzoId = nzoId, Name = "Test", Status = "Completed", Storage = tempDir }]
            });

            _fixture.FilenameEvaluator
                .IsValid("movie.mkv", Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
                .Returns(true);

            _fixture.DryRunInterceptor
                .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
                .Returns(Task.CompletedTask);

            BlockFilesResult result = await _fixture.BlockFilesAsync(sut, nzoId, Array.Empty<string>());

            result.ShouldRemove.ShouldBeFalse();
            File.Exists(malwarePath).ShouldBeTrue();
            File.Exists(moviePath).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}
