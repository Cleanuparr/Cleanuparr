using System.Net;
using System.Text;
using System.Text.Json;
using Cleanuparr.Infrastructure.Features.Notifications;
using Cleanuparr.Infrastructure.Realtime;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Services;

public sealed class AppStatusUpdateNotificationTests : IDisposable
{
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(11);

    private readonly INotificationPublisher _publisher = Substitute.For<INotificationPublisher>();
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly FakeHttpMessageHandler _httpHandler = new();
    private readonly AppStatusSnapshot _snapshot = new();
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create("update-available");
    private readonly ServiceProvider _provider;
    private readonly IHttpClientFactory _httpClientFactory;

    public AppStatusUpdateNotificationTests()
    {
        using (DataContext context = _database.CreateContext<DataContext>())
        {
            context.Database.Migrate();
        }

        _provider = new ServiceCollection()
            .AddScoped(_ => _database.CreateContext<DataContext>())
            .AddSingleton(_publisher)
            .BuildServiceProvider();

        _httpClientFactory = Substitute.For<IHttpClientFactory>();
        _httpClientFactory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(_httpHandler, false));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _database.Dispose();
    }

    [Fact]
    public async Task Refresh_LatestNewerThanCurrent_NotifiesOnceAndStoresVersion()
    {
        // Arrange
        _snapshot.UpdateCurrentVersion("v1.0.0", out _);
        SetupLatest("v2.0.0");

        // Act
        await RunRefreshesAsync(2);

        // Assert
        await _publisher.Received(1).NotifyUpdateAvailable("v1.0.0", "v2.0.0");
        (await LoadAsync()).LastNotifiedUpdateVersion.ShouldBe("v2.0.0");
    }

    [Fact]
    public async Task Refresh_LatestAlreadyNotifiedBeforeRestart_DoesNotNotifyAgain()
    {
        // Arrange
        await SetLastNotifiedAsync("v2.0.0");
        _snapshot.UpdateCurrentVersion("v1.0.0", out _);
        SetupLatest("v2.0.0");

        // Act
        await RunRefreshesAsync(1);

        // Assert
        await _publisher.DidNotReceiveWithAnyArgs().NotifyUpdateAvailable(default!, default!);
    }

    [Fact]
    public async Task Refresh_LatestEqualsCurrent_DoesNotNotify()
    {
        // Arrange
        _snapshot.UpdateCurrentVersion("v2.0.0", out _);
        SetupLatest("v2.0.0");

        // Act
        await RunRefreshesAsync(1);

        // Assert
        await _publisher.DidNotReceiveWithAnyArgs().NotifyUpdateAvailable(default!, default!);
        (await LoadAsync()).LastNotifiedUpdateVersion.ShouldBeNull();
    }

    [Fact]
    public async Task Refresh_NewerVersionAfterNotified_NotifiesAgain()
    {
        // Arrange
        await SetLastNotifiedAsync("v2.0.0");
        _snapshot.UpdateCurrentVersion("v1.0.0", out _);
        SetupLatest("v3.0.0");

        // Act
        await RunRefreshesAsync(2);

        // Assert
        await _publisher.Received(1).NotifyUpdateAvailable("v1.0.0", "v3.0.0");
        (await LoadAsync()).LastNotifiedUpdateVersion.ShouldBe("v3.0.0");
    }

    private void SetupLatest(string version)
    {
        string body = JsonSerializer.Serialize(new { version });
        _httpHandler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }));
    }

    /// <summary>
    /// Runs the service until it has requested the status the given number of times.
    /// The next request starts only after the previous refresh finished, so the last one proves the rest completed.
    /// </summary>
    private async Task RunRefreshesAsync(int requests)
    {
        using AppStatusRefreshService service = new(
            NullLogger<AppStatusRefreshService>.Instance,
            Substitute.For<IStatusNotifier>(),
            _httpClientFactory,
            _snapshot,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _timeProvider);

        await service.StartAsync(CancellationToken.None);

        for (int attempt = 0; attempt < 500 && _httpHandler.CapturedRequests.Count < requests; attempt++)
        {
            _timeProvider.Advance(Step);
            await Task.Delay(20);
        }

        _httpHandler.CapturedRequests.Count.ShouldBe(requests);

        // the last refresh may still be persisting
        await Task.Delay(200);
        await service.StopAsync(CancellationToken.None);
    }

    private async Task SetLastNotifiedAsync(string version)
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        DataContext context = scope.ServiceProvider.GetRequiredService<DataContext>();
        GeneralConfig config = await context.GeneralConfigs.FirstAsync();
        config.LastNotifiedUpdateVersion = version;
        await context.SaveChangesAsync();
    }

    private async Task<GeneralConfig> LoadAsync()
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        DataContext context = scope.ServiceProvider.GetRequiredService<DataContext>();
        return await context.GeneralConfigs.AsNoTracking().FirstAsync();
    }
}
