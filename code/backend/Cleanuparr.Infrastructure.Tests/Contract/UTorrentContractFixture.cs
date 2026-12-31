using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.UTorrent;
using Cleanuparr.Persistence.Models.Configuration;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

/// <summary>
/// Runs one real uTorrent container and keeps an authenticated client on it.
/// </summary>
public sealed class UTorrentContractFixture : IAsyncLifetime
{
    private const int WebPort = 8080;

    private IContainer? _container;
    private HttpClient? _http;
    private MemoryCache? _cache;

    public string? UnavailableReason { get; private set; }

    public UTorrentClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        try
        {
            _container = new ContainerBuilder("ekho/utorrent:latest")
                .WithPortBinding(WebPort, true)
                .WithEnvironment("UID", "1000")
                .WithEnvironment("GID", "1000")
                .WithEnvironment("dir_root", "/downloads")
                .WithEnvironment("dir_active", "/downloads")
                .WithEnvironment("dir_completed", "/downloads")
                .WithEnvironment("dir_download", "/downloads")
                .WithTmpfsMount("/downloads")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                    .ForPort(WebPort)
                    .ForPath("/gui/")
                    .ForStatusCodeMatching(_ => true)))
                .Build();

            await _container.StartAsync();

            DownloadClientConfig config = new()
            {
                Name = "utorrent-contract",
                TypeName = DownloadClientTypeName.uTorrent,
                Type = DownloadClientType.Torrent,
                Host = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(WebPort)}"),
                Username = "admin",
                Password = string.Empty
            };

            _http = new HttpClient();
            _cache = new MemoryCache(new MemoryCacheOptions());
            ILoggerFactory loggerFactory = NullLoggerFactory.Instance;
            UTorrentHttpService httpService = new(_http, config, loggerFactory.CreateLogger<UTorrentHttpService>());
            UTorrentAuthenticator authenticator = new(
                _cache,
                httpService,
                config,
                loggerFactory.CreateLogger<UTorrentAuthenticator>(),
                TimeProvider.System);
            UTorrentResponseParser responseParser = new(loggerFactory.CreateLogger<UTorrentResponseParser>());
            Client = new UTorrentClient(
                config,
                authenticator,
                httpService,
                responseParser,
                loggerFactory.CreateLogger<UTorrentClient>());

            await WaitForLoginAsync();
        }
        catch (Exception exception)
        {
            UnavailableReason = $"Docker or uTorrent is unavailable: {exception.Message}";
        }
    }

    private async Task WaitForLoginAsync()
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                if (await Client.LoginAsync())
                {
                    return;
                }
            }
            catch (Exception)
            {
                // The Web UI answers before the daemon is ready.
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException("uTorrent Web UI never accepted the login.");
    }

    public async Task DisposeAsync()
    {
        _http?.Dispose();
        _cache?.Dispose();

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
