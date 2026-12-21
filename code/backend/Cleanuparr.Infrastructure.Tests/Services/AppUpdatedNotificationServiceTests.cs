using Cleanuparr.Infrastructure.Features.Notifications;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Services;

public sealed class AppUpdatedNotificationServiceTests : IDisposable
{
    private readonly INotificationPublisher _publisher = Substitute.For<INotificationPublisher>();
    private readonly AppStatusSnapshot _snapshot = new();
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create("app-updated");
    private readonly ServiceProvider _provider;

    public AppUpdatedNotificationServiceTests()
    {
        using (DataContext context = _database.CreateContext<DataContext>())
        {
            context.Database.Migrate();
        }

        _provider = new ServiceCollection()
            .AddScoped(_ => _database.CreateContext<DataContext>())
            .AddSingleton(_publisher)
            .BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task Start_FirstRun_StoresVersionWithoutNotifying()
    {
        // Arrange
        await SeedAsync(null);
        _snapshot.UpdateCurrentVersion("v2.0.0", out _);

        // Act
        await RunAsync();

        // Assert
        await _publisher.DidNotReceiveWithAnyArgs().NotifyAppUpdated(default!, default!);
        (await LoadAsync()).LastRunVersion.ShouldBe("v2.0.0");
    }

    [Fact]
    public async Task Start_VersionChanged_NotifiesAndStoresVersion()
    {
        // Arrange
        await SeedAsync("v1.0.0");
        _snapshot.UpdateCurrentVersion("v2.0.0", out _);

        // Act
        await RunAsync();

        // Assert
        await _publisher.Received(1).NotifyAppUpdated("v1.0.0", "v2.0.0");
        (await LoadAsync()).LastRunVersion.ShouldBe("v2.0.0");
    }

    [Fact]
    public async Task Start_SameVersion_DoesNothing()
    {
        // Arrange
        await SeedAsync("v2.0.0");
        _snapshot.UpdateCurrentVersion("v2.0.0", out _);

        // Act
        await RunAsync();

        // Assert
        await _publisher.DidNotReceiveWithAnyArgs().NotifyAppUpdated(default!, default!);
        (await LoadAsync()).LastRunVersion.ShouldBe("v2.0.0");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("v0.0.0")]
    public async Task Start_DevVersion_DoesNothing(string? currentVersion)
    {
        // Arrange
        await SeedAsync("v1.0.0");
        _snapshot.UpdateCurrentVersion(currentVersion, out _);

        // Act
        await RunAsync();

        // Assert
        await _publisher.DidNotReceiveWithAnyArgs().NotifyAppUpdated(default!, default!);
        (await LoadAsync()).LastRunVersion.ShouldBe("v1.0.0");
    }

    [Fact]
    public async Task Start_WhenThePublisherThrows_LogsAndKeepsThePreviousVersion()
    {
        // Arrange
        ILogger<AppUpdatedNotificationService> logger = Substitute.For<ILogger<AppUpdatedNotificationService>>();
        _publisher.NotifyAppUpdated(Arg.Any<string>(), Arg.Any<string>())
            .Returns(Task.FromException(new InvalidOperationException("queue closed")));
        await SeedAsync("v1.0.0");
        _snapshot.UpdateCurrentVersion("v2.0.0", out _);

        // Act
        await RunAsync(logger);

        // Assert
        logger.HasLogContaining(LogLevel.Warning, "Failed to check for an app update").ShouldBeTrue();
        (await LoadAsync()).LastRunVersion.ShouldBe("v1.0.0");
    }

    private async Task RunAsync(ILogger<AppUpdatedNotificationService>? logger = null)
    {
        using AppUpdatedNotificationService service = new(
            logger ?? NullLogger<AppUpdatedNotificationService>.Instance,
            _snapshot,
            _provider.GetRequiredService<IServiceScopeFactory>());

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!;
    }

    private async Task SeedAsync(string? lastRunVersion)
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        DataContext context = scope.ServiceProvider.GetRequiredService<DataContext>();
        GeneralConfig config = await context.GeneralConfigs.FirstAsync();
        config.LastRunVersion = lastRunVersion;
        await context.SaveChangesAsync();
    }

    private async Task<GeneralConfig> LoadAsync()
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        DataContext context = scope.ServiceProvider.GetRequiredService<DataContext>();
        return await context.GeneralConfigs.AsNoTracking().FirstAsync();
    }
}
