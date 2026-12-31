using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public sealed class DownloadCleanerLoginCountTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;
    private readonly ILogger<DownloadCleaner> _logger;
    private readonly string _tempRoot;

    public DownloadCleanerLoginCountTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
        _fixture.TimeProvider.SetUtcNow(DateTimeOffset.UtcNow.AddMinutes(2));
        _fixture.DryRunInterceptor.When(x => x.Intercept(Arg.Any<Action>(), Arg.Any<string?>()))
            .Do(ci => ((Action)ci.Args()[0]).Invoke());
        _logger = _fixture.CreateLogger<DownloadCleaner>();
        _tempRoot = Path.Combine(Path.GetTempPath(), "cleanuparr-tests", Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private DownloadCleaner CreateSut()
    {
        return new DownloadCleaner(
            _logger,
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.EventPublisher,
            _fixture.TimeProvider,
            _fixture.SeedingRulesService,
            _fixture.UnlinkedService,
            _fixture.DeadTorrentService,
            _fixture.OrphanedFilesService,
            _fixture.DryRunInterceptor,
            _fixture.ForceImportService,
            _fixture.LazyLibrarianService);
    }

    [Fact]
    public async Task Execute_WithOneDownloadClient_LogsInOnce()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(client);
        downloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        DownloadCleaner sut = CreateSut();

        await sut.ExecuteAsync();

        await downloadService.Received(1).LoginAsync();
        _logger.HasLogContaining(LogLevel.Information, "No seeding downloads found").ShouldBeTrue();
    }

    [Fact]
    public async Task Execute_WhenSeedingDownloadsReadFails_OrphanedFilesStillSeesLoggedInClient()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphanedFile = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphanedFile, "x");

        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSeedingRule(_fixture.DataContext, downloadClientId: client.Id);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, client,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(client);
        downloadService.GetSeedingDownloads(Arg.Any<bool>())
            .Returns(Task.FromException<List<ITorrentItemWrapper>>(new InvalidOperationException("seeding read failed")));
        downloadService.GetAllDownloadsLite().Returns([]);
        downloadService.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        DownloadCleaner sut = CreateSut();

        await sut.ExecuteAsync();

        await downloadService.Received(1).LoginAsync();
        _logger.HasLogContaining(LogLevel.Error, "Failed to get seeding downloads").ShouldBeTrue();
        File.Exists(orphanedFile).ShouldBeFalse();
        Directory.GetFiles(orphanedDir).ShouldContain(f => Path.GetFileName(f) == "orphan.mkv");
    }
}
