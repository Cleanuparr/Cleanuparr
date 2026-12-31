using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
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

public sealed class UnlinkedDownloadsServiceTests : IDisposable
{
    public interface IPlainUnlinkedClient : ISeedingCleanupCapable, IUnlinkedCapable
    {
    }

    public interface IFilteringUnlinkedClient : ISeedingCleanupCapable, IUnlinkedFilterCapable
    {
    }

    private static readonly IEnumerable<(string FilePath, HardLinkScanAction Action)> OneFile =
        [("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks)];

    private readonly DataContext _dataContext;
    private readonly IHardLinkFileService _hardLinkFileService;
    private readonly ICategoryChangeService _categoryChangeService;
    private readonly ILogger<UnlinkedDownloadsService> _logger;
    private readonly ILogger<HardLinkScanner> _scannerLogger;
    private readonly DownloadClientConfig _clientConfig;
    private readonly UnlinkedDownloadsService _sut;

    public UnlinkedDownloadsServiceTests()
    {
        _dataContext = TestDataContextFactory.Create(seedData: false);
        _hardLinkFileService = Substitute.For<IHardLinkFileService>();
        _categoryChangeService = Substitute.For<ICategoryChangeService>();
        _logger = Substitute.For<ILogger<UnlinkedDownloadsService>>();
        _scannerLogger = Substitute.For<ILogger<HardLinkScanner>>();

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
            _hardLinkFileService,
            _categoryChangeService,
            new HardLinkScanner(_scannerLogger, _hardLinkFileService));
    }

    private async Task ProcessAsync<TClient>(
        TClient downloadService,
        List<ITorrentItemWrapper> clientDownloads,
        CancellationToken cancellationToken = default)
        where TClient : IUnlinkedCapable, ISeedingCleanupCapable
    {
        DownloadCleanerClientSettingsSnapshot settings = await _dataContext.LoadSettingsAsync(downloadService, cancellationToken);
        await _sut.ProcessAsync(downloadService, clientDownloads, settings, cancellationToken);
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private void AddConfig(
        bool enabled = true,
        bool useTag = false,
        List<string>? categories = null,
        List<string>? ignoredRootDirs = null)
    {
        _dataContext.UnlinkedConfigs.Add(new UnlinkedConfig
        {
            DownloadClientConfigId = _clientConfig.Id,
            Enabled = enabled,
            TargetCategory = "unlinked",
            UseTag = useTag,
            Categories = categories ?? ["movies"],
            IgnoredRootDirs = ignoredRootDirs ?? [],
        });
        _dataContext.SaveChanges();
    }

    private IPlainUnlinkedClient CreateClient(IEnumerable<(string FilePath, HardLinkScanAction Action)>? files = null)
    {
        IPlainUnlinkedClient client = Substitute.For<IPlainUnlinkedClient>();
        client.ClientConfig.Returns(_clientConfig);
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(files ?? OneFile));
        return client;
    }

    private static ITorrentItemWrapper CreateTorrent(
        string hash = "hash1",
        string name = "Test",
        string? category = "movies",
        string[]? tags = null)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(hash);
        torrent.Name.Returns(name);
        torrent.Category.Returns(category);
        torrent.Tags.Returns(tags ?? []);
        return torrent;
    }

    [Fact]
    public async Task NoConfig_DoesNothing()
    {
        IPlainUnlinkedClient client = CreateClient();

        await ProcessAsync(client, [CreateTorrent()]);

        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
        await client.DidNotReceiveWithAnyArgs().CreateCategoryAsync(default!);
    }

    [Fact]
    public async Task DisabledConfig_DoesNothing()
    {
        AddConfig(enabled: false);
        IPlainUnlinkedClient client = CreateClient();

        await ProcessAsync(client, [CreateTorrent()]);

        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
        _hardLinkFileService.DidNotReceive().PopulateFileCounts(Arg.Any<IEnumerable<string>>());
    }

