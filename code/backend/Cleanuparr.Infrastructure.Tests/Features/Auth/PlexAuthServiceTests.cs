using System.Collections.Concurrent;
using System.Net;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Auth;

[Collection("ConfigPathState")]
public sealed class PlexAuthServiceTests : IDisposable
{
    private const int ParallelRequestCount = 16;

    private readonly string _configDir = Path.Combine(Path.GetTempPath(), $"cleanuparr-plex-{Guid.NewGuid():N}");
    private readonly string _previousConfigPath = ConfigurationPathProvider.GetConfigPath();

    public PlexAuthServiceTests()
    {
        Directory.CreateDirectory(_configDir);
        ConfigurationPathProvider.SetConfigPath(_configDir);
    }

    public void Dispose()
    {
        ConfigurationPathProvider.SetConfigPath(_previousConfigPath);

        if (Directory.Exists(_configDir))
        {
            Directory.Delete(_configDir, recursive: true);
        }
    }

    [Fact]
    public async Task ParallelFirstCalls_ReturnTheSameClientId()
    {
        FakeHttpMessageHandler handler = new();
        ConcurrentBag<string> clientIds = new();
        handler.SetupResponse((request, _) =>
        {
            clientIds.Add(request.Headers.GetValues("X-Plex-Client-Identifier").Single());
            HttpResponseMessage response = new(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":123,\"username\":\"user\"}")
            };
            return Task.FromResult(response);
        });

        using Barrier barrier = new(ParallelRequestCount);
        IHttpClientFactory httpClientFactory = new BarrierHttpClientFactory(handler, barrier);
        Task[] tasks = Enumerable.Range(0, ParallelRequestCount).Select(_ => Task.Factory.StartNew(() =>
        {
            PlexAuthService service = new(httpClientFactory, NullLogger<PlexAuthService>.Instance);
            service.GetAccount("token").GetAwaiter().GetResult();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        await Task.WhenAll(tasks);

        clientIds.Count.ShouldBe(ParallelRequestCount);
        clientIds.Distinct().Count().ShouldBe(1);
        string storedId = File.ReadAllText(Path.Combine(_configDir, "plex-client-id.txt")).Trim();
        clientIds.Distinct().Single().ShouldBe(storedId);
    }

    private sealed class BarrierHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;
        private readonly Barrier _barrier;

        public BarrierHttpClientFactory(HttpMessageHandler handler, Barrier barrier)
        {
            _handler = handler;
            _barrier = barrier;
        }

        public HttpClient CreateClient(string name)
        {
            HttpClient client = new(_handler);
            _barrier.SignalAndWait();
            return client;
        }
    }
}
