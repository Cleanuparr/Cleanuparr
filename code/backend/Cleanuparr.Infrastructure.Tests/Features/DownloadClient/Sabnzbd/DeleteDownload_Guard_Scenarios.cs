using Cleanuparr.Domain.Entities.Sabnzbd;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.Sabnzbd;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Shared.Helpers;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Sabnzbd;

[Collection("ConfigPathState")]
public class DeleteDownload_Guard_Scenarios : SabnzbdServiceTests
{
    public DeleteDownload_Guard_Scenarios(SabnzbdServiceFixture fixture) : base(fixture)
    {
    }

    private static SabnzbdItemWrapper CompletedItem(string storage) =>
        new(new SabnzbdHistorySlot { NzoId = "nzo1", Name = "Test", Status = "Completed", Storage = storage });

    private static DownloadClientConfig ConfigWithTarget(string downloadDirectoryTarget) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test Client",
        TypeName = DownloadClientTypeName.Sabnzbd,
        Type = DownloadClientType.Usenet,
        Enabled = true,
        Host = new Uri("http://localhost:8080"),
        ApiKey = "test-api-key",
        UrlBase = "",
        DownloadDirectoryTarget = downloadDirectoryTarget,
    };

    private async Task AssertRefusedAsync(string storage, DownloadClientConfig? config = null)
    {
        SabnzbdService sut = _fixture.CreateSut(config);

        await Should.ThrowAsync<IOException>(() => sut.DeleteDownload(CompletedItem(storage), true));
        await _fixture.ClientWrapper.DidNotReceive().DeleteFromHistoryAsync(Arg.Any<string>(), Arg.Any<bool>());
    }

    private async Task AssertDeletedAsync(string storage, DownloadClientConfig? config = null)
    {
        SabnzbdService sut = _fixture.CreateSut(config);

        await sut.DeleteDownload(CompletedItem(storage), true);

        await _fixture.ClientWrapper.Received(1).DeleteFromHistoryAsync("nzo1", true);
    }

    [Fact]
    public async Task RelativePath_IsRefused()
    {
        string tempDir = Directory.CreateTempSubdirectory("sabnzbd-guard-relative-").FullName;

        try
        {
            string relativePath = Path.GetRelativePath(Environment.CurrentDirectory, tempDir);

            await AssertRefusedAsync(relativePath);
            Directory.Exists(tempDir).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("parent")]
    [InlineData("inside")]
    public async Task ConfigFolderPaths_AreRefused(string target)
    {
        string previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-config-").FullName;
        string configDir = Path.Combine(baseDir, "config");
        Directory.CreateDirectory(configDir);
        ConfigurationPathProvider.SetConfigPath(configDir);

        try
        {
            string storage = target switch
            {
                "folder" => configDir + Path.DirectorySeparatorChar,
                "parent" => baseDir,
                _ => Path.Combine(configDir, "nested"),
            };
            Directory.CreateDirectory(Path.Combine(configDir, "nested"));

            await AssertRefusedAsync(storage);
            Directory.Exists(storage).ShouldBeTrue();
        }
        finally
        {
            ConfigurationPathProvider.SetConfigPath(previousConfigPath);

            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [Fact]
    public async Task NeighbourOfConfigFolder_IsDeleted()
    {
        string previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-config-neighbour-").FullName;
        string configDir = Path.Combine(baseDir, "config");
        string neighbourDir = Path.Combine(baseDir, "config2");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(neighbourDir);
        await File.WriteAllTextAsync(Path.Combine(neighbourDir, "file.mkv"), "x");
        ConfigurationPathProvider.SetConfigPath(configDir);

        try
        {
            await AssertDeletedAsync(neighbourDir);

            Directory.Exists(neighbourDir).ShouldBeFalse();
            Directory.Exists(configDir).ShouldBeTrue();
        }
        finally
        {
            ConfigurationPathProvider.SetConfigPath(previousConfigPath);

            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [Fact]
    public async Task InsideApplicationFolder_IsRefused()
    {
        string storage = Path.Combine(AppContext.BaseDirectory, $"guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(storage);

        try
        {
            await AssertRefusedAsync(storage);
            Directory.Exists(storage).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(storage))
            {
                Directory.Delete(storage, true);
            }
        }
    }

    [SkippableFact]
    public async Task WindowsPathOnLinux_StillDeletesCompletedJob()
    {
        Skip.If(OperatingSystem.IsWindows(), "Windows paths are rooted on Windows");

        await AssertDeletedAsync(@"D:\downloads\job");
    }

    [Fact]
    public async Task NeighbourOfApplicationFolder_IsDeleted()
    {
        string applicationPath = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string parent = Path.GetDirectoryName(applicationPath)!;
        string neighbourDir = Path.Combine(parent, $"{Path.GetFileName(applicationPath)}-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(neighbourDir);
        await File.WriteAllTextAsync(Path.Combine(neighbourDir, "file.mkv"), "x");

        try
        {
            await AssertDeletedAsync(neighbourDir);

            Directory.Exists(neighbourDir).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(neighbourDir))
            {
                Directory.Delete(neighbourDir, true);
            }
        }
    }

    [Fact]
    public async Task DownloadTarget_IsRefused()
    {
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-guard-target-").FullName;

        try
        {
            await AssertRefusedAsync(targetRoot + Path.DirectorySeparatorChar, ConfigWithTarget(targetRoot));
            Directory.Exists(targetRoot).ShouldBeTrue();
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
    public async Task ParentOfDownloadTarget_IsRefused()
    {
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-target-parent-").FullName;
        string targetRoot = Path.Combine(baseDir, "downloads");
        Directory.CreateDirectory(targetRoot);

        try
        {
            await AssertRefusedAsync(baseDir, ConfigWithTarget(targetRoot));
            Directory.Exists(baseDir).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [Fact]
    public async Task NeighbourOfDownloadTarget_IsDeleted()
    {
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-target-neighbour-").FullName;
        string targetRoot = Path.Combine(baseDir, "downloads");
        string neighbourDir = Path.Combine(baseDir, "downloads2");
        Directory.CreateDirectory(targetRoot);
        Directory.CreateDirectory(neighbourDir);
        await File.WriteAllTextAsync(Path.Combine(neighbourDir, "file.mkv"), "x");

        try
        {
            await AssertDeletedAsync(neighbourDir, ConfigWithTarget(targetRoot));

            Directory.Exists(neighbourDir).ShouldBeFalse();
            Directory.Exists(targetRoot).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [Fact]
    public async Task JobFolderInsideDownloadTarget_IsDeleted()
    {
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-guard-job-").FullName;
        string jobDir = Path.Combine(targetRoot, "job");
        Directory.CreateDirectory(jobDir);
        await File.WriteAllTextAsync(Path.Combine(jobDir, "file.mkv"), "x");

        try
        {
            await AssertDeletedAsync(jobDir, ConfigWithTarget(targetRoot));

            Directory.Exists(jobDir).ShouldBeFalse();
            Directory.Exists(targetRoot).ShouldBeTrue();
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
    public async Task CategoryFolderOutsideDownloadTarget_IsDeleted()
    {
        string targetRoot = Directory.CreateTempSubdirectory("sabnzbd-guard-target-").FullName;
        string categoryDir = Directory.CreateTempSubdirectory("sabnzbd-guard-category-").FullName;
        await File.WriteAllTextAsync(Path.Combine(categoryDir, "file.mkv"), "x");

        try
        {
            await AssertDeletedAsync(categoryDir, ConfigWithTarget(targetRoot));

            Directory.Exists(categoryDir).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(targetRoot))
            {
                Directory.Delete(targetRoot, true);
            }

            if (Directory.Exists(categoryDir))
            {
                Directory.Delete(categoryDir, true);
            }
        }
    }

    [Fact]
    public async Task RelativeDownloadTarget_JobInsideIsDeleted()
    {
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-relative-target-").FullName;
        string jobDir = Path.Combine(baseDir, "job");
        Directory.CreateDirectory(jobDir);
        await File.WriteAllTextAsync(Path.Combine(jobDir, "file.mkv"), "x");
        string relativeTarget = Path.GetRelativePath(Environment.CurrentDirectory, baseDir);
        string relativeJob = Path.Combine(relativeTarget, "job");

        try
        {
            await AssertDeletedAsync(relativeJob, ConfigWithTarget(relativeTarget));

            Directory.Exists(jobDir).ShouldBeFalse();
        }
        finally
        {
            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [Fact]
    public async Task DownloadTargetInsideApplicationFolder_JobInsideIsDeleted()
    {
        string targetRoot = Path.Combine(AppContext.BaseDirectory, $"guard-target-{Guid.NewGuid():N}");
        string jobDir = Path.Combine(targetRoot, "job");
        Directory.CreateDirectory(jobDir);
        await File.WriteAllTextAsync(Path.Combine(jobDir, "file.mkv"), "x");

        try
        {
            await AssertDeletedAsync(jobDir, ConfigWithTarget(targetRoot));

            Directory.Exists(jobDir).ShouldBeFalse();
            Directory.Exists(targetRoot).ShouldBeTrue();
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
    public async Task DownloadTargetContainingConfigFolder_StillProtectsConfigFolder()
    {
        string previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-target-config-").FullName;
        string configDir = Path.Combine(baseDir, "config");
        Directory.CreateDirectory(configDir);
        string filePath = Path.Combine(configDir, "cleanuparr.db");
        await File.WriteAllTextAsync(filePath, "x");
        ConfigurationPathProvider.SetConfigPath(configDir);

        try
        {
            await AssertRefusedAsync(configDir, ConfigWithTarget(baseDir));
            Directory.Exists(configDir).ShouldBeTrue();
            File.Exists(filePath).ShouldBeTrue();
        }
        finally
        {
            ConfigurationPathProvider.SetConfigPath(previousConfigPath);

            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [SkippableFact]
    public async Task LinkedParentIntoConfigFolder_IsRefusedAndFileStays()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-link-config-").FullName;
        string configDir = Path.Combine(baseDir, "config");
        Directory.CreateDirectory(configDir);
        string filePath = Path.Combine(configDir, "job.mkv");
        await File.WriteAllTextAsync(filePath, "x");
        string linkDir = Path.Combine(baseDir, "linked");
        Directory.CreateSymbolicLink(linkDir, configDir);
        ConfigurationPathProvider.SetConfigPath(configDir);

        try
        {
            await AssertRefusedAsync(Path.Combine(linkDir, "job.mkv"));
            File.Exists(filePath).ShouldBeTrue();
        }
        finally
        {
            ConfigurationPathProvider.SetConfigPath(previousConfigPath);

            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [SkippableFact]
    public async Task JobBelowLinkedDownloadFolder_IsDeleted()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-link-downloads-").FullName;
        string realDownloads = Path.Combine(baseDir, "downloads-real");
        string jobDir = Path.Combine(realDownloads, "job");
        Directory.CreateDirectory(jobDir);
        await File.WriteAllTextAsync(Path.Combine(jobDir, "file.mkv"), "x");
        string linkedDownloads = Path.Combine(baseDir, "downloads");
        Directory.CreateSymbolicLink(linkedDownloads, realDownloads);

        try
        {
            await AssertDeletedAsync(Path.Combine(linkedDownloads, "job"), ConfigWithTarget(linkedDownloads));

            Directory.Exists(jobDir).ShouldBeFalse();
            Directory.Exists(linkedDownloads).ShouldBeTrue();
            Directory.Exists(realDownloads).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [SkippableFact]
    public async Task JobPathThatIsALink_DeletesOnlyTheLink()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-link-job-").FullName;
        string realJob = Path.Combine(baseDir, "real-job");
        Directory.CreateDirectory(realJob);
        string filePath = Path.Combine(realJob, "file.mkv");
        await File.WriteAllTextAsync(filePath, "x");
        string linkPath = Path.Combine(baseDir, "job-link");
        Directory.CreateSymbolicLink(linkPath, realJob);

        try
        {
            await AssertDeletedAsync(linkPath);

            Directory.Exists(linkPath).ShouldBeFalse();
            Directory.Exists(realJob).ShouldBeTrue();
            File.Exists(filePath).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(baseDir))
            {
                Directory.Delete(baseDir, true);
            }
        }
    }

    [SkippableFact]
    public void LinkedPathLoop_IsProtected()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        SabnzbdService sut = _fixture.CreateSut();
        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-link-loop-").FullName;
        string first = Path.Combine(baseDir, "first");
        string second = Path.Combine(baseDir, "second");
        Directory.CreateSymbolicLink(first, second);
        Directory.CreateSymbolicLink(second, first);

        try
        {
            sut.IsProtectedPath(Path.Combine(first, "file.mkv")).ShouldBeTrue();
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            Directory.Delete(baseDir);
        }
    }

    [SkippableFact]
    public void DownloadTargetThatCannotBeResolved_ProtectsEveryPath()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string baseDir = Directory.CreateTempSubdirectory("sabnzbd-guard-target-loop-").FullName;
        string first = Path.Combine(baseDir, "first");
        string second = Path.Combine(baseDir, "second");
        string job = Path.Combine(baseDir, "downloads", "job");
        Directory.CreateSymbolicLink(first, second);
        Directory.CreateSymbolicLink(second, first);

        try
        {
            _fixture.CreateSut(ConfigWithTarget(Path.Combine(baseDir, "downloads"))).IsProtectedPath(job).ShouldBeFalse();
            _fixture.CreateSut(ConfigWithTarget(first)).IsProtectedPath(job).ShouldBeTrue();
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
            Directory.Delete(baseDir);
        }
    }

    [Fact]
    public void DownloadTargetContainingApplicationFolder_StillProtectsApplicationFolder()
    {
        string applicationPath = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string parent = Path.GetDirectoryName(applicationPath)!;
        SabnzbdService sut = _fixture.CreateSut(ConfigWithTarget(Path.GetDirectoryName(parent)!));
        string previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        string configDir = Directory.CreateTempSubdirectory("sabnzbd-guard-target-app-").FullName;

        // The default configuration folder is below the application folder and would protect it as well.
        ConfigurationPathProvider.SetConfigPath(configDir);

        try
        {
            sut.IsProtectedPath(applicationPath).ShouldBeTrue();
            sut.IsProtectedPath(parent).ShouldBeTrue();
            sut.IsProtectedPath(Path.Combine(parent, "job")).ShouldBeFalse();
        }
        finally
        {
            ConfigurationPathProvider.SetConfigPath(previousConfigPath);
            Directory.Delete(configDir, true);
        }
    }

    // Only the decision is checked: a real delete here would hit the machine that runs the test.
    [Fact]
    public void RootAndApplicationFolders_AreProtected()
    {
        SabnzbdService sut = _fixture.CreateSut();
        string applicationPath = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

        sut.IsProtectedPath(Path.GetPathRoot(applicationPath)!).ShouldBeTrue();
        sut.IsProtectedPath(applicationPath).ShouldBeTrue();
        sut.IsProtectedPath(Path.GetDirectoryName(applicationPath)!).ShouldBeTrue();
    }
}
