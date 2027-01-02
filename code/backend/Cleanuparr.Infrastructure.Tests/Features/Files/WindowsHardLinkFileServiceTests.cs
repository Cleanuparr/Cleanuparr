using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Files;

public sealed class WindowsHardLinkFileServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("cleanuparr-hardlinks-").FullName;
    private readonly ILogger<WindowsHardLinkFileService> _logger = Substitute.For<ILogger<WindowsHardLinkFileService>>();
    private readonly WindowsHardLinkFileService _service;

    public WindowsHardLinkFileServiceTests()
    {
        _service = new WindowsHardLinkFileService(_logger);
    }

    public void Dispose()
    {
        _service.Dispose();

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirFalse_ReturnsZeroWithoutExtraLinks()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("file.mkv");

        _service.GetHardLinkCount(file, false).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirFalse_ReturnsOneForTwoLinks()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("file.mkv");
        CreateLink("second.mkv", file);

        _service.GetHardLinkCount(file, false).ShouldBe(1);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirFalse_ReturnsOneForFourLinks()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("file.mkv");
        CreateLink("second.mkv", file);
        CreateLink("third.mkv", file);
        CreateLink("fourth.mkv", file);

        _service.GetHardLinkCount(file, false).ShouldBe(1);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirTrue_ReturnsZeroForOneLink()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("file.mkv");

        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirTrue_ReturnsTwoForThreeLinks()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("file.mkv");
        CreateLink("second.mkv", file);
        CreateLink("third.mkv", file);

        _service.GetHardLinkCount(file, true).ShouldBe(2);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirTrue_ReturnsZeroWhenAllLinksAreInsideIgnoredFolder()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("ignored/original.mkv");
        CreateLink("ignored/copy.mkv", file);
        CreateLink("ignored/nested/copy.mkv", file);

        _service.PopulateFileCounts(Path.Combine(_root, "ignored"));

        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_IgnoreRootDirTrue_ReturnsOneWhenOneLinkIsOutsideIgnoredFolder()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("ignored/original.mkv");
        CreateLink("ignored/nested/copy.mkv", file);
        CreateLink("outside/copy.mkv", file);

        _service.PopulateFileCounts(Path.Combine(_root, "ignored"));

        _service.GetHardLinkCount(file, true).ShouldBe(1);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_SameFolderTwice_DoesNotChangeCounts()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("ignored/original.mkv");
        CreateLink("ignored/copy.mkv", file);
        string ignored = Path.Combine(_root, "ignored");

        _service.PopulateFileCounts(ignored);
        _service.PopulateFileCounts(ignored);

        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_TwoFolders_AddsCounts()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("original.mkv");
        CreateLink("ignoredA/copy.mkv", file);
        CreateLink("ignoredB/copy.mkv", file);

        _service.PopulateFileCounts(Path.Combine(_root, "ignoredA"));
        _service.PopulateFileCounts(Path.Combine(_root, "ignoredB"));

        _service.GetHardLinkCount(file, true).ShouldBe(1);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_MissingFile_ReturnsMinusOneAndLogsError()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = Path.Combine(_root, "missing.mkv");

        _service.GetHardLinkCount(file, false).ShouldBe(-1);
        _logger.HasLogContaining(LogLevel.Error, "failed to stat file").ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_MissingFolder_DoesNotThrowAndLogsError()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string folder = Path.Combine(_root, "missing");

        Should.NotThrow(() => _service.PopulateFileCounts(folder));
        _logger.HasLogContaining(LogLevel.Error, "Failed to populate file index counts from").ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_FileLockedWithFileShareNone_ReturnsMinusOne()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("file.mkv");
        using FileStream locked = new(file, FileMode.Open, FileAccess.Read, FileShare.None);

        _service.GetHardLinkCount(file, false).ShouldBe(-1);
        _logger.HasLogContaining(LogLevel.Error, "failed to stat file").ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_LockedFile_LogsWarningAndCountsOtherFiles()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("ignored/original.mkv");
        CreateLink("ignored/unlocked.mkv", file);
        string lockedPath = CreateFile("ignored/locked.mkv");
        using FileStream locked = new(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);

        _service.PopulateFileCounts(Path.Combine(_root, "ignored"));

        _logger.HasLogContaining(LogLevel.Warning, Path.GetFileName(lockedPath)).ShouldBeTrue();
        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void FileOpenForWritingElsewhere_IsStillCounted()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("original.mkv");
        CreateLink("copy.mkv", file);

        using FileStream writer = new(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

        _service.GetHardLinkCount(file, false).ShouldBe(1);
        _service.PopulateFileCounts(_root);
        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_SameFolderInDifferentCasing_DoesNotChangeCounts()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("ignored/original.mkv");
        CreateLink("ignored/copy.mkv", file);
        string ignored = Path.Combine(_root, "ignored");

        _service.PopulateFileCounts(ignored);
        _service.PopulateFileCounts(ignored.ToUpperInvariant());

        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void Dispose_ClearsCounts()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("ignored/original.mkv");
        CreateLink("ignored/copy.mkv", file);
        string ignored = Path.Combine(_root, "ignored");

        _service.PopulateFileCounts(ignored);
        _service.GetHardLinkCount(file, true).ShouldBe(0);

        _service.Dispose();

        _service.GetHardLinkCount(file, true).ShouldBe(1);

        _service.PopulateFileCounts(ignored);
        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_PathLongerThanMaxPath_ReturnsTheRealLinkCount()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string directory = _root;
        while (directory.Length < 280)
        {
            directory = Path.Combine(directory, new string('a', 40));
        }

        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, "file.mkv");
        File.WriteAllText(file, "content");
        string link = Path.Combine(directory, "link.mkv");
        HardLinkTestHelper.CreateHardLink(link, file);

        _service.GetHardLinkCount(link, false).ShouldBe(1);
        _service.PopulateFileCounts(directory);
        _service.GetHardLinkCount(file, true).ShouldBe(0);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetHardLinkCount_NonAsciiFileName_ReturnsTheRealLinkCount()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateFile("fïlé-日本語.mkv");
        string link = CreateLink("lïen-日本語.mkv", file);

        File.Exists(link).ShouldBeTrue();
        _service.GetHardLinkCount(link, false).ShouldBe(1);
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void PopulateFileCounts_TwoDrivesSharingAFileIndex_CountsOnlyLinksOnTheSameDrive()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        bool elevated = VirtualNtfsDisk.IsProcessElevated();
        if (!elevated && Environment.GetEnvironmentVariable("CI") == "true")
        {
            throw new InvalidOperationException("Creating virtual disks with diskpart requires administrator rights");
        }

        Skip.IfNot(elevated, "Creating virtual disks with diskpart requires administrator rights");

        string mountA = Path.Combine(_root, "drive-a", "mount");
        string mountB = Path.Combine(_root, "drive-b", "mount");
        using VirtualNtfsDisk diskA = VirtualNtfsDisk.Create(Path.Combine(_root, "drive-a", "disk.vhd"), mountA);
        using VirtualNtfsDisk diskB = VirtualNtfsDisk.Create(Path.Combine(_root, "drive-b", "disk.vhd"), mountB);

        string downloadsA = Path.Combine(mountA, "downloads");
        string libraryA = Path.Combine(mountA, "library");
        string downloadsB = Path.Combine(mountB, "downloads");
        Directory.CreateDirectory(downloadsA);
        Directory.CreateDirectory(libraryA);
        Directory.CreateDirectory(downloadsB);

        string download = Path.Combine(downloadsA, "movie.mkv");
        File.WriteAllText(download, "content");
        HardLinkTestHelper.CreateHardLink(Path.Combine(libraryA, "movie.mkv"), download);

        (uint VolumeSerialNumber, ulong FileIndex) downloadIdentity = HardLinkTestHelper.GetFileIdentity(download);

        string? collidingFile = null;
        for (int i = 0; i < 500; i++)
        {
            string candidate = Path.Combine(downloadsB, $"candidate-{i}.bin");
            File.WriteAllText(candidate, "content");
            (uint VolumeSerialNumber, ulong FileIndex) candidateIdentity = HardLinkTestHelper.GetFileIdentity(candidate);
            candidateIdentity.VolumeSerialNumber.ShouldNotBe(downloadIdentity.VolumeSerialNumber);
            if (candidateIdentity.FileIndex == downloadIdentity.FileIndex)
            {
                collidingFile = candidate;
                break;
            }
        }

        collidingFile.ShouldNotBeNull("no file on the second drive shared the download's file index");
        HardLinkTestHelper.GetFileIdentity(collidingFile).FileIndex.ShouldBe(downloadIdentity.FileIndex);

        _service.PopulateFileCounts(downloadsA);
        _service.PopulateFileCounts(downloadsB);

        _service.GetHardLinkCount(download, true).ShouldBe(1);
    }

    private string CreateFile(string relativePath)
    {
        string path = Path.Combine(_root, relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, "content");
        return path;
    }

    private string CreateLink(string relativePath, string existingPath)
    {
        string path = Path.Combine(_root, relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        HardLinkTestHelper.CreateHardLink(path, existingPath);
        return path;
    }
}
