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
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

/// <summary>
/// Runs the unlinked check against real files and real hard links.
/// </summary>
[Trait("Category", "Windows")]
public sealed class UnlinkedDownloadsRealFilesTests : IDisposable
{
    private const string TargetCategory = "unlinked";

    public interface IUnlinkedClient : ISeedingCleanupCapable, IUnlinkedCapable
    {
    }

    private readonly string _root = Directory.CreateTempSubdirectory("cleanuparr-unlinked-").FullName;
    private readonly string _torrents;
    private readonly string _library;
    private readonly DataContext _dataContext;
    private readonly ICategoryChangeService _categoryChangeService = Substitute.For<ICategoryChangeService>();
    private readonly DownloadClientConfig _clientConfig;

    public UnlinkedDownloadsRealFilesTests()
    {
        _torrents = Path.Combine(_root, "torrents");
        _library = Path.Combine(_root, "library");
        Directory.CreateDirectory(Path.Combine(_torrents, "movies"));
        Directory.CreateDirectory(Path.Combine(_torrents, "cross-seed"));
        Directory.CreateDirectory(_library);

        _dataContext = TestDataContextFactory.Create(seedData: false);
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
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task OnlyCopy_ChangesCategory()
    {
        string file = CreateDownload("movie.mkv");

        (await IsTreatedAsUnlinkedAsync([file], [])).ShouldBeTrue();
    }

    [Fact]
    public async Task LinkedToLibrary_KeepsCategory()
    {
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_library, "movie.mkv"));

