using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Models.Configuration.DownloadCleaner;

public sealed class OrphanedFilesConfigWindowsTests
{
    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetPathError_OnWindows_RejectsDriveRoots()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        OrphanedFilesConfig.GetPathError(@"C:\", "Scan directory")
            .ShouldBe("Scan directory 'C:\\' cannot be the root folder");
        OrphanedFilesConfig.GetPathError("c:\\", "Scan directory")
            .ShouldBe("Scan directory 'c:\\' cannot be the root folder");
        OrphanedFilesConfig.GetPathError("C:/", "Scan directory")
            .ShouldBe("Scan directory 'C:/' cannot be the root folder");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetPathError_OnWindows_RejectsUncShareRoots()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        OrphanedFilesConfig.GetPathError(@"\\server\share", "Scan directory")
            .ShouldBe("Scan directory '\\\\server\\share' cannot be the root folder");
        OrphanedFilesConfig.GetPathError(@"\\server\share\", "Scan directory")
            .ShouldBe("Scan directory '\\\\server\\share\\' cannot be the root folder");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetPathError_OnWindows_AcceptsDriveAndUncSubfolders()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        OrphanedFilesConfig.GetPathError(@"C:\downloads", "Scan directory").ShouldBeNull();
        OrphanedFilesConfig.GetPathError("C:/downloads", "Scan directory").ShouldBeNull();
        OrphanedFilesConfig.GetPathError(@"\\server\share\downloads", "Scan directory").ShouldBeNull();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void GetPathError_OnWindows_RejectsDriveRelativePath()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        OrphanedFilesConfig.GetPathError("C:downloads", "Scan directory")
            .ShouldBe("Scan directory 'C:downloads' must be an absolute path");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void Validate_OnWindows_RejectsScanAndOrphanedFoldersWithDifferentCasingAndSeparators()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        OrphanedFilesConfig config = new()
        {
            Enabled = true,
            ScanDirectories = [@"C:\Downloads"],
            OrphanedDirectory = "c:/downloads",
        };

        Should.Throw<CustomValidationException>(() => config.Validate())
            .Message.ShouldContain("cannot equal scan directory");
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void Validate_OnWindows_RejectsSiblingOverlapWithDifferentCasingAndSeparators()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        OrphanedFilesConfig config = new()
        {
            Enabled = true,
            ScanDirectories = [@"C:\media"],
            OrphanedDirectory = @"C:\orphaned-a",
        };
        OrphanedFilesConfig sibling = new()
        {
            Enabled = true,
            ScanDirectories = ["c:/media/movies"],
            OrphanedDirectory = @"C:\orphaned-b",
        };

        Should.Throw<CustomValidationException>(() => config.Validate([sibling]))
            .Message.ShouldContain("Path overlap detected");
    }
}
