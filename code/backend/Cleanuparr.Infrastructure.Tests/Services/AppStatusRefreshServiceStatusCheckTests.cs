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

public sealed class AppStatusRefreshServiceStatusCheckTests : IDisposable
{
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly FakeHttpMessageHandler _httpHandler = new();
    private readonly AppStatusSnapshot _snapshot = new();
    private readonly IStatusNotifier _statusNotifier = Substitute.For<IStatusNotifier>();
    private readonly SqliteTestDatabase _database = SqliteTestDatabase.Create("status-check");
    private readonly ServiceProvider _provider;
    private readonly IHttpClientFactory _httpClientFactory;

    public AppStatusRefreshServiceStatusCheckTests()
    {
        using (DataContext context = _database.CreateContext<DataContext>())
        {
            context.Database.Migrate();
            GeneralConfig config = context.GeneralConfigs.First();
            config.StatusCheckEnabled = false;
            context.SaveChanges();
        }

        _provider = new ServiceCollection()
            .AddScoped(_ => _database.CreateContext<DataContext>())
            .AddSingleton(Substitute.For<INotificationPublisher>())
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
    public async Task DisabledStatusCheck_SendsNoRequest_AndResumesWhenReenabled()
    {
        TaskCompletionSource<bool> firstBroadcast = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _statusNotifier
            .NotifyAppStatusAsync(Arg.Any<Cleanuparr.Infrastructure.Models.AppStatus>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                firstBroadcast.TrySetResult(true);
                return Task.CompletedTask;
            });
        _snapshot.UpdateLatestVersion("9.9.9", out _);
        _httpHandler.SetupResponse((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"version":"1.0.0"}""", Encoding.UTF8, "application/json"),
        }));

        using AppStatusRefreshService service = new(
            NullLogger<AppStatusRefreshService>.Instance,
            _statusNotifier,
            _httpClientFactory,
            _snapshot,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true },
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _timeProvider);
        await service.StartAsync(CancellationToken.None);
        _timeProvider.Advance(TimeSpan.FromSeconds(6));

        await firstBroadcast.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _httpHandler.CapturedRequests.ShouldBeEmpty();
        _snapshot.Current.LatestVersion.ShouldBeNull();

        await SetStatusCheckEnabledAsync(true);
        for (int attempt = 0; attempt < 500 && _httpHandler.CapturedRequests.Count is 0; attempt++)
        {
            _timeProvider.Advance(TimeSpan.FromMinutes(11));
            await Task.Delay(20);
        }

        for (int attempt = 0; attempt < 250 && _snapshot.Current.LatestVersion is null; attempt++)
        {
            await Task.Delay(20);
        }

        _httpHandler.CapturedRequests.ShouldHaveSingleItem();
        _snapshot.Current.LatestVersion.ShouldBe("1.0.0");
        await service.StopAsync(CancellationToken.None);
    }

    private async Task SetStatusCheckEnabledAsync(bool enabled)
    {
        await using AsyncServiceScope scope = _provider.CreateAsyncScope();
        DataContext context = scope.ServiceProvider.GetRequiredService<DataContext>();
        GeneralConfig config = await context.GeneralConfigs.FirstAsync();
        config.StatusCheckEnabled = enabled;
        await context.SaveChangesAsync();
    }
}