        (await IsTreatedAsUnlinkedAsync([file], [])).ShouldBeFalse();
    }

    [Fact]
    public async Task OneOfTwoFilesLinkedToLibrary_KeepsCategory()
    {
        string sample = CreateDownload("sample.mkv");
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_library, "movie.mkv"));

        (await IsTreatedAsUnlinkedAsync([sample, file], [])).ShouldBeFalse();
    }

    [Fact]
    public async Task LinkedInsideIgnoredFolderOnly_ChangesCategory()
    {
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_torrents, "cross-seed", "movie.mkv"));

        (await IsTreatedAsUnlinkedAsync([file], [_torrents])).ShouldBeTrue();
    }

    [Fact]
    public async Task LinkedInsideIgnoredFolderAndToLibrary_KeepsCategory()
    {
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_torrents, "cross-seed", "movie.mkv"));
        Link(file, Path.Combine(_library, "movie.mkv"));

        (await IsTreatedAsUnlinkedAsync([file], [_torrents])).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyCopyOpenForWriting_ChangesCategory(bool ignoreTorrentsFolder)
    {
        string file = CreateDownload("movie.mkv");
        using FileStream client = OpenLikeTorrentClient(file);

        (await IsTreatedAsUnlinkedAsync([file], ignoreTorrentsFolder ? [_torrents] : [])).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedToLibraryAndOpenForWriting_KeepsCategory(bool ignoreTorrentsFolder)
    {
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_library, "movie.mkv"));
        using FileStream client = OpenLikeTorrentClient(file);

        (await IsTreatedAsUnlinkedAsync([file], ignoreTorrentsFolder ? [_torrents] : [])).ShouldBeFalse();
    }

    [SkippableFact]
    public async Task LinkedToLibraryWithIgnoredFolderInTwoCasings_KeepsCategory()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_library, "movie.mkv"));

        (await IsTreatedAsUnlinkedAsync([file], [_torrents, _torrents.ToUpperInvariant()])).ShouldBeFalse();
    }

    [SkippableFact]
    public async Task OnlyCopyWithIgnoredFolderInTwoCasings_ChangesCategory()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateDownload("movie.mkv");

        (await IsTreatedAsUnlinkedAsync([file], [_torrents, _torrents.ToUpperInvariant()])).ShouldBeTrue();
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LinkedInsideIgnoredFolderInTwoCasings_KeepsCategoryOnlyWithLibraryLink(bool linkToLibrary)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string file = CreateDownload("movie.mkv");
        Link(file, Path.Combine(_torrents, "cross-seed", "movie.mkv"));
        if (linkToLibrary)
        {
            Link(file, Path.Combine(_library, "movie.mkv"));
        }

        (await IsTreatedAsUnlinkedAsync([file], [_torrents, _torrents.ToUpperInvariant()])).ShouldBe(!linkToLibrary);
    }

    private async Task<bool> IsTreatedAsUnlinkedAsync(string[] files, List<string> ignoredRootDirs)
    {
        _dataContext.UnlinkedConfigs.Add(new UnlinkedConfig
        {
            DownloadClientConfigId = _clientConfig.Id,
            Enabled = true,
            TargetCategory = TargetCategory,
            Categories = ["movies"],
            IgnoredRootDirs = ignoredRootDirs,
        });
        await _dataContext.SaveChangesAsync();

        IUnlinkedClient client = Substitute.For<IUnlinkedClient>();
        client.ClientConfig.Returns(_clientConfig);
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult<IEnumerable<(string FilePath, HardLinkScanAction Action)>?>(
                files.Select(file => (file, HardLinkScanAction.CheckHardLinks))));

        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns("hash1");
        torrent.Name.Returns("Test");
        torrent.Category.Returns("movies");
        torrent.Tags.Returns([]);

        ILogger<UnixHardLinkFileService> unixLogger = Substitute.For<ILogger<UnixHardLinkFileService>>();
        ILogger<WindowsHardLinkFileService> windowsLogger = Substitute.For<ILogger<WindowsHardLinkFileService>>();
        ILogger<HardLinkScanner> scannerLogger = Substitute.For<ILogger<HardLinkScanner>>();
        ILogger<UnlinkedDownloadsService> serviceLogger = Substitute.For<ILogger<UnlinkedDownloadsService>>();
        using UnixHardLinkFileService unixService = new(unixLogger);
        using WindowsHardLinkFileService windowsService = new(windowsLogger);
        HardLinkFileService hardLinkFileService = new(NullLogger<HardLinkFileService>.Instance, unixService, windowsService);
        UnlinkedDownloadsService service = new(
            serviceLogger,
            hardLinkFileService,
            _categoryChangeService,
            new HardLinkScanner(scannerLogger, hardLinkFileService));

        DownloadCleanerClientSettingsSnapshot settings = await _dataContext.LoadSettingsAsync(client);
        await service.ProcessAsync(client, [torrent], settings);

        await client.Received(1).GetHardLinkScanItemsAsync(torrent);
        ShouldHaveNoProblems(unixLogger);
        ShouldHaveNoProblems(windowsLogger);
        ShouldHaveNoProblems(scannerLogger);
        ShouldHaveNoProblems(serviceLogger);

        if (!_categoryChangeService.ReceivedCalls().Any())
        {
            return false;
        }

        await _categoryChangeService.Received(1).ChangeCategoryAsync(client, torrent, TargetCategory, false);
        return true;
    }

    private static void ShouldHaveNoProblems<T>(ILogger<T> logger)
    {
        logger.HasNoLogContaining(LogLevel.Error, string.Empty).ShouldBeTrue($"{typeof(T).Name} logged an error");
        logger.HasNoLogContaining(LogLevel.Warning, string.Empty).ShouldBeTrue($"{typeof(T).Name} logged a warning");
    }

    private string CreateDownload(string name)
    {
        string path = Path.Combine(_torrents, "movies", name);
        File.WriteAllText(path, name);
        return path;
    }

    private static FileStream OpenLikeTorrentClient(string path) =>
        new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

    private static void Link(string existingPath, string linkPath)
    {
        if (OperatingSystem.IsWindows())
        {
            HardLinkTestHelper.CreateHardLink(linkPath, existingPath);
            return;
        }

        Mono.Unix.Native.Syscall.link(existingPath, linkPath).ShouldBe(0);
    }
}
