using System.Net;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

/// <summary>
/// Runs one real Deluge container and keeps a connected client on it.
/// </summary>
public sealed class DelugeContractFixture : IAsyncLifetime
{
    private const int WebPort = 8112;
    private const string Password = "deluge";

    private IContainer? _container;
    private HttpClient? _http;

    public string? UnavailableReason { get; private set; }

    public DelugeClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        try
        {
            _container = new ContainerBuilder("lscr.io/linuxserver/deluge:2.1.1")
                .WithPortBinding(WebPort, true)
                .WithEnvironment("PUID", "1000")
                .WithEnvironment("PGID", "1000")
                .WithTmpfsMount("/config")
                .WithTmpfsMount("/downloads")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request
                    .ForPort(WebPort)
                    .ForPath("/")
                    .ForStatusCodeMatching(_ => true)))
                .Build();

            await _container.StartWithRetryAsync();
        }
        catch (Exception exception)
        {
            UnavailableReason = $"Docker or Deluge is unavailable: {exception.Message}";
            return;
        }

        DownloadClientConfig config = new()
        {
            Name = "deluge-contract",
            TypeName = DownloadClientTypeName.Deluge,
            Type = DownloadClientType.Torrent,
            Host = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(WebPort)}"),
            Password = Password
        };

        _http = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        Client = new DelugeClient(config, _http);

        await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                if (await Client.LoginAsync() && (await Client.IsConnected() || await Client.Connect()))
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

        throw new InvalidOperationException("Deluge Web UI never connected to its daemon.");
    }

    public async Task DisposeAsync()
    {
        _http?.Dispose();

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
