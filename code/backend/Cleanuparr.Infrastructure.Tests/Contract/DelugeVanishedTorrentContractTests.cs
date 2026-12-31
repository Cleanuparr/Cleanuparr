using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Cleanuparr.Infrastructure.Http;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Contract;

public sealed class DelugeVanishedTorrentContractTests : IClassFixture<DelugeContractFixture>
{
    private const string Label = "contract-label";

    private readonly DelugeContractFixture _fixture;

    public DelugeVanishedTorrentContractTests(DelugeContractFixture fixture)
    {
        _fixture = fixture;
    }

    [SkippableFact]
    public async Task DeleteDownload_UnknownHash_ReportsNotFound()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        await Should.ThrowAsync<DownloadNotFoundException>(
            () => CreateService().DeleteDownload(CreateMissingTorrent(), false));
    }

    [SkippableFact]
    public async Task StopDownload_UnknownHash_ReportsNotFound()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        await Should.ThrowAsync<DownloadNotFoundException>(
            () => CreateService().StopDownload(CreateMissingTorrent()));
    }

    [SkippableFact]
    public async Task ChangeCategory_UnknownHash_ReportsNotFound()
    {
        Skip.If(_fixture.UnavailableReason is not null, _fixture.UnavailableReason);

        await _fixture.Client.SendRequest("core.enable_plugin", "Label");
        await CreateLabelOncePluginIsReady();

        await Should.ThrowAsync<DownloadNotFoundException>(
            () => CreateService().ChangeCategoryInClientAsync(CreateMissingTorrent(), Label, false));

        DelugeClientException exception = await Should.ThrowAsync<DelugeClientException>(
            () => CreateService().ChangeCategoryInClientAsync(CreateMissingTorrent(), "unknown-label", false));
        exception.Message.ShouldContain("Unknown Label");
    }

    private async Task CreateLabelOncePluginIsReady()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await _fixture.Client.CreateLabel(Label);
                return;
            }
            catch (DelugeClientException exception) when (attempt < 40 && exception.Message.Contains("Unknown method"))
            {
                await Task.Delay(250);
            }
        }
    }

    private DelugeService CreateService() => new(
        Substitute.For<ILogger<DelugeService>>(),
        Substitute.For<IDryRunInterceptor>(),
        Substitute.For<IDynamicHttpClientProvider>(),
        new DownloadClientConfig
        {
            Name = "deluge-contract",
            TypeName = DownloadClientTypeName.Deluge,
            Type = DownloadClientType.Torrent
        },
        new DelugeClientWrapper(_fixture.Client));

    private static DelugeItemWrapper CreateMissingTorrent() => new(new DownloadStatus
    {
        Hash = new string('a', 40),
        Name = "missing",
        Trackers = [],
        DownloadLocation = "/downloads"
    });
}
