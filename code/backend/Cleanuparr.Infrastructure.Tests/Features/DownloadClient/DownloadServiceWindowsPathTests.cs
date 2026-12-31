using System.Diagnostics;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

[Collection("ConfigPathState")]
public sealed class DownloadServiceWindowsPathTests : IDisposable
{
    private readonly string _previousConfigPath;
    private readonly string _root;
    private readonly string _configDir;
    private readonly string _jobDir;
    private readonly TestDownloadService _service;

    public DownloadServiceWindowsPathTests()
    {
        _previousConfigPath = ConfigurationPathProvider.GetConfigPath();
        _root = Directory.CreateTempSubdirectory("cleanuparr-guard-windows-").FullName;
        _configDir = Path.Combine(_root, "config");
        string downloadsDir = Path.Combine(_root, "downloads");
        _jobDir = Path.Combine(downloadsDir, "job");
        Directory.CreateDirectory(_configDir);
        Directory.CreateDirectory(_jobDir);
        ConfigurationPathProvider.SetConfigPath(_configDir);

        DownloadClientConfig config = new()
        {
            Id = Guid.NewGuid(),
            Name = "test",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost:8090"),
            DownloadDirectoryTarget = downloadsDir,
        };
        _service = new TestDownloadService(config);
    }

    public void Dispose()
    {
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void IsProtectedPath_OnWindows_ProtectsDriveRootInAnyForm()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        _service.IsProtectedPath(@"C:\").ShouldBeTrue();
        _service.IsProtectedPath("c:\\").ShouldBeTrue();
        _service.IsProtectedPath("C:/").ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void IsProtectedPath_OnWindows_ProtectsUncShareRoot()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        _service.IsProtectedPath(@"\\server\share").ShouldBeTrue();
        _service.IsProtectedPath(@"\\server\share\").ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void IsProtectedPath_OnWindows_ProtectsConfigFolderInDifferentCasingAndWithTrailingBackslash()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");

        _service.IsProtectedPath(_configDir).ShouldBeTrue();
        _service.IsProtectedPath(_configDir.ToUpperInvariant()).ShouldBeTrue();
        _service.IsProtectedPath(_configDir + "\\").ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void TryDeleteFiles_OnWindows_RefusesConfigPathWithOtherCasingForwardSlashesAndTrailingBackslash()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string configFile = Path.Combine(_configDir, "cleanuparr.json");
        File.WriteAllText(configFile, "content");

        _service.TryDelete(configFile.ToUpperInvariant()).ShouldBeFalse();
        _service.TryDelete(configFile.Replace('\\', '/')).ShouldBeFalse();
        _service.TryDelete(_configDir.Replace('\\', '/')).ShouldBeFalse();
        _service.TryDelete(_configDir + "\\").ShouldBeFalse();
        _service.TryDelete(_configDir).ShouldBeFalse();

        File.Exists(configFile).ShouldBeTrue();
        Directory.Exists(_configDir).ShouldBeTrue();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void TryDeleteFiles_OnWindows_DeletesPathsInsideDownloadTargetWithForwardSlashAndTrailingBackslash()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = Path.Combine(_jobDir, "file.mkv");
        File.WriteAllText(file, "x");

        _service.TryDelete(file.Replace('\\', '/')).ShouldBeTrue();
        File.Exists(file).ShouldBeFalse();

        string nestedDir = Path.Combine(_jobDir, "nested");
        Directory.CreateDirectory(nestedDir);
        File.WriteAllText(Path.Combine(nestedDir, "other.mkv"), "x");

        _service.TryDelete(nestedDir + "\\").ShouldBeTrue();
        Directory.Exists(nestedDir).ShouldBeFalse();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public void IsProtectedPath_OnWindows_ResolvesJunctionToProtectedFolder()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string configFile = Path.Combine(_configDir, "job.mkv");
        File.WriteAllText(configFile, "x");
        string junction = Path.Combine(_root, "linked-config");
        CreateJunction(junction, _configDir);

        try
        {
            string pathThroughJunction = Path.Combine(junction, "job.mkv");

            _service.IsProtectedPath(pathThroughJunction).ShouldBeTrue();
            _service.TryDelete(pathThroughJunction).ShouldBeFalse();
            File.Exists(configFile).ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(junction))
            {
                Directory.Delete(junction);
            }
        }
    }

    private static void CreateJunction(string linkPath, string targetPath)
    {
        ProcessStartInfo startInfo = new("cmd.exe")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(linkPath);
        startInfo.ArgumentList.Add(targetPath);

        using Process process = Process.Start(startInfo)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.ShouldBe(0, $"{output}{error}");
    }

    private sealed class TestDownloadService : DownloadService
    {
        public TestDownloadService(DownloadClientConfig config)
            : base(
                Substitute.For<ILogger<DownloadService>>(),
                CreateHttpClientProvider(),
                config)
        {
        }

        public bool TryDelete(string path)
        {
            return TryDeleteFiles(path, failOnNotFound: false);
        }

        public override Task LoginAsync()
        {
            return Task.CompletedTask;
        }

        public override Task<HealthCheckResult> HealthCheckAsync()
        {
            return Task.FromResult(new HealthCheckResult());
        }

        public override Task DeleteDownload(IDownloadItem item, bool deleteSourceFiles)
        {
            return Task.CompletedTask;
        }

        private static IDynamicHttpClientProvider CreateHttpClientProvider()
        {
            IDynamicHttpClientProvider provider = Substitute.For<IDynamicHttpClientProvider>();
            provider.CreateClient(Arg.Any<DownloadClientConfig>()).Returns(new HttpClient());
            return provider;
        }
    }
}
