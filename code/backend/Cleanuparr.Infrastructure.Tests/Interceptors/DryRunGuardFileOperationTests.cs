using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Interceptors;

public sealed class DryRunGuardFileOperationTests
{
    [Fact]
    public void TryDeleteFiles_WithPinnedDryRun_ThrowsAndKeepsPaths()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "cleanuparr-dry-run-guard", Guid.NewGuid().ToString("N"));
        string file = Path.Combine(tempRoot, "file.mkv");
        string directory = Path.Combine(tempRoot, "folder");
        Directory.CreateDirectory(directory);
        File.WriteAllText(file, "x");

        try
        {
            TestDownloadService service = new(CreateConfig(tempRoot));
            ContextProvider.SetDryRun(true);

            Should.Throw<DryRunViolationException>(() => service.Delete(file));
            Should.Throw<DryRunViolationException>(() => service.Delete(directory));

            File.Exists(file).ShouldBeTrue();
            Directory.Exists(directory).ShouldBeTrue();
        }
        finally
        {
            ContextProvider.SetDryRun(false);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task OrphanedFilesService_WithPinnedDryRun_KeepsMoveAndPurgeEntries()
    {
        DataContext dataContext = TestDataContextFactory.Create();
        string tempRoot = Path.Combine(Path.GetTempPath(), "cleanuparr-dry-run-guard", Guid.NewGuid().ToString("N"));
        string scanDir = Path.Combine(tempRoot, "downloads");
        string orphanedDir = Path.Combine(tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        string scanEntry = Path.Combine(scanDir, "orphan.mkv");
        string agedEntry = Path.Combine(orphanedDir, "aged.mkv");
        File.WriteAllText(scanEntry, "x");
        File.WriteAllText(agedEntry, "old");

        DateTimeOffset now = DateTimeOffset.UtcNow.AddMinutes(10);
        File.SetLastWriteTimeUtc(agedEntry, now.AddHours(-48).UtcDateTime);
        FakeTimeProvider timeProvider = new(now);

        DownloadClientConfig clientConfig = TestDataContextFactory.AddDownloadClient(dataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            dataContext,
            clientConfig,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            purgeAfterHours: 24);

        IMockDownloadService downloadService = Substitute.For<IMockDownloadService>();
        downloadService.ClientConfig.Returns(clientConfig);
        downloadService.GetAllDownloadsLite().Returns([]);
        downloadService.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));

        ILogger<OrphanedFilesCleanupService> logger = Substitute.For<ILogger<OrphanedFilesCleanupService>>();
        OrphanedFilesCleanupService service = new(
            logger,
            dataContext,
            timeProvider,
            new PassThroughDryRunInterceptor(),
            Substitute.For<IEventPublisher>());

        try
        {
            ContextProvider.SetDryRun(true);

            await service.ProcessAsync([downloadService], CancellationToken.None);

            File.Exists(scanEntry).ShouldBeTrue();
            File.Exists(agedEntry).ShouldBeTrue();
            File.Exists(Path.Combine(orphanedDir, "orphan.mkv")).ShouldBeFalse();
            logger.ReceivedCalls()
                .SelectMany(call => call.GetArguments())
                .OfType<DryRunViolationException>()
                .Select(exception => exception.Message)
                .ShouldBe(
                [
                    "MoveToOrphanedDirectory was refused because this run is a dry run",
                    "DeleteOrphanedEntry was refused because this run is a dry run",
                ]);
        }
        finally
        {
            ContextProvider.SetDryRun(false);
            dataContext.Dispose();
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static DownloadClientConfig CreateConfig(string tempRoot) => new()
    {
        Name = "test",
        TypeName = DownloadClientTypeName.qBittorrent,
        Type = DownloadClientType.Torrent,
        Host = new Uri("http://localhost:8090"),
        DownloadDirectoryTarget = tempRoot,
    };

    private sealed class TestDownloadService : DownloadService
    {
        public TestDownloadService(DownloadClientConfig config)
            : base(
                Substitute.For<ILogger<DownloadService>>(),
                CreateHttpClientProvider(),
                config)
        {
        }

        public bool Delete(string path)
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
