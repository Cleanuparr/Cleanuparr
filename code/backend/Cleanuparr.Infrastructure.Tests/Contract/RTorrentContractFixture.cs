using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

/// <summary>
/// Runs one real rTorrent container and keeps a client on it.
/// </summary>
public sealed class RTorrentContractFixture : IAsyncLifetime
{
    private const int WebPort = 80;

    private IContainer? _container;
    private HttpClient? _http;

    public string? UnavailableReason { get; private set; }

    public RTorrentClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        try
        {
            _container = new ContainerBuilder("lscr.io/linuxserver/rutorrent:latest")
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
            UnavailableReason = $"Docker or rTorrent is unavailable: {exception.Message}";
            return;
        }

        DownloadClientConfig config = new()
        {
            Name = "rtorrent-contract",
            TypeName = DownloadClientTypeName.rTorrent,
            Type = DownloadClientType.Torrent,
            Host = new Uri($"http://{_container.Hostname}:{_container.GetMappedPublicPort(WebPort)}/RPC2")
        };

        _http = new HttpClient();
        Client = new RTorrentClient(config, _http);

        await WaitForRpcAsync();
    }

    private async Task WaitForRpcAsync()
    {
        for (int attempt = 0; attempt < 60; attempt++)
        {
            try
            {
                if (!string.IsNullOrEmpty(await Client.GetVersionAsync()))
                {
                    return;
                }
            }
            catch (Exception)
            {
                // The web server answers before rTorrent itself is ready.
            }

            await Task.Delay(500);
        }

        throw new InvalidOperationException("rTorrent XML-RPC never answered.");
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
