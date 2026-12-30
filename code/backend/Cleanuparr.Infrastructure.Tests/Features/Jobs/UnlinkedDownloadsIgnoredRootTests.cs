using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.DownloadCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class UnlinkedDownloadsIgnoredRootTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly IHardLinkFileService _hardLinkFileService;
    private readonly ICategoryChangeService _categoryChangeService;
    private readonly ILogger<UnlinkedDownloadsService> _logger;
    private readonly DownloadClientConfig _clientConfig;
    private readonly UnlinkedDownloadsService _sut;

    public UnlinkedDownloadsIgnoredRootTests()
    {
        _dataContext = TestDataContextFactory.Create(seedData: false);
        _hardLinkFileService = Substitute.For<IHardLinkFileService>();
        _categoryChangeService = Substitute.For<ICategoryChangeService>();
        _logger = Substitute.For<ILogger<UnlinkedDownloadsService>>();

        _clientConfig = new DownloadClientConfig
        {
            Id = Guid.NewGuid(),
            Name = "Test client",
            TypeName = DownloadClientTypeName.qBittorrent,
            Type = DownloadClientType.Torrent,
            Enabled = true,
            Host = new Uri("http://localhost:8080"),
        };
        _dataContext.DownloadClients.Add(_clientConfig);
        _dataContext.SaveChanges();

        _sut = new UnlinkedDownloadsService(
            _logger,
            _dataContext,
            _hardLinkFileService,
            _categoryChangeService,
            new HardLinkScanner(Substitute.For<ILogger<HardLinkScanner>>(), _hardLinkFileService));
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private void AddConfig(List<string>? ignoredRootDirs = null)
    {
        _dataContext.UnlinkedConfigs.Add(new UnlinkedConfig
        {
            DownloadClientConfigId = _clientConfig.Id,
            Enabled = true,
            TargetCategory = "unlinked",
            Categories = ["movies"],
            IgnoredRootDirs = ignoredRootDirs ?? ["/media/library"],
        });
        _dataContext.SaveChanges();
    }

    private IUnlinkedCapable CreateClient()
    {
        IUnlinkedCapable client = Substitute.For<IUnlinkedCapable>();
        client.ClientConfig.Returns(_clientConfig);
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(
                [("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks)]));
        return client;
    }

    private static ITorrentItemWrapper CreateTorrent(string category)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns("hash1");
        torrent.Name.Returns("Test");
        torrent.Category.Returns(category);
        torrent.Tags.Returns([]);
        return torrent;
    }

    [Fact]
    public async Task Process_WithIgnoredRootDirsAndNoCandidateDownloads_DoesNotWalkRootDirs()
    {
        AddConfig();
        IUnlinkedCapable client = CreateClient();

        await _sut.ProcessAsync(client, [CreateTorrent("tv")]);

        _hardLinkFileService.DidNotReceive().PopulateFileCounts(Arg.Any<IEnumerable<string>>());
        _hardLinkFileService.DidNotReceive().PopulateFileCounts(Arg.Any<string>());
        await client.DidNotReceiveWithAnyArgs().CreateCategoryAsync(default!);
    }

    [Fact]
    public async Task Process_WithIgnoredRootDirsAndOneCandidate_Control_WalksOnceBeforeFirstCheck()
    {
        AddConfig();
        IUnlinkedCapable client = CreateClient();
        List<string> calls = [];
        _hardLinkFileService.When(service => service.PopulateFileCounts(Arg.Any<IEnumerable<string>>()))
            .Do(_ => calls.Add("populate"));
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>())
            .Returns(callInfo =>
            {
                calls.Add("check");
                return 0;
            });

        await _sut.ProcessAsync(client, [CreateTorrent("movies")]);

        _hardLinkFileService.Received(1).PopulateFileCounts(Arg.Is<IEnumerable<string>>(dirs => dirs.Contains("/media/library")));
        calls.ShouldBe(["populate", "check"]);
    }

    [Fact]
    public async Task Process_WithUnreadableIgnoredRootDirs_Control_StopsWithoutChanges()
    {
        AddConfig();
        IUnlinkedCapable client = CreateClient();
        _hardLinkFileService.When(service => service.PopulateFileCounts(Arg.Any<IEnumerable<string>>()))
            .Throw(new IOException("cannot read"));
        ITorrentItemWrapper torrent = CreateTorrent("movies");

        await _sut.ProcessAsync(client, [torrent]);

        _logger.HasLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
        await client.DidNotReceiveWithAnyArgs().CreateCategoryAsync(default!);
        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }
}