    [Fact]
    public async Task EnabledWithoutCategories_LogsWarning_AndDoesNothing()
    {
        AddConfig(categories: []);
        IPlainUnlinkedClient client = CreateClient();

        await ProcessAsync(client, [CreateTorrent()]);

        _logger.HasLogContaining(LogLevel.Warning, "Unlinked config is enabled but no categories are configured").ShouldBeTrue();
        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
    }

    [Fact]
    public async Task IgnoredRootDirs_PopulatesFileCountsOnce_AndScansWithIgnoreFlag()
    {
        AddConfig(ignoredRootDirs: ["/media/library"]);
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);

        await ProcessAsync(client, [CreateTorrent()]);

        _hardLinkFileService.Received(1).PopulateFileCounts(Arg.Is<IEnumerable<string>>(dirs => dirs.Contains("/media/library")));
        _hardLinkFileService.Received(1).GetHardLinkCount("/downloads/file1.mkv", true);
    }

    [Fact]
    public async Task NoIgnoredRootDirs_DoesNotPopulateFileCounts_AndScansWithoutIgnoreFlag()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);

        await ProcessAsync(client, [CreateTorrent()]);

        _hardLinkFileService.DidNotReceive().PopulateFileCounts(Arg.Any<IEnumerable<string>>());
        _hardLinkFileService.Received(1).GetHardLinkCount("/downloads/file1.mkv", false);
    }

    #region Default filter

    [Fact]
    public async Task DefaultFilter_OnlyScansDownloadsInConfiguredCategories()
    {
        AddConfig(categories: ["movies", "tv"]);
        IPlainUnlinkedClient client = CreateClient();
        ITorrentItemWrapper movies = CreateTorrent("hash1", category: "movies");
        ITorrentItemWrapper tv = CreateTorrent("hash2", category: "tv");
        ITorrentItemWrapper music = CreateTorrent("hash3", category: "music");

        await ProcessAsync(client, [movies, tv, music]);

        await client.Received(1).GetHardLinkScanItemsAsync(movies);
        await client.Received(1).GetHardLinkScanItemsAsync(tv);
        await client.DidNotReceive().GetHardLinkScanItemsAsync(music);
    }

    [Fact]
    public async Task DefaultFilter_IsCaseInsensitive()
    {
        AddConfig(categories: ["movies"]);
        IPlainUnlinkedClient client = CreateClient();
        ITorrentItemWrapper torrent = CreateTorrent(category: "Movies");

        await ProcessAsync(client, [torrent]);

        await client.Received(1).GetHardLinkScanItemsAsync(torrent);
    }

    [Fact]
    public async Task DefaultFilter_SkipsDownloadsWithEmptyHash()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        ITorrentItemWrapper noHash = CreateTorrent(hash: "");
        ITorrentItemWrapper valid = CreateTorrent("hash1");

        await ProcessAsync(client, [noHash, valid]);

        await client.DidNotReceive().GetHardLinkScanItemsAsync(noHash);
        await client.Received(1).GetHardLinkScanItemsAsync(valid);
    }

    [Fact]
    public async Task DefaultFilter_SkipsDownloadsAlreadyInTargetCategory()
    {
        AddConfig(categories: ["movies", "unlinked"]);
        IPlainUnlinkedClient client = CreateClient();
        ITorrentItemWrapper alreadyMoved = CreateTorrent(category: "unlinked");

        await ProcessAsync(client, [alreadyMoved]);

        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
    }

    [Fact]
    public async Task DefaultFilter_NoMatchingCategory_DoesNotCreateCategoryOrLogEvaluation()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();

        await ProcessAsync(client, [CreateTorrent(category: "tv")]);

        await client.DidNotReceiveWithAnyArgs().CreateCategoryAsync(default!);
        _logger.HasNoLogContaining(LogLevel.Information, "Evaluating").ShouldBeTrue();
    }

    [Fact]
    public async Task DefaultFilter_RTorrentFloodTag_MatchesConfiguredCategory_AndExcludesAlreadyTagged()
    {
        AddConfig(categories: ["sonarr"]);
        IPlainUnlinkedClient client = CreateClient();
        RTorrentItemWrapper toScan = new(new RTorrentTorrent { Hash = "HASH1", Name = "Torrent 1", Label = "example,sonarr" }, null, TimeProvider.System, true);
        RTorrentItemWrapper alreadyTagged = new(new RTorrentTorrent { Hash = "HASH2", Name = "Torrent 2", Label = "example,sonarr,unlinked" }, null, TimeProvider.System, true);

        await ProcessAsync(client, [toScan, alreadyTagged]);

        await client.Received(1).GetHardLinkScanItemsAsync(toScan);
        await client.DidNotReceive().GetHardLinkScanItemsAsync(alreadyTagged);
    }

    [Fact]
    public async Task FilterCapableClient_UsesItsOwnFilterInsteadOfTheDefault()
    {
        AddConfig();
        IFilteringUnlinkedClient client = Substitute.For<IFilteringUnlinkedClient>();
        client.ClientConfig.Returns(_clientConfig);
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(OneFile));
        ITorrentItemWrapper picked = CreateTorrent("hash1", category: "tv");
        ITorrentItemWrapper notPicked = CreateTorrent("hash2", category: "movies");
        client.FilterDownloadsToChangeCategory(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<UnlinkedConfig>())
            .Returns([picked]);

        await ProcessAsync(client, [picked, notPicked]);

        await client.Received(1).GetHardLinkScanItemsAsync(picked);
        await client.DidNotReceive().GetHardLinkScanItemsAsync(notPicked);
    }

    [Fact]
    public async Task FilterCapableClient_ReturningNull_DoesNothing()
    {
        AddConfig();
        IFilteringUnlinkedClient client = Substitute.For<IFilteringUnlinkedClient>();
        client.ClientConfig.Returns(_clientConfig);
        client.FilterDownloadsToChangeCategory(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<UnlinkedConfig>())
            .Returns((List<ITorrentItemWrapper>?)null);

        await ProcessAsync(client, [CreateTorrent()]);

        await client.DidNotReceiveWithAnyArgs().CreateCategoryAsync(default!);
        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
    }

    #endregion

    #region Category creation

    [Fact]
    public async Task CreatesTargetCategory_AndLogsEvaluation()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();

        await ProcessAsync(client, [CreateTorrent()]);

        await client.Received(1).CreateCategoryAsync("unlinked");
        _logger.HasLogContaining(LogLevel.Information, "Evaluating 1 downloads for hardlinks").ShouldBeTrue();
        _logger.HasLogContaining(LogLevel.Information, "Finished hardlinks evaluation").ShouldBeTrue();
    }

    [Fact]
    public async Task CreateCategoryThrows_LogsErrorAndStillScans()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        client.CreateCategoryAsync(Arg.Any<string>()).ThrowsAsync(new InvalidOperationException("boom"));
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        ITorrentItemWrapper torrent = CreateTorrent();

        await ProcessAsync(client, [torrent]);

        _logger.HasLogContaining(LogLevel.Error, "Failed to create category").ShouldBeTrue();
        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, torrent, "unlinked", false);
    }

    #endregion

    #region Scan loop

    [Theory]
    [InlineData("", "Test", "movies")]
    [InlineData("hash1", "", "movies")]
    public async Task MissingHashOrName_SkipsTorrent(string hash, string name, string category)
    {
        AddConfig();
        IFilteringUnlinkedClient client = Substitute.For<IFilteringUnlinkedClient>();
        client.ClientConfig.Returns(_clientConfig);
        ITorrentItemWrapper torrent = CreateTorrent(hash, name, category);
        client.FilterDownloadsToChangeCategory(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<UnlinkedConfig>()).Returns([torrent]);

        await ProcessAsync(client, [torrent]);

        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task MissingCategory_SkipsTorrent()
    {
        AddConfig();
        IFilteringUnlinkedClient client = Substitute.For<IFilteringUnlinkedClient>();
        client.ClientConfig.Returns(_clientConfig);
        ITorrentItemWrapper torrent = CreateTorrent(category: "");
        client.FilterDownloadsToChangeCategory(Arg.Any<List<ITorrentItemWrapper>>(), Arg.Any<UnlinkedConfig>()).Returns([torrent]);

        await ProcessAsync(client, [torrent]);

        await client.DidNotReceiveWithAnyArgs().GetHardLinkScanItemsAsync(default!);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ClientReturnsNoScanItems_SkipsTorrent()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(null));

        await ProcessAsync(client, [CreateTorrent()]);

        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ClientScanThrowsForOneTorrent_LogsError_AndStillProcessesTheOthers()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient(files: []);
        ITorrentItemWrapper first = CreateTorrent("hash1", "First");
        ITorrentItemWrapper second = CreateTorrent("hash2", "Second");
        client.GetHardLinkScanItemsAsync(first).ThrowsAsync(new InvalidOperationException("boom"));

        await ProcessAsync(client, [first, second]);

        _scannerLogger.HasLogContaining(LogLevel.Error, "failed to find torrent files for First").ShouldBeTrue();
        await _categoryChangeService.DidNotReceive().ChangeCategoryAsync(client, first, Arg.Any<string>(), Arg.Any<bool>());
        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, second, "unlinked", false);
    }

    [Fact]
    public async Task NoFiles_ChangesCategory()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient(files: []);
        ITorrentItemWrapper torrent = CreateTorrent();

        await ProcessAsync(client, [torrent]);

        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, torrent, "unlinked", false);
    }

    [Fact]
    public async Task NoHardlinks_ChangesCategory_AndLogsCategoryChanged()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        _categoryChangeService.ChangeCategoryAsync(default!, default!, default!, default).ReturnsForAnyArgs(false);
        ITorrentItemWrapper torrent = CreateTorrent();

        await ProcessAsync(client, [torrent]);

        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, torrent, "unlinked", false);
        _logger.HasLogContaining(LogLevel.Information, "category changed for Test").ShouldBeTrue();
    }

    [Fact]
    public async Task NoHardlinks_TagUsed_PassesUseTag_AndLogsTagAdded()
    {
        AddConfig(useTag: true);
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        _categoryChangeService.ChangeCategoryAsync(default!, default!, default!, default).ReturnsForAnyArgs(true);
        ITorrentItemWrapper torrent = CreateTorrent();

        await ProcessAsync(client, [torrent]);

        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, torrent, "unlinked", true);
        _logger.HasLogContaining(LogLevel.Information, "tag added for Test").ShouldBeTrue();
    }

    [Fact]
    public async Task UseTagRequested_ButServiceFallsBackToCategory_LogsCategoryChanged()
    {
        AddConfig(useTag: true);
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        _categoryChangeService.ChangeCategoryAsync(default!, default!, default!, default).ReturnsForAnyArgs(false);

        await ProcessAsync(client, [CreateTorrent()]);

        _logger.HasLogContaining(LogLevel.Information, "category changed for Test").ShouldBeTrue();
        _logger.HasNoLogContaining(LogLevel.Information, "tag added for").ShouldBeTrue();
    }

    [Fact]
    public async Task HasHardlinks_SkipsTorrent_AndLogsDebug()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(2);

        await ProcessAsync(client, [CreateTorrent()]);

        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
        _logger.HasLogContaining(LogLevel.Debug, "skip | download has hardlinks | Test").ShouldBeTrue();
    }

    [Fact]
    public async Task FileNotFound_SkipsTorrent_AndLogsError()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(-1);

        await ProcessAsync(client, [CreateTorrent()]);

        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
        _scannerLogger.HasLogContaining(LogLevel.Error, "skip | file does not exist or insufficient permissions | /downloads/file1.mkv").ShouldBeTrue();
    }

    [Fact]
    public async Task SkipUnwantedFiles_AreNotCheckedForHardlinks()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient(files:
        [
            ("/downloads/file1.mkv", HardLinkScanAction.SkipUnwanted),
            ("/downloads/file2.mkv", HardLinkScanAction.CheckHardLinks),
        ]);
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        ITorrentItemWrapper torrent = CreateTorrent();

        await ProcessAsync(client, [torrent]);

        _hardLinkFileService.Received(1).GetHardLinkCount("/downloads/file2.mkv", false);
        _hardLinkFileService.DidNotReceive().GetHardLinkCount("/downloads/file1.mkv", Arg.Any<bool>());
        _scannerLogger.HasLogContaining(LogLevel.Debug, "skip | file is not downloaded | /downloads/file1.mkv").ShouldBeTrue();
        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, torrent, "unlinked", false);
    }

    [Fact]
    public async Task TreatAsLinked_SkipsTorrentWithoutTouchingDisk()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient(files:
        [
            (string.Empty, HardLinkScanAction.TreatAsLinked),
            ("/downloads/file2.mkv", HardLinkScanAction.CheckHardLinks),
        ]);

        await ProcessAsync(client, [CreateTorrent()]);

        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default);
    }

    [Fact]
    public async Task ScanStopsAtFirstHardlink()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient(files:
        [
            ("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks),
            ("/downloads/file2.mkv", HardLinkScanAction.CheckHardLinks),
        ]);
        _hardLinkFileService.GetHardLinkCount("/downloads/file1.mkv", Arg.Any<bool>()).Returns(1);

        await ProcessAsync(client, [CreateTorrent()]);

        _hardLinkFileService.DidNotReceive().GetHardLinkCount("/downloads/file2.mkv", Arg.Any<bool>());
    }

    [Fact]
    public async Task OneTorrentSkipped_OthersStillProcessed()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        ITorrentItemWrapper linked = CreateTorrent("hash1", "Linked");
        ITorrentItemWrapper unlinked = CreateTorrent("hash2", "Unlinked");
        client.GetHardLinkScanItemsAsync(linked)
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>([("/downloads/linked.mkv", HardLinkScanAction.CheckHardLinks)]));
        client.GetHardLinkScanItemsAsync(unlinked)
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>([("/downloads/unlinked.mkv", HardLinkScanAction.CheckHardLinks)]));
        _hardLinkFileService.GetHardLinkCount("/downloads/linked.mkv", Arg.Any<bool>()).Returns(3);
        _hardLinkFileService.GetHardLinkCount("/downloads/unlinked.mkv", Arg.Any<bool>()).Returns(0);

        await ProcessAsync(client, [linked, unlinked]);

        await _categoryChangeService.DidNotReceive().ChangeCategoryAsync(client, linked, Arg.Any<string>(), Arg.Any<bool>());
        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, unlinked, "unlinked", false);
    }

    [Fact]
    public async Task ChangeCategoryThrows_LogsErrorAndStopsProcessing()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        _categoryChangeService.ChangeCategoryAsync(default!, default!, default!, default)
            .ThrowsAsyncForAnyArgs(new InvalidOperationException("boom"));
        ITorrentItemWrapper first = CreateTorrent("hash1", "First");
        ITorrentItemWrapper second = CreateTorrent("hash2", "Second");

        await ProcessAsync(client, [first, second]);

        _logger.HasLogContaining(LogLevel.Error, "Failed to process unlinked downloads for").ShouldBeTrue();
        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, first, "unlinked", false);
        await client.DidNotReceive().GetHardLinkScanItemsAsync(second);
        await _categoryChangeService.DidNotReceive().ChangeCategoryAsync(client, second, Arg.Any<string>(), Arg.Any<bool>());
    }

    #endregion

    [Fact]
    public async Task ScanHang_Stop_CancelsWithoutChangingCategory()
    {
        AddConfig();
        IPlainUnlinkedClient client = CreateClient();
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>()).Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });
        ITorrentItemWrapper torrent = CreateTorrent();
        using CancellationTokenSource cts = new();

        Task process = ProcessAsync(client, [torrent], cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => process.WaitAsync(TimeSpan.FromSeconds(30)));
        await _categoryChangeService.DidNotReceiveWithAnyArgs().ChangeCategoryAsync(default!, default!, default!, default!);
    }
}
