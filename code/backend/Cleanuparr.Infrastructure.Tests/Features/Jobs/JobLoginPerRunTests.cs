using Cleanuparr.Domain.Entities.Arr;
using Cleanuparr.Domain.Entities.Arr.Queue;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Arr.Interfaces;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;
using MalwareBlockerJob = Cleanuparr.Infrastructure.Features.Jobs.MalwareBlocker;
using QueueCleanerJob = Cleanuparr.Infrastructure.Features.Jobs.QueueCleaner;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public sealed class JobLoginPerRunTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;
    private readonly ILogger<MalwareBlockerJob> _malwareBlockerLogger;
    private readonly ILogger<QueueCleanerJob> _queueCleanerLogger;

    public JobLoginPerRunTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
        _malwareBlockerLogger = _fixture.CreateLogger<MalwareBlockerJob>();
        _queueCleanerLogger = _fixture.CreateLogger<QueueCleanerJob>();
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task MalwareBlocker_WithThreeEnabledArrInstances_LogsInOncePerRun()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        EnableSonarrBlocklist();
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-three:8989");

        IMockDownloadService downloadService = CreateDownloadService(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        MalwareBlockerJob sut = CreateMalwareBlocker();

        await sut.ExecuteAsync();

        await downloadService.Received(1).LoginAsync();
        _fixture.DownloadServiceFactory.Received(1).GetDownloadService(Arg.Any<DownloadClientConfig>());
        downloadService.Received(1).Dispose();
    }

    [Fact]
    public async Task QueueCleaner_WithThreeEnabledArrInstances_LogsInOncePerRun()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-three:8989");

        IMockDownloadService downloadService = CreateDownloadService(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);
        _fixture.ForceImportService
            .ReconcileAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<IReadOnlySet<string>>())
            .Returns(Task.CompletedTask);

        QueueCleanerJob sut = CreateQueueCleaner();

        await sut.ExecuteAsync();

        await downloadService.Received(1).LoginAsync();
        _fixture.DownloadServiceFactory.Received(1).GetDownloadService(Arg.Any<DownloadClientConfig>());
        downloadService.Received(1).Dispose();
    }

    [Fact]
    public async Task QueueCleaner_WhenOneClientFailsToDispose_StillDisposesTheOthers()
    {
        DownloadClientConfig firstClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig secondClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");

        IMockDownloadService firstService = CreateDownloadService(firstClient);
        firstService.When(service => service.Dispose()).Do(_ => throw new InvalidOperationException("dispose failed"));
        IMockDownloadService secondService = CreateDownloadService(secondClient);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(firstService, secondService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        QueueCleanerJob sut = CreateQueueCleaner();

        await sut.ExecuteAsync();

        firstService.Received(1).Dispose();
        secondService.Received(1).Dispose();
        _queueCleanerLogger.HasLogContaining(LogLevel.Error, "Failed to dispose download service", count: 1).ShouldBeTrue();
    }

    [Fact]
    public async Task QueueCleaner_WhenClientLoginFails_SkipsClientForWholeRunAndLogsOnce()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        IMockDownloadService downloadService = CreateDownloadService(client);
        downloadService.LoginAsync().Returns(Task.FromException(new InvalidOperationException("client unreachable")));
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);

        QueueCleanerJob sut = CreateQueueCleaner();

        await sut.ExecuteAsync();

        await downloadService.Received(1).LoginAsync();
        _queueCleanerLogger.HasLogContaining(LogLevel.Error, "Error creating download service", count: 1).ShouldBeTrue();
        downloadService.Received(1).Dispose();
    }

    [Fact]
    public async Task QueueCleaner_WhenInstanceThrows_DisposesServicesOnce()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        IMockDownloadService downloadService = CreateDownloadService(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns(Task.FromException<List<QueueRecord>>(new InvalidOperationException("arr failed")));

        QueueCleanerJob sut = CreateQueueCleaner();

        await sut.ExecuteAsync();

        downloadService.Received(1).Dispose();
    }

    [Fact]
    public async Task QueueCleaner_WhenCancelledDuringInstance_DisposesServicesOnce()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        IMockDownloadService downloadService = CreateDownloadService(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        using CancellationTokenSource cts = new();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<CancellationToken>())
            .Returns(async _ =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, cts.Token);
                return new List<QueueRecord>();
            });

        QueueCleanerJob sut = CreateQueueCleaner();

        Task execute = sut.ExecuteAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));

        downloadService.Received(1).Dispose();
    }

    [Fact]
    public async Task QueueCleaner_WhenLoginCancelled_DisposesInitializedServices()
    {
        DownloadClientConfig clientA = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "client-a");
        DownloadClientConfig clientB = TestDataContextFactory.AddDownloadClient(
            _fixture.DataContext, name: "client-b", typeName: DownloadClientTypeName.Deluge);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext);

        IMockDownloadService serviceA = CreateDownloadService(clientA);
        IMockDownloadService serviceB = CreateDownloadService(clientB);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        serviceB.LoginAsync().Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });
        int factoryCalls = 0;
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(_ => ++factoryCalls == 1 ? serviceA : serviceB);

        using CancellationTokenSource cts = new();
        QueueCleanerJob sut = CreateQueueCleaner();

        Task execute = sut.ExecuteAsync(cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => execute.WaitAsync(TimeSpan.FromSeconds(30)));
        serviceA.Received(1).Dispose();
        serviceB.Received(1).Dispose();
    }

    [Fact]
    public async Task QueueCleaner_AcrossTwoRuns_LogsInAndDisposesOncePerRun()
    {
        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-one:8989");
        TestDataContextFactory.AddSonarrInstance(_fixture.DataContext, "http://sonarr-two:8989");

        IMockDownloadService downloadService = CreateDownloadService(client);
        _fixture.DownloadServiceFactory
            .GetDownloadService(Arg.Any<DownloadClientConfig>())
            .Returns(downloadService);

        IArrClient arrClient = Substitute.For<IArrClient>();
        _fixture.ArrClientFactory.GetClient(InstanceType.Sonarr, Arg.Any<float>()).Returns(arrClient);
        _fixture.ArrQueueReader
            .ReadAllAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>())
            .Returns([]);
        _fixture.ForceImportService
            .ReconcileAsync(Arg.Any<IArrClient>(), Arg.Any<ArrInstance>(), Arg.Any<IReadOnlySet<string>>())
            .Returns(Task.CompletedTask);

        QueueCleanerJob sut = CreateQueueCleaner();

        await sut.ExecuteAsync();
        await sut.ExecuteAsync();

        await downloadService.Received(2).LoginAsync();
        _fixture.DownloadServiceFactory.Received(2).GetDownloadService(Arg.Any<DownloadClientConfig>());
        downloadService.Received(2).Dispose();
    }

    private IMockDownloadService CreateDownloadService(DownloadClientConfig client)
    {
        IMockDownloadService downloadService = _fixture.CreateMockDownloadService();
        downloadService.ClientConfig.Returns(client);
        downloadService.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        return downloadService;
    }

    private MalwareBlockerJob CreateMalwareBlocker() => new(
        _malwareBlockerLogger,
        _fixture.DataContext,
        _fixture.Cache,
        _fixture.RemovalQueue.Writer,
        _fixture.ArrClientFactory,
        _fixture.ArrQueueReader,
        _fixture.DownloadServiceFactory,
        _fixture.BlocklistProvider,
        _fixture.FileBlockingService,
        _fixture.EventPublisher,
        _fixture.DryRunInterceptor,
        _fixture.ForceImportService,
        _fixture.LazyLibrarianServiceCB);

    private QueueCleanerJob CreateQueueCleaner()
    {
        IConnectivityChecker connectivityChecker = Substitute.For<IConnectivityChecker>();
        connectivityChecker.IsOnlineAsync(Arg.Any<GeneralConfig>(), Arg.Any<CancellationToken>()).Returns(true);

        return new QueueCleanerJob(
            _queueCleanerLogger,
            _fixture.DataContext,
            _fixture.Cache,
            _fixture.RemovalQueue.Writer,
            _fixture.ArrClientFactory,
            _fixture.ArrQueueReader,
            _fixture.DownloadServiceFactory,
            _fixture.EventPublisher,
            _fixture.DryRunInterceptor,
            connectivityChecker,
            _fixture.ForceImportService,
            _fixture.QueueCheckService,
            _fixture.LazyLibrarianServiceQC);
    }

    private void EnableSonarrBlocklist()
    {
        ContentBlockerConfig config = _fixture.DataContext.ContentBlockerConfigs.First();
        config.Sonarr = new BlocklistSettings { Enabled = true };
        _fixture.DataContext.SaveChanges();
    }
}
