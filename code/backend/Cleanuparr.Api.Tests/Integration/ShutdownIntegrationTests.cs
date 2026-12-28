using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Cleanuparr.Api.DependencyInjection;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.Configuration.BlacklistSync;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Cleanuparr.Persistence.Models.Configuration.Seeker;
using Cleanuparr.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Integration;

public sealed class ShutdownIntegrationTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"cleanuparr-shutdown-{Guid.NewGuid():N}.db");
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly List<TcpClient> _acceptedClients = [];
    private readonly CancellationTokenSource _acceptCts = new();

    public void Dispose()
    {
        _acceptCts.Cancel();
        _listener.Stop();
        foreach (TcpClient client in _acceptedClients)
        {
            client.Dispose();
        }
        _acceptCts.Dispose();
        if (File.Exists(_dbPath))
        {
            File.Delete(_dbPath);
        }
    }

    [Fact]
    public async Task StopAsync_EndsWellBelowTheShutdownTimeout_WhenAClientNeverAnswers()
    {
        Constants.ShutdownTimeout.ShouldBe(TimeSpan.FromSeconds(8));

        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        TaskCompletionSource accepted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = AcceptConnectionsAsync(accepted);

        SeedDatabase(port);

        IHost host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.Configure<HostOptions>(options => options.ShutdownTimeout = Constants.ShutdownTimeout);
                services.AddLogging();
                services.AddDbContext<DataContext>(options => options.UseSqlite($"Data Source={_dbPath}"));
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton(Substitute.For<IDryRunInterceptor>());
                IDynamicHttpClientProvider httpClientProvider = Substitute.For<IDynamicHttpClientProvider>();
                httpClientProvider
                    .CreateClient(Arg.Any<DownloadClientConfig>())
                    .Returns(_ => new HttpClient { Timeout = Timeout.InfiniteTimeSpan });
                services.AddSingleton(httpClientProvider);
                services.AddScoped<IDownloadServiceFactory, DownloadServiceFactory>();
                services.AddSingleton<IHealthCheckService, HealthCheckService>();
                services.AddQuartzServices(new ConfigurationBuilder().Build());
                services.AddHostedService<HealthCheckBackgroundService>();
            })
            .Build();
        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Stopwatch stopwatch = Stopwatch.StartNew();
        await host.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        stopwatch.Stop();
        host.Dispose();

        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(4));
    }

    private async Task AcceptConnectionsAsync(TaskCompletionSource accepted)
    {
        try
        {
            while (!_acceptCts.IsCancellationRequested)
            {
                TcpClient client = await _listener.AcceptTcpClientAsync(_acceptCts.Token);
                lock (_acceptedClients)
                {
                    _acceptedClients.Add(client);
                }
                accepted.TrySetResult();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
    }

    private void SeedDatabase(int port)
    {
        DbContextOptions<DataContext> options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;

        using DataContext context = new(options);
        context.Database.EnsureCreated();

        context.GeneralConfigs.Add(new GeneralConfig
        {
            Id = Guid.NewGuid(),
            DryRun = false,
            IgnoredDownloads = [],
            Log = new LoggingConfig()
        });
        context.ArrConfigs.AddRange(
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Sonarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Radarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Lidarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Readarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Whisparr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Sportarr, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.LazyLibrarian, Instances = [], FailedImportMaxStrikes = 3 },
            new ArrConfig { Id = Guid.NewGuid(), Type = InstanceType.Chaptarr, Instances = [], FailedImportMaxStrikes = 3 });
        context.QueueCleanerConfigs.Add(new QueueCleanerConfig
        {
            Id = Guid.NewGuid(),
            IgnoredDownloads = [],
            FailedImport = new FailedImportConfig()
        });
        context.ContentBlockerConfigs.Add(new ContentBlockerConfig
        {
            Id = Guid.NewGuid(),
            IgnoredDownloads = [],
            DeletePrivate = false,
            Sonarr = new BlocklistSettings { Enabled = false },
            Radarr = new BlocklistSettings { Enabled = false },
            Lidarr = new BlocklistSettings { Enabled = false },
            Readarr = new BlocklistSettings { Enabled = false },
            Whisparr = new BlocklistSettings { Enabled = false },
            Sportarr = new BlocklistSettings { Enabled = false },
            LazyLibrarian = new BlocklistSettings { Enabled = false },
            Chaptarr = new BlocklistSettings { Enabled = false }
        });
        context.DownloadCleanerConfigs.Add(new DownloadCleanerConfig
        {
            Id = Guid.NewGuid(),
            IgnoredDownloads = []
        });
        context.BlacklistSyncConfigs.Add(new BlacklistSyncConfig
        {
            Id = Guid.NewGuid(),
            Enabled = false,
            CronExpression = "0 0 * * * ?"
        });
        context.SeekerConfigs.Add(new SeekerConfig
        {
            Id = Guid.NewGuid(),
            SearchEnabled = false,
            ProactiveSearchEnabled = false
        });
        context.DownloadClients.Add(new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Never answers",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri($"http://127.0.0.1:{port}"),
            Username = "admin",
            Password = "admin"
        });
        context.SaveChanges();
    }
}
