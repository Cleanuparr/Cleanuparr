using Cleanuparr.Infrastructure.Features.LazyLibrarian;
using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Events.Interfaces;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Jobs;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ClearExtensions;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

[Collection(JobHandlerCollection.Name)]
public sealed class DownloadCleanerOrphanedFilesTests : IDisposable
{
    private readonly JobHandlerFixture _fixture;
    private readonly ILogger<DownloadCleaner> _logger;
    private readonly string _tempRoot;

    public DownloadCleanerOrphanedFilesTests(JobHandlerFixture fixture)
    {
        _fixture = fixture;
        _fixture.RecreateDataContext();
        _fixture.ResetMocks();
        _fixture.TimeProvider.SetUtcNow(DateTimeOffset.UtcNow.AddMinutes(2));
        _logger = _fixture.CreateLogger<DownloadCleaner>();
        _tempRoot = Path.Combine(Path.GetTempPath(), "cleanuparr-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _fixture.DryRunInterceptor.When(x => x.Intercept(Arg.Any<Action>(), Arg.Any<string?>()))
            .Do(ci => ((Action)ci.Args()[0]).Invoke());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        GC.SuppressFinalize(this);
    }

    private DownloadCleaner CreateSut() => new(
        _logger,
        _fixture.DataContext,
        _fixture.Cache,
        _fixture.RemovalQueue.Writer,
        _fixture.ArrClientFactory,
        _fixture.ArrQueueReader,
        _fixture.DownloadServiceFactory,
        _fixture.EventPublisher,
        _fixture.TimeProvider,
        _fixture.SeedingRulesService,
        _fixture.UnlinkedService,
        _fixture.DeadTorrentService,
        _fixture.OrphanedFilesService,
        _fixture.DryRunInterceptor,
        _fixture.ForceImportService,
        _fixture.LazyLibrarianService);

    private Task ExecuteWithTimeAdvance(DownloadCleaner sut) =>
        _fixture.TimeProvider.AdvanceUntilCompleted(sut.ExecuteAsync());

    private static ITorrentItemWrapper MakeTorrent(string name, string savePath)
    {
        var t = Substitute.For<ITorrentItemWrapper>();
        t.Name.Returns(name);
        t.SavePath.Returns(savePath);
        return t;
    }

    // A torrent whose save path lies outside the test's scan dir, so it
    // contributes to "client has torrents" without claiming any test files.
    private ITorrentItemWrapper DecoyTorrent() => MakeTorrent("decoy", _tempRoot);

    private IMockDownloadService SetupDownloadService(DownloadClientConfig clientConfig, List<IDownloadItem> torrents)
    {
        var svc = Substitute.For<IMockDownloadService>();
        svc.ClientConfig.Returns(clientConfig);
        svc.LoginAsync().Returns(Task.CompletedTask);
        svc.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        svc.GetAllDownloadsLite().Returns(torrents);
        svc.GetRelativeFilePathsAsync(Arg.Any<IDownloadItem>())
            .Returns(Task.FromResult<IReadOnlyCollection<string>>([]));
        svc.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));
        _fixture.DownloadServiceFactory.GetDownloadService(clientConfig).Returns(svc);
        return svc;
    }

    [Fact]
    public async Task OrphanedFiles_NoEnabledClientConfigs_SkipsScan()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphan = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext,
            dbClient,
            enabled: false,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);
        SetupDownloadService(dbClient, [DecoyTorrent()]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(orphan).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Debug, "No orphaned files settings have been configured").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_ClientWithoutOrphanClaimsCapability_IsSkipped()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphan = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext,
            client,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IDownloadService downloadService = Substitute.For<IDownloadService>();
        downloadService.ClientConfig.Returns(client);
        downloadService.LoginAsync().Returns(Task.CompletedTask);

        await _fixture.OrphanedFilesService.ProcessAsync([downloadService], CancellationToken.None);

        File.Exists(orphan).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger
            .HasLogContainingAtLeastOnce(LogLevel.Warning, "torrents are unavailable")
            .ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_OrphanedEntry_IsMovedWhenOrphanedDirectorySet()
    {
        var scanDir = Path.Combine(_tempRoot, "downloads");
        var orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        var orphanedFile = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphanedFile, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        var dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(orphanedFile).ShouldBeFalse();
        Directory.GetFiles(orphanedDir).ShouldContain(f => Path.GetFileName(f) == "orphan.mkv");
    }

    [Fact]
    public async Task OrphanedFiles_TorrentClaimedEntry_IsNotMoved()
    {
        var scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);
        var claimedDir = Path.Combine(scanDir, "claimed-show");
        Directory.CreateDirectory(claimedDir);

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        var dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        var torrent = MakeTorrent("claimed-show", scanDir);
        SetupDownloadService(dbClient, [torrent]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        Directory.Exists(claimedDir).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_EntryMatchingExcludePattern_IsNotMoved()
    {
        var scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);
        var skipped = Path.Combine(scanDir, "stuff.nfo");
        File.WriteAllText(skipped, "metadata");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        var dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"),
            excludePatterns: ["*.nfo"]);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(skipped).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_EntryYoungerThanMinFileAgeHours_IsNotMoved()
    {
        var scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);
        var fresh = Path.Combine(scanDir, "fresh.mkv");
        File.WriteAllText(fresh, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        var dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"),
            minFileAgeHours: 1);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(fresh).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_NameCollisionInOrphanedDirectory_AppendsTimestampSuffix()
    {
        var scanDir = Path.Combine(_tempRoot, "downloads");
        var orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        File.WriteAllText(Path.Combine(orphanedDir, "dupe.mkv"), "existing");
        File.WriteAllText(Path.Combine(scanDir, "dupe.mkv"), "new");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        var dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        var files = Directory.GetFiles(orphanedDir).Select(Path.GetFileName).ToList();
        files.ShouldContain("dupe.mkv");
        files.Count(f => f!.StartsWith("dupe.mkv_")).ShouldBe(1);
    }

    [Fact]
    public async Task OrphanedFiles_OrphanedDirectory_IsMovedWithNestedContents()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        string orphanTree = Path.Combine(scanDir, "some show");
        Directory.CreateDirectory(Path.Combine(orphanTree, "season 1"));
        File.WriteAllText(Path.Combine(orphanTree, "season 1", "episode.mkv"), "episode");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        Directory.Exists(orphanTree).ShouldBeFalse();
        File.ReadAllText(Path.Combine(orphanedDir, "some show", "season 1", "episode.mkv")).ShouldBe("episode");
    }

    [Fact]
    public async Task OrphanedFiles_EntriesInsideClaimedDirectory_AreNotScannedIndividually()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string claimedDir = Path.Combine(scanDir, "claimed-show");
        Directory.CreateDirectory(claimedDir);
        string strayInsideClaimed = Path.Combine(claimedDir, "stray.nfo");
        File.WriteAllText(strayInsideClaimed, "stray");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        SetupDownloadService(dbClient, [MakeTorrent("claimed-show", scanDir)]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(strayInsideClaimed).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_EntryHoldsClaimedDescendant_StaysWhileUnclaimedSiblingMoves()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string ancestorEntry = Path.Combine(scanDir, "tv");
        string claimedDir = Path.Combine(ancestorEntry, "claimed-show");
        Directory.CreateDirectory(claimedDir);
        string unclaimedSibling = Path.Combine(scanDir, "unclaimed.mkv");
        File.WriteAllText(unclaimedSibling, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        SetupDownloadService(dbClient, [MakeTorrent("", claimedDir)]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        Directory.Exists(ancestorEntry).ShouldBeTrue();
        File.Exists(unclaimedSibling).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_PrefixTrap_SimilarlyNamedSiblingStillMoves()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string tv = Path.Combine(scanDir, "tv");
        string tv2 = Path.Combine(scanDir, "tv2");
        string claimedDir = Path.Combine(tv2, "x");
        Directory.CreateDirectory(tv);
        Directory.CreateDirectory(claimedDir);

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        SetupDownloadService(dbClient, [MakeTorrent("", claimedDir)]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        Directory.Exists(tv).ShouldBeFalse();
        Directory.Exists(tv2).ShouldBeTrue();
    }

    [SkippableFact]
    public async Task OrphanedFiles_SymlinkEntry_IsSkipped()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string outside = Path.Combine(_tempRoot, "library");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(outside);
        string target = Path.Combine(outside, "real.mkv");
        File.WriteAllText(target, "real");
        string link = Path.Combine(scanDir, "link.mkv");
        File.CreateSymbolicLink(link, target);

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(link).ShouldBeTrue();
        File.Exists(target).ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Warning, "reparse point").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_MissingScanDirectory_IsWarnedAndRemainingDirectoriesAreScanned()
    {
        string missingDir = Path.Combine(_tempRoot, "gone");
        string presentDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(presentDir);
        string orphan = Path.Combine(presentDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [missingDir, presentDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Warning, "Scan directory does not exist").ShouldBeTrue();
        File.Exists(orphan).ShouldBeFalse();
        Directory.GetFiles(orphanedDir).ShouldContain(f => Path.GetFileName(f) == "orphan.mkv");
    }

    [Fact]
    public async Task OrphanedFiles_PurgeAfterHours_DeletesAgedFilesAndDirectoriesButKeepsRecentOnes()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);

        string agedFile = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(agedFile, "old");
        File.SetLastWriteTimeUtc(agedFile, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        string agedDir = Path.Combine(orphanedDir, "aged-show");
        Directory.CreateDirectory(agedDir);
        File.WriteAllText(Path.Combine(agedDir, "episode.mkv"), "old");
        Directory.SetLastWriteTimeUtc(agedDir, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        string recentFile = Path.Combine(orphanedDir, "recent.bin");
        File.WriteAllText(recentFile, "new");
        File.SetLastWriteTimeUtc(recentFile, new DateTime(2030, 1, 1, 11, 0, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            purgeAfterHours: 24);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(agedFile).ShouldBeFalse();
        Directory.Exists(agedDir).ShouldBeFalse();
        File.Exists(recentFile).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_PurgeAfterHours_DryRun_KeepsAgedEntries()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));
        _fixture.DryRunInterceptor.ClearSubstitute(ClearOptions.CallActions);

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);

        string agedFile = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(agedFile, "old");
        File.SetLastWriteTimeUtc(agedFile, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        string agedDir = Path.Combine(orphanedDir, "aged-show");
        Directory.CreateDirectory(agedDir);
        File.WriteAllText(Path.Combine(agedDir, "episode.mkv"), "old");
        Directory.SetLastWriteTimeUtc(agedDir, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            purgeAfterHours: 24);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(agedFile).ShouldBeTrue();
        Directory.Exists(agedDir).ShouldBeTrue();
        _fixture.DryRunInterceptor.Received(2).Intercept(Arg.Any<Action>(), Arg.Is<string?>(e => e != null && e.Contains("DeleteOrphanedEntry")));
    }

    [Fact]
    public async Task OrphanedFiles_PurgeAfterHoursNotConfigured_NothingIsPurged()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);

        string ancient = Path.Combine(orphanedDir, "ancient.bin");
        File.WriteAllText(ancient, "old");
        File.SetLastWriteTimeUtc(ancient, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            purgeAfterHours: null);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(ancient).ShouldBeTrue();
    }

    [Fact]
    public void MoveDirectoryByCopy_CrossDeviceFallback_MovesWholeTreeAndDeletesSource()
    {
        string source = Path.Combine(_tempRoot, "torrent");
        string nested = Path.Combine(source, "season 1", "extras");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(source, "root.mkv"), "root");
        File.WriteAllText(Path.Combine(nested, "extra.mkv"), "extra");

        string destination = Path.Combine(_tempRoot, "orphaned", "torrent");

        OrphanedFilesCleanupService.MoveDirectoryByCopy(source, destination);

        Directory.Exists(source).ShouldBeFalse();
        File.ReadAllText(Path.Combine(destination, "root.mkv")).ShouldBe("root");
        File.ReadAllText(Path.Combine(destination, "season 1", "extras", "extra.mkv")).ShouldBe("extra");
        Directory.GetFileSystemEntries(Path.GetDirectoryName(destination)!).ShouldBe([destination]);
    }

    [SkippableFact]
    public void MoveDirectoryByCopy_FileAndFolderLinks_CopiesLinksAndLeavesTargetsUnchanged()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string externalDir = Path.Combine(_tempRoot, "external-dir");
        Directory.CreateDirectory(externalDir);
        string externalDirFile = Path.Combine(externalDir, "outside.txt");
        File.WriteAllText(externalDirFile, "outside");
        string externalFile = Path.Combine(_tempRoot, "external-file.mkv");
        File.WriteAllText(externalFile, "external");
        DateTime externalFileWriteTime = File.GetLastWriteTimeUtc(externalFile);

        string source = Path.Combine(_tempRoot, "torrent");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "root.mkv"), "root");
        File.CreateSymbolicLink(Path.Combine(source, "file-link.mkv"), externalFile);
        Directory.CreateSymbolicLink(Path.Combine(source, "dir-link"), externalDir);

        string destination = Path.Combine(_tempRoot, "orphaned", "torrent");

        OrphanedFilesCleanupService.MoveDirectoryByCopy(source, destination);

        Directory.Exists(source).ShouldBeFalse();
        File.ReadAllText(Path.Combine(destination, "root.mkv")).ShouldBe("root");

        string copiedFileLink = Path.Combine(destination, "file-link.mkv");
        new FileInfo(copiedFileLink).LinkTarget.ShouldBe(externalFile);
        File.ReadAllText(copiedFileLink).ShouldBe("external");

        string copiedDirLink = Path.Combine(destination, "dir-link");
        new DirectoryInfo(copiedDirLink).LinkTarget.ShouldBe(externalDir);
        File.ReadAllText(Path.Combine(copiedDirLink, "outside.txt")).ShouldBe("outside");

        File.ReadAllText(externalFile).ShouldBe("external");
        File.GetLastWriteTimeUtc(externalFile).ShouldBe(externalFileWriteTime);
        File.ReadAllText(externalDirFile).ShouldBe("outside");
        Directory.Exists(externalDir).ShouldBeTrue();
    }

    [SkippableFact]
    public void MoveDirectoryByCopy_BrokenAndParentLinks_CopiesSameLinkTarget()
    {
        Skip.If(OperatingSystem.IsWindows(), "Creating symlinks requires elevation on Windows");

        string source = Path.Combine(_tempRoot, "torrent");
        string nested = Path.Combine(source, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(source, "root.mkv"), "root");
        File.CreateSymbolicLink(Path.Combine(nested, "broken.mkv"), "missing-target.mkv");
        Directory.CreateSymbolicLink(Path.Combine(nested, "parent"), "..");

        string destination = Path.Combine(_tempRoot, "orphaned", "torrent");

        OrphanedFilesCleanupService.MoveDirectoryByCopy(source, destination);

        Directory.Exists(source).ShouldBeFalse();
        new FileInfo(Path.Combine(destination, "nested", "broken.mkv")).LinkTarget.ShouldBe("missing-target.mkv");
        new DirectoryInfo(Path.Combine(destination, "nested", "parent")).LinkTarget.ShouldBe("..");
    }

    [SkippableFact]
    public void MoveDirectoryByCopy_HiddenAndEmptyEntries_AreCopied()
    {
        Skip.If(OperatingSystem.IsWindows(), "Dot prefixed names are not hidden on Windows");

        string source = Path.Combine(_tempRoot, "torrent");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, ".hidden.mkv"), "hidden");
        string hiddenDir = Path.Combine(source, ".hidden-dir");
        Directory.CreateDirectory(hiddenDir);
        File.WriteAllText(Path.Combine(hiddenDir, "inner.mkv"), "inner");
        Directory.CreateDirectory(Path.Combine(source, "empty"));

        string destination = Path.Combine(_tempRoot, "orphaned", "torrent");

        OrphanedFilesCleanupService.MoveDirectoryByCopy(source, destination);

        Directory.Exists(source).ShouldBeFalse();
        File.ReadAllText(Path.Combine(destination, ".hidden.mkv")).ShouldBe("hidden");
        File.ReadAllText(Path.Combine(destination, ".hidden-dir", "inner.mkv")).ShouldBe("inner");
        Directory.Exists(Path.Combine(destination, "empty")).ShouldBeTrue();
    }

    [SkippableFact]
    public void MoveDirectoryByCopy_CopyFails_KeepsTheSourceAndDeletesThePartialCopy()
    {
        Skip.If(OperatingSystem.IsWindows(), "Directory permissions do not block enumeration on Windows");
        Skip.If(Environment.IsPrivilegedProcess, "Root can read the restricted directory");

        string externalDir = Path.Combine(_tempRoot, "external-dir");
        Directory.CreateDirectory(externalDir);
        string externalFile = Path.Combine(externalDir, "outside.txt");
        File.WriteAllText(externalFile, "outside");

        string source = Path.Combine(_tempRoot, "torrent");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.mkv"), "a");
        File.CreateSymbolicLink(Path.Combine(source, "broken.mkv"), "missing-target.mkv");
        Directory.CreateSymbolicLink(Path.Combine(source, "dir-link"), externalDir);
        string nested = Path.Combine(source, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "blocked.mkv"), "blocked");
        File.SetUnixFileMode(nested, UnixFileMode.None);

        string destination = Path.Combine(_tempRoot, "orphaned", "torrent");

        try
        {
            Should.Throw<UnauthorizedAccessException>(() => OrphanedFilesCleanupService.MoveDirectoryByCopy(source, destination));
        }
        finally
        {
            File.SetUnixFileMode(nested, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.ReadAllText(Path.Combine(source, "a.mkv")).ShouldBe("a");
        File.ReadAllText(Path.Combine(nested, "blocked.mkv")).ShouldBe("blocked");
        Directory.GetFileSystemEntries(Path.GetDirectoryName(destination)!).ShouldBeEmpty();
        File.ReadAllText(externalFile).ShouldBe("outside");
        Directory.Exists(externalDir).ShouldBeTrue();
    }

    [Fact]
    public void MoveDirectoryByCopy_DestinationExists_LeavesBothFoldersAlone()
    {
        string source = Path.Combine(_tempRoot, "torrent");
        string destination = Path.Combine(_tempRoot, "orphaned", "torrent");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(source, "new.mkv"), "new");
        File.WriteAllText(Path.Combine(destination, "old.mkv"), "old");

        Should.Throw<IOException>(() => OrphanedFilesCleanupService.MoveDirectoryByCopy(source, destination));

        File.Exists(Path.Combine(source, "new.mkv")).ShouldBeTrue();
        Directory.GetFileSystemEntries(destination).ShouldBe([Path.Combine(destination, "old.mkv")]);
    }

    [Fact]
    public void RestoreLastWriteTime_EntryChangedInTheMeantime_KeepsTheNewDate()
    {
        string file = Path.Combine(_tempRoot, "changed.mkv");
        File.WriteAllText(file, "x");
        DateTime original = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime reset = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        DateTime changed = new(2026, 1, 1, 12, 5, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, changed);

        OrphanedFilesCleanupService service = (OrphanedFilesCleanupService)_fixture.OrphanedFilesService;
        service.RestoreLastWriteTime(file, reset, original, isDirectory: false);

        File.GetLastWriteTimeUtc(file).ShouldBe(changed);
    }

    [Fact]
    public async Task OrphanedFiles_OrphanedDirectorySelfReference_IsNeverFlagged()
    {
        var scanDir = Path.Combine(_tempRoot, "downloads");
        var orphanedDir = Path.Combine(scanDir, "orphaned");
        Directory.CreateDirectory(orphanedDir);

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        var dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, [DecoyTorrent()]);

        var sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        Directory.Exists(orphanedDir).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_DownloadClientThrowsOnGetAllDownloadsLite_ScanIsSkipped()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string fileThatWouldBeMoved = Path.Combine(scanDir, "would-be-orphan.mkv");
        File.WriteAllText(fileThatWouldBeMoved, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IMockDownloadService svc = Substitute.For<IMockDownloadService>();
        svc.ClientConfig.Returns(dbClient);
        svc.LoginAsync().Returns(Task.CompletedTask);
        svc.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        svc.GetAllDownloadsLite().ThrowsAsync(new HttpRequestException("connection refused"));
        _fixture.DownloadServiceFactory.GetDownloadService(dbClient).Returns(svc);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(fileThatWouldBeMoved).ShouldBeTrue();
        (Directory.Exists(orphanedDir) && Directory.GetFiles(orphanedDir).Length > 0).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Error, "Failed to get torrents").ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Warning, "torrents are unavailable").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_DownloadClientReturnsZeroTorrents_ScanStillRuns()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphan = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, []);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(orphan).ShouldBeFalse();
        File.Exists(Path.Combine(orphanedDir, "orphan.mkv")).ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Information, "No torrents found in the download client").ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Warning, "torrents are unavailable").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_ZeroTorrents_PurgeStillRuns()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);

        string agedOrphan = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(agedOrphan, "old");
        File.SetLastWriteTimeUtc(agedOrphan, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            purgeAfterHours: 24);

        SetupDownloadService(dbClient, []);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(agedOrphan).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_ZeroTorrents_ExcludePatternsAndMinFileAgeStillApply()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);

        DateTime aged = new(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        string agedOrphan = Path.Combine(scanDir, "aged.bin");
        File.WriteAllText(agedOrphan, "x");
        File.SetLastWriteTimeUtc(agedOrphan, aged);
        File.SetCreationTimeUtc(agedOrphan, aged);

        string agedExcluded = Path.Combine(scanDir, "metadata.nfo");
        File.WriteAllText(agedExcluded, "x");
        File.SetLastWriteTimeUtc(agedExcluded, aged);
        File.SetCreationTimeUtc(agedExcluded, aged);

        string freshOrphan = Path.Combine(scanDir, "fresh.bin");
        File.WriteAllText(freshOrphan, "x");
        File.SetLastWriteTimeUtc(freshOrphan, new DateTime(2030, 1, 1, 11, 45, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(freshOrphan, new DateTime(2030, 1, 1, 11, 45, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            excludePatterns: ["*.nfo"],
            minFileAgeHours: 1);

        SetupDownloadService(dbClient, []);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(agedOrphan).ShouldBeFalse();
        File.Exists(Path.Combine(orphanedDir, "aged.bin")).ShouldBeTrue();
        File.Exists(agedExcluded).ShouldBeTrue();
        File.Exists(freshOrphan).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_ZeroTorrents_OrphanedDirectoryItselfIsNotMoved()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(scanDir, "orphaned");
        Directory.CreateDirectory(orphanedDir);
        string alreadyQuarantined = Path.Combine(orphanedDir, "previous.bin");
        File.WriteAllText(alreadyQuarantined, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        SetupDownloadService(dbClient, []);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        Directory.Exists(orphanedDir).ShouldBeTrue();
        File.Exists(alreadyQuarantined).ShouldBeTrue();
        Directory.Exists(Path.Combine(orphanedDir, "orphaned")).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_ThrowingClientAndEmptyClient_OnlyEmptyClientIsScanned()
    {
        string scanDirA = Path.Combine(_tempRoot, "downloads-a");
        string orphanedDirA = Path.Combine(_tempRoot, "orphaned-a");
        string scanDirB = Path.Combine(_tempRoot, "downloads-b");
        string orphanedDirB = Path.Combine(_tempRoot, "orphaned-b");
        Directory.CreateDirectory(scanDirA);
        Directory.CreateDirectory(scanDirB);
        string fileInA = Path.Combine(scanDirA, "a-orphan.mkv");
        string fileInB = Path.Combine(scanDirB, "b-orphan.mkv");
        File.WriteAllText(fileInA, "x");
        File.WriteAllText(fileInB, "x");

        DownloadClientConfig clientA = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client A");
        DownloadClientConfig clientB = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client B");
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, clientA,
            scanDirectories: [scanDirA],
            orphanedDirectory: orphanedDirA);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, clientB,
            scanDirectories: [scanDirB],
            orphanedDirectory: orphanedDirB);

        IMockDownloadService svcA = Substitute.For<IMockDownloadService>();
        svcA.ClientConfig.Returns(clientA);
        svcA.LoginAsync().Returns(Task.CompletedTask);
        svcA.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        svcA.GetAllDownloadsLite().ThrowsAsync(new HttpRequestException("connection refused"));
        _fixture.DownloadServiceFactory.GetDownloadService(clientA).Returns(svcA);

        SetupDownloadService(clientB, []);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(fileInA).ShouldBeTrue();
        File.Exists(fileInB).ShouldBeFalse();
        Directory.GetFiles(orphanedDirB).ShouldContain(f => Path.GetFileName(f) == "b-orphan.mkv");
    }

    [Fact]
    public async Task OrphanedFiles_OneClientFails_OtherClientStillProcessed()
    {
        string scanDirA = Path.Combine(_tempRoot, "downloads-a");
        string orphanedDirA = Path.Combine(_tempRoot, "orphaned-a");
        string scanDirB = Path.Combine(_tempRoot, "downloads-b");
        string orphanedDirB = Path.Combine(_tempRoot, "orphaned-b");
        Directory.CreateDirectory(scanDirA);
        Directory.CreateDirectory(scanDirB);
        string fileInA = Path.Combine(scanDirA, "a-orphan.mkv");
        string fileInB = Path.Combine(scanDirB, "b-orphan.mkv");
        File.WriteAllText(fileInA, "x");
        File.WriteAllText(fileInB, "x");

        DownloadClientConfig clientA = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client A");
        DownloadClientConfig clientB = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client B");
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, clientA,
            scanDirectories: [scanDirA],
            orphanedDirectory: orphanedDirA);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, clientB,
            scanDirectories: [scanDirB],
            orphanedDirectory: orphanedDirB);

        IMockDownloadService svcA = Substitute.For<IMockDownloadService>();
        svcA.ClientConfig.Returns(clientA);
        svcA.LoginAsync().Returns(Task.CompletedTask);
        svcA.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        svcA.GetAllDownloadsLite().ThrowsAsync(new HttpRequestException("connection refused"));
        _fixture.DownloadServiceFactory.GetDownloadService(clientA).Returns(svcA);

        SetupDownloadService(clientB, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(fileInA).ShouldBeTrue();
        File.Exists(fileInB).ShouldBeFalse();
        Directory.GetFiles(orphanedDirB).ShouldContain(f => Path.GetFileName(f) == "b-orphan.mkv");
    }

    [Fact]
    public async Task OrphanedFiles_ClaimedPathsCallThrows_OtherClientStillProcessed()
    {
        string scanDirA = Path.Combine(_tempRoot, "downloads-a");
        string orphanedDirA = Path.Combine(_tempRoot, "orphaned-a");
        string scanDirB = Path.Combine(_tempRoot, "downloads-b");
        string orphanedDirB = Path.Combine(_tempRoot, "orphaned-b");
        Directory.CreateDirectory(scanDirA);
        Directory.CreateDirectory(scanDirB);
        string fileInA = Path.Combine(scanDirA, "a-orphan.mkv");
        string fileInB = Path.Combine(scanDirB, "b-orphan.mkv");
        File.WriteAllText(fileInA, "x");
        File.WriteAllText(fileInB, "x");

        DownloadClientConfig clientA = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client A");
        DownloadClientConfig clientB = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client B");
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, clientA,
            scanDirectories: [scanDirA],
            orphanedDirectory: orphanedDirA);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, clientB,
            scanDirectories: [scanDirB],
            orphanedDirectory: orphanedDirB);

        List<IDownloadItem> torrentsA = [DecoyTorrent()];
        IMockDownloadService svcA = Substitute.For<IMockDownloadService>();
        svcA.ClientConfig.Returns(clientA);
        svcA.LoginAsync().Returns(Task.CompletedTask);
        svcA.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        svcA.GetAllDownloadsLite().Returns(torrentsA);
        svcA.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .ThrowsAsync(new InvalidOperationException("get_config failed"));
        _fixture.DownloadServiceFactory.GetDownloadService(clientA).Returns(svcA);

        SetupDownloadService(clientB, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(fileInA).ShouldBeTrue();
        File.Exists(fileInB).ShouldBeFalse();
        Directory.GetFiles(orphanedDirB).ShouldContain(f => Path.GetFileName(f) == "b-orphan.mkv");
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Error, "Failed to get torrents").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_ConfigWithEmptyScanDirectories_IsDroppedWithoutTouchingClient()
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        IMockDownloadService svc = SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        await svc.DidNotReceive().GetAllDownloadsLite();
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Warning, "no scan directories configured").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_RootScanDirectory_SkipsClientAndKeepsEntries()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(orphanedDir);
        string agedOrphan = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(agedOrphan, "old");
        File.SetLastWriteTimeUtc(agedOrphan, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: ["/"],
            orphanedDirectory: orphanedDir,
            // Excluding every entry keeps the root scan harmless if the client is not skipped.
            excludePatterns: ["*"],
            minFileAgeHours: int.MaxValue,
            purgeAfterHours: 1);

        IMockDownloadService svc = SetupDownloadService(dbClient, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(agedOrphan).ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Warning, "Scan directory '/' cannot be the root folder").ShouldBeTrue();
        await svc.DidNotReceive().GetAllDownloadsLite();
        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFilePurged(default!, default);
    }

    [Fact]
    public async Task OrphanedFiles_AllConfigsHaveEmptyScanDirectories_NoServicesAreCalled()
    {
        DownloadClientConfig clientA = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client A");
        DownloadClientConfig clientB = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Client B");
        TestDataContextFactory.AddOrphanedFilesConfig(_fixture.DataContext, clientA, scanDirectories: []);
        TestDataContextFactory.AddOrphanedFilesConfig(_fixture.DataContext, clientB, scanDirectories: []);

        IMockDownloadService svcA = SetupDownloadService(clientA, [DecoyTorrent()]);
        IMockDownloadService svcB = SetupDownloadService(clientB, [DecoyTorrent()]);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        await svcA.DidNotReceive().GetAllDownloadsLite();
        await svcB.DidNotReceive().GetAllDownloadsLite();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Warning, "no scan directories configured", count: 2).ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Debug, "claimed paths across all clients").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_ClientFails_PurgeIsAlsoSkipped()
    {
        // Anchor the fake clock so a file can be backdated
        // by a known amount against a well-defined purge cutoff.
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);

        // Aged orphan: with a 24h purge cutoff, this file would be deleted on a healthy run.
        string agedOrphan = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(agedOrphan, "old");
        File.SetLastWriteTimeUtc(agedOrphan, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            purgeAfterHours: 24);

        IMockDownloadService svc = Substitute.For<IMockDownloadService>();
        svc.ClientConfig.Returns(dbClient);
        svc.LoginAsync().Returns(Task.CompletedTask);
        svc.GetSeedingDownloads(Arg.Any<bool>()).Returns([]);
        svc.GetAllDownloadsLite().ThrowsAsync(new HttpRequestException("connection refused"));
        _fixture.DownloadServiceFactory.GetDownloadService(dbClient).Returns(svc);

        DownloadCleaner sut = CreateSut();
        await ExecuteWithTimeAdvance(sut);

        File.Exists(agedOrphan).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_ClaimedPaths_AreRemappedAndTrimmed()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string claimedDir = Path.Combine(scanDir, "series", "show");
        string orphanFile = Path.Combine(scanDir, "orphan.mkv");
        Directory.CreateDirectory(claimedDir);
        File.WriteAllText(orphanFile, "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        dbClient.DownloadDirectorySource = "/remote/downloads";
        dbClient.DownloadDirectoryTarget = scanDir;
        _fixture.DataContext.SaveChanges();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        ITorrentItemWrapper torrent = MakeTorrent("show", "/remote/downloads/series/");
        SetupDownloadService(dbClient, [torrent]);

        await ExecuteWithTimeAdvance(CreateSut());

        Directory.Exists(claimedDir).ShouldBeTrue();
        File.Exists(orphanFile).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_FileListingThrows_FallsBackToTheDownloadName()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string claimedDir = Path.Combine(scanDir, "show");
        string orphanFile = Path.Combine(scanDir, "orphan.mkv");
        Directory.CreateDirectory(claimedDir);
        File.WriteAllText(orphanFile, "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        ITorrentItemWrapper torrent = MakeTorrent("show", scanDir);
        IMockDownloadService svc = SetupDownloadService(dbClient, [torrent]);
        svc.GetRelativeFilePathsAsync(Arg.Any<IDownloadItem>()).ThrowsAsync(new HttpRequestException("files unavailable"));

        await ExecuteWithTimeAdvance(CreateSut());

        Directory.Exists(claimedDir).ShouldBeTrue();
        File.Exists(orphanFile).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_FileListingAndClientClaims_AreMerged()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string listedDir = Path.Combine(scanDir, "listed");
        string clientClaimedDir = Path.Combine(scanDir, "client-claimed");
        string renamedDir = Path.Combine(scanDir, "renamed-display");
        string orphanFile = Path.Combine(scanDir, "orphan.mkv");
        Directory.CreateDirectory(listedDir);
        Directory.CreateDirectory(clientClaimedDir);
        Directory.CreateDirectory(renamedDir);
        File.WriteAllText(orphanFile, "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        ITorrentItemWrapper torrent = MakeTorrent("renamed-display", scanDir);
        IMockDownloadService svc = SetupDownloadService(dbClient, [torrent]);
        svc.GetRelativeFilePathsAsync(Arg.Any<IDownloadItem>())
            .Returns(Task.FromResult<IReadOnlyCollection<string>>(["listed/file1.mkv", "listed\\file2.mkv"]));
        svc.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([clientClaimedDir]));

        await ExecuteWithTimeAdvance(CreateSut());

        Directory.Exists(listedDir).ShouldBeTrue();
        Directory.Exists(clientClaimedDir).ShouldBeTrue();
        Directory.Exists(renamedDir).ShouldBeFalse();
        File.Exists(orphanFile).ShouldBeFalse();
    }

    [SkippableFact]
    [Trait("Category", "Windows")]
    public async Task OrphanedFiles_OnWindows_ClaimedFolderMatchesDifferentCasingAndSeparators()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows only");
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string claimedDir = Path.Combine(scanDir, "Show");
        string orphanFile = Path.Combine(scanDir, "orphan.mkv");
        Directory.CreateDirectory(claimedDir);
        File.WriteAllText(Path.Combine(claimedDir, "episode.mkv"), "x");
        File.WriteAllText(orphanFile, "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        ITorrentItemWrapper torrent = MakeTorrent("renamed-display", scanDir);
        IMockDownloadService svc = SetupDownloadService(dbClient, [torrent]);
        svc.GetRelativeFilePathsAsync(Arg.Any<IDownloadItem>())
            .Returns(Task.FromResult<IReadOnlyCollection<string>>(["show/episode.mkv"]));

        await ExecuteWithTimeAdvance(CreateSut());

        Directory.Exists(claimedDir).ShouldBeTrue();
        File.Exists(orphanFile).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_FilesInSameTopLevelFolder_ClaimOneFolderAndKeepIt()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string claimedDir = Path.Combine(scanDir, "Show");
        string orphanDir = Path.Combine(scanDir, "Other");
        Directory.CreateDirectory(claimedDir);
        Directory.CreateDirectory(orphanDir);
        File.WriteAllText(Path.Combine(claimedDir, "ep1.mkv"), "x");
        File.WriteAllText(Path.Combine(claimedDir, "ep2.mkv"), "x");
        File.WriteAllText(Path.Combine(orphanDir, "orphan.mkv"), "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        ITorrentItemWrapper torrent = MakeTorrent("Show", scanDir);
        IMockDownloadService svc = SetupDownloadService(dbClient, [torrent]);
        svc.GetRelativeFilePathsAsync(Arg.Any<IDownloadItem>())
            .Returns(Task.FromResult<IReadOnlyCollection<string>>(["Show/ep1.mkv", "Show/ep2.mkv"]));

        await ExecuteWithTimeAdvance(CreateSut());

        File.Exists(Path.Combine(claimedDir, "ep1.mkv")).ShouldBeTrue();
        File.Exists(Path.Combine(claimedDir, "ep2.mkv")).ShouldBeTrue();
        Directory.Exists(orphanDir).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_DownloadWithoutSavePath_ClaimsNothing()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string unclaimedFile = Path.Combine(scanDir, "show");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(unclaimedFile, "x");

        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: Path.Combine(_tempRoot, "orphaned"));

        SetupDownloadService(dbClient, [MakeTorrent("show", "")]);

        await ExecuteWithTimeAdvance(CreateSut());

        File.Exists(unclaimedFile).ShouldBeFalse();
    }

    private static void WriteFileTime(string path, DateTimeOffset timestamp) =>
        File.SetLastWriteTimeUtc(path, timestamp.UtcDateTime);

    private static void WriteDirectoryTime(string path, DateTimeOffset timestamp) =>
        Directory.SetLastWriteTimeUtc(path, timestamp.UtcDateTime);

    private async Task RunOrphanedFilesScanAsync(
        string[] scanDirectories,
        string orphanedDirectory,
        DateTimeOffset listLoadAt,
        int minFileAgeHours = 0,
        FakeTimeProvider? timeProvider = null,
        OrphanedFilesCleanupService? service = null)
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext,
            dbClient,
            scanDirectories: scanDirectories.ToList(),
            orphanedDirectory: orphanedDirectory,
            minFileAgeHours: minFileAgeHours);

        IMockDownloadService svc = SetupDownloadService(dbClient, [DecoyTorrent()]);
        FakeTimeProvider clock = timeProvider ?? new FakeTimeProvider();
        clock.SetUtcNow(listLoadAt);
        service ??= new OrphanedFilesCleanupService(
            _fixture.OrphanedFilesLogger,
            _fixture.DataContext,
            clock,
            _fixture.DryRunInterceptor,
            _fixture.EventPublisher);
        await service.ProcessAsync([svc], CancellationToken.None);
    }

    [Fact]
    public async Task OrphanedFiles_EntriesAroundListLoadGraceLimit_OnlyOlderEntriesMove()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);

        DateTimeOffset listLoadAt = DateTimeOffset.UtcNow.AddMinutes(5);
        DateTimeOffset cutoff = listLoadAt.AddMinutes(-1);

        string beforeFile = Path.Combine(scanDir, "before-file.mkv");
        string insideFile = Path.Combine(scanDir, "inside-file.mkv");
        string edgeFile = Path.Combine(scanDir, "edge-file.mkv");
        string afterFile = Path.Combine(scanDir, "after-file.mkv");
        foreach (string file in new[] { beforeFile, insideFile, edgeFile, afterFile })
        {
            File.WriteAllText(file, "x");
        }

        WriteFileTime(beforeFile, cutoff.AddSeconds(-1));
        WriteFileTime(insideFile, listLoadAt.AddSeconds(-30));
        WriteFileTime(edgeFile, cutoff.AddSeconds(1));
        WriteFileTime(afterFile, listLoadAt.AddSeconds(30));

        string beforeDir = Path.Combine(scanDir, "before-dir");
        string insideDir = Path.Combine(scanDir, "inside-dir");
        string edgeDir = Path.Combine(scanDir, "edge-dir");
        string afterDir = Path.Combine(scanDir, "after-dir");
        foreach (string dir in new[] { beforeDir, insideDir, edgeDir, afterDir })
        {
            Directory.CreateDirectory(dir);
        }

        WriteDirectoryTime(beforeDir, cutoff.AddSeconds(-1));
        WriteDirectoryTime(insideDir, listLoadAt.AddSeconds(-30));
        WriteDirectoryTime(edgeDir, cutoff.AddSeconds(1));
        WriteDirectoryTime(afterDir, listLoadAt.AddSeconds(30));

        await RunOrphanedFilesScanAsync([scanDir], orphanedDir, listLoadAt);

        File.Exists(beforeFile).ShouldBeFalse();
        Directory.Exists(beforeDir).ShouldBeFalse();
        File.Exists(Path.Combine(orphanedDir, "before-file.mkv")).ShouldBeTrue();
        Directory.Exists(Path.Combine(orphanedDir, "before-dir")).ShouldBeTrue();
        File.Exists(insideFile).ShouldBeTrue();
        File.Exists(edgeFile).ShouldBeTrue();
        File.Exists(afterFile).ShouldBeTrue();
        Directory.Exists(insideDir).ShouldBeTrue();
        Directory.Exists(edgeDir).ShouldBeTrue();
        Directory.Exists(afterDir).ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Debug, "m < 1m)", count: 6).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_EntriesCreatedWithinMinuteBeforeListLoad_AreNotMoved()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);

        string file = Path.Combine(scanDir, "fresh.mkv");
        File.WriteAllText(file, "x");
        string dir = Path.Combine(scanDir, "fresh-dir");
        Directory.CreateDirectory(dir);

        DateTimeOffset created = File.GetCreationTimeUtc(file);
        DateTimeOffset dirCreated = Directory.GetCreationTimeUtc(dir);
        DateTimeOffset latestCreated = dirCreated > created ? dirCreated : created;
        DateTimeOffset listLoadAt = latestCreated.AddSeconds(30);
        if (!OperatingSystem.IsLinux())
        {
            // Linux has no creation time, so an old write time would also age the entry.
            DateTimeOffset oldWrite = latestCreated.AddDays(-1);
            WriteFileTime(file, oldWrite);
            WriteDirectoryTime(dir, oldWrite);
        }

        await RunOrphanedFilesScanAsync([scanDir], orphanedDir, listLoadAt);

        File.Exists(file).ShouldBeTrue();
        Directory.Exists(dir).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Debug, "m < 1m)", count: 2).ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_OldFileWithNewWriteTime_IsNotMoved()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "old-file.mkv");
        File.WriteAllText(file, "x");

        DateTimeOffset created = File.GetCreationTimeUtc(file);
        DateTimeOffset listLoadAt = created.AddMinutes(5);
        WriteFileTime(file, listLoadAt.AddSeconds(-30));

        await RunOrphanedFilesScanAsync([scanDir], orphanedDir, listLoadAt);

        File.Exists(file).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_LongScan_ProtectedEntryUsesListLoadTimestamp()
    {
        string firstDir = Path.Combine(_tempRoot, "first");
        string secondDir = Path.Combine(_tempRoot, "second");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(firstDir);
        Directory.CreateDirectory(secondDir);

        string oldFile = Path.Combine(firstDir, "old.mkv");
        File.WriteAllText(oldFile, "x");
        string youngFile = Path.Combine(secondDir, "young.mkv");
        File.WriteAllText(youngFile, "x");

        DateTimeOffset listLoadAt = DateTimeOffset.UtcNow.AddMinutes(5);
        WriteFileTime(youngFile, listLoadAt.AddSeconds(-30));

        FakeTimeProvider timeProvider = new();
        OrphanedFilesCleanupService service = new(
            _fixture.OrphanedFilesLogger,
            _fixture.DataContext,
            timeProvider,
            _fixture.DryRunInterceptor,
            _fixture.EventPublisher);
        service.SetLastWriteTimeUtc = (string path, DateTime lastWriteTimeUtc, bool isDirectory) =>
        {
            if (isDirectory)
            {
                Directory.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, lastWriteTimeUtc);
            }

            timeProvider.Advance(TimeSpan.FromMinutes(5));
        };

        await RunOrphanedFilesScanAsync([firstDir, secondDir], orphanedDir, listLoadAt, timeProvider: timeProvider, service: service);

        File.Exists(oldFile).ShouldBeFalse();
        File.Exists(Path.Combine(orphanedDir, "old.mkv")).ShouldBeTrue();
        File.Exists(youngFile).ShouldBeTrue();
        File.Exists(Path.Combine(orphanedDir, "young.mkv")).ShouldBeFalse();
    }

    [Fact]
    public async Task OrphanedFiles_MinFileAgeHoursLargerThanGracePeriod_IsStillApplied()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "recent.mkv");
        File.WriteAllText(file, "x");

        DateTimeOffset created = File.GetCreationTimeUtc(file);
        DateTimeOffset listLoadAt = created.AddMinutes(5);

        await RunOrphanedFilesScanAsync([scanDir], orphanedDir, listLoadAt, minFileAgeHours: 1);

        File.Exists(file).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Debug, "h < 1h)").ShouldBeTrue();
    }

    private async Task RunScanAsync(
        string scanDir,
        string orphanedDir,
        List<IDownloadItem>? torrents = null,
        List<string>? excludePatterns = null,
        int minFileAgeHours = 0,
        int? purgeAfterHours = null)
    {
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir,
            excludePatterns: excludePatterns,
            minFileAgeHours: minFileAgeHours,
            purgeAfterHours: purgeAfterHours);

        SetupDownloadService(dbClient, torrents ?? [DecoyTorrent()]);

        await ExecuteWithTimeAdvance(CreateSut());
    }

    [Fact]
    public async Task OrphanedFiles_MovedEntry_PublishesMovedEventWithSourceAndDestination()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(Path.Combine(scanDir, "orphan.mkv"), "x");

        await RunScanAsync(scanDir, orphanedDir);

        await _fixture.EventPublisher.Received(1).PublishOrphanedFileMoved(
            Path.Combine(scanDir, "orphan.mkv"),
            Path.Combine(orphanedDir, "orphan.mkv"));
    }

    [Fact]
    public async Task OrphanedFiles_NameCollision_PublishesSuffixedDestination()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        File.WriteAllText(Path.Combine(orphanedDir, "dupe.mkv"), "existing");
        File.WriteAllText(Path.Combine(scanDir, "dupe.mkv"), "new");

        await RunScanAsync(scanDir, orphanedDir);

        string destination = Directory.GetFiles(orphanedDir).Single(f => Path.GetFileName(f).StartsWith("dupe.mkv_"));
        await _fixture.EventPublisher.Received(1).PublishOrphanedFileMoved(Path.Combine(scanDir, "dupe.mkv"), destination);
    }

    [Fact]
    public async Task OrphanedFiles_ClaimedEntry_PublishesNothing()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(Path.Combine(scanDir, "claimed-show"));

        await RunScanAsync(scanDir, Path.Combine(_tempRoot, "orphaned"), [MakeTorrent("claimed-show", scanDir)]);

        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
    }

    [Fact]
    public async Task OrphanedFiles_ExcludedEntry_PublishesNothing()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(Path.Combine(scanDir, "stuff.nfo"), "metadata");

        await RunScanAsync(scanDir, Path.Combine(_tempRoot, "orphaned"), excludePatterns: ["*.nfo"]);

        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
    }

    [Fact]
    public async Task OrphanedFiles_RecentEntry_PublishesNothing()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(Path.Combine(scanDir, "fresh.mkv"), "x");

        await RunScanAsync(scanDir, Path.Combine(_tempRoot, "orphaned"), minFileAgeHours: 1);

        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
    }

    [Fact]
    public async Task OrphanedFiles_OrphanedDirectoryInsideScanDirectory_PublishesNothing()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(scanDir, "orphaned");
        Directory.CreateDirectory(orphanedDir);

        await RunScanAsync(scanDir, orphanedDir);

        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
    }

    [Fact]
    public async Task OrphanedFiles_DateCannotBeSet_EntryStaysAndIsNotPurgedOrPublished()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(file, "x");
        File.SetLastWriteTimeUtc(file, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime originalWriteTime = File.GetLastWriteTimeUtc(file);

        OrphanedFilesCleanupService service = (OrphanedFilesCleanupService)_fixture.OrphanedFilesService;
        service.SetLastWriteTimeUtc = (string _, DateTime _, bool _) => throw new UnauthorizedAccessException("not owner");

        await RunScanAsync(scanDir, orphanedDir, purgeAfterHours: 24);

        File.Exists(file).ShouldBeTrue();
        File.GetLastWriteTimeUtc(file).ShouldBe(originalWriteTime);
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Warning, "needs permission to reset its age", count: 1).ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Error, "Failed to handle orphaned entry").ShouldBeTrue();
        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFilePurged(default!, default);
    }

    [Fact]
    public async Task OrphanedFiles_FailedMove_RestoresLastWriteTime()
    {
        DateTimeOffset fakeNow = DateTimeOffset.UtcNow.AddMinutes(2);
        _fixture.TimeProvider.SetUtcNow(fakeNow);
        DateTime now = fakeNow.UtcDateTime;

        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(orphanedDir, "not a directory");
        string file = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(file, "x");
        DateTime originalWriteTime = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, originalWriteTime);

        List<(string Path, DateTime Time)> calls = new();
        OrphanedFilesCleanupService service = (OrphanedFilesCleanupService)_fixture.OrphanedFilesService;
        service.SetLastWriteTimeUtc = (string path, DateTime time, bool isDirectory) =>
        {
            calls.Add((path, time));
            if (isDirectory)
            {
                Directory.SetLastWriteTimeUtc(path, time);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, time);
            }
        };

        await RunScanAsync(scanDir, orphanedDir);

        File.Exists(file).ShouldBeTrue();
        File.GetLastWriteTimeUtc(file).ShouldBe(originalWriteTime);
        calls.Count.ShouldBe(2);
        calls[0].Path.ShouldBe(file);
        calls[0].Time.ShouldBeGreaterThanOrEqualTo(now);
        calls[1].Path.ShouldBe(file);
        calls[1].Time.ShouldBe(originalWriteTime);
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Error, "Failed to handle orphaned entry").ShouldBeTrue();
        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
    }

    [Fact]
    public async Task OrphanedFiles_FailedMove_PublishesNothing()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(file, "x");
        _fixture.DryRunInterceptor.ClearSubstitute(ClearOptions.CallActions);
        _fixture.DryRunInterceptor.When(x => x.Intercept(Arg.Any<Action>(), Arg.Any<string?>()))
            .Do(_ => throw new IOException("disk full"));

        await RunScanAsync(scanDir, Path.Combine(_tempRoot, "orphaned"));

        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFileMoved(default!, default!);
        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Error, "Failed to handle orphaned entry").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_DryRun_KeepsEntryAndStillPublishesMovedEvent()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(file, "x");
        _fixture.DryRunInterceptor.ClearSubstitute(ClearOptions.CallActions);

        await RunScanAsync(scanDir, orphanedDir);

        File.Exists(file).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        await _fixture.EventPublisher.Received(1).PublishOrphanedFileMoved(file, Path.Combine(orphanedDir, "orphan.mkv"));
    }

    [Fact]
    public async Task OrphanedFiles_ThrowingPublisher_DoesNotStopScanOrLogMoveFailure()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(Path.Combine(scanDir, "a.mkv"), "x");
        File.WriteAllText(Path.Combine(scanDir, "b.mkv"), "x");
        _fixture.EventPublisher.PublishOrphanedFileMoved(Arg.Any<string>(), Arg.Any<string>())
            .ThrowsAsync(new InvalidOperationException("publish failed"));

        await RunScanAsync(scanDir, orphanedDir);

        File.Exists(Path.Combine(orphanedDir, "a.mkv")).ShouldBeTrue();
        File.Exists(Path.Combine(orphanedDir, "b.mkv")).ShouldBeTrue();
        await _fixture.EventPublisher.Received(2).PublishOrphanedFileMoved(Arg.Any<string>(), Arg.Any<string>());
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Error, "Failed to publish orphaned entry moved event").ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Error, "Failed to handle orphaned entry").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_PurgedEntry_PublishesPurgedEventForAgedEntriesOnly()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        string aged = Path.Combine(orphanedDir, "aged.bin");
        string fresh = Path.Combine(orphanedDir, "fresh.bin");
        File.WriteAllText(aged, "old");
        File.WriteAllText(fresh, "new");
        File.SetLastWriteTimeUtc(aged, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(fresh, new DateTime(2030, 1, 1, 11, 0, 0, DateTimeKind.Utc));

        await RunScanAsync(scanDir, orphanedDir, purgeAfterHours: 24);

        File.Exists(aged).ShouldBeFalse();
        await _fixture.EventPublisher.Received(1).PublishOrphanedFilePurged(aged, 24);
        await _fixture.EventPublisher.DidNotReceive().PublishOrphanedFilePurged(fresh, Arg.Any<int>());
    }

    [Fact]
    public async Task OrphanedFiles_PurgeDryRun_KeepsEntryAndStillPublishesPurgedEvent()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));
        _fixture.DryRunInterceptor.ClearSubstitute(ClearOptions.CallActions);
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        string aged = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(aged, "old");
        File.SetLastWriteTimeUtc(aged, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        await RunScanAsync(scanDir, orphanedDir, purgeAfterHours: 24);

        File.Exists(aged).ShouldBeTrue();
        await _fixture.EventPublisher.Received(1).PublishOrphanedFilePurged(aged, 24);
    }

    [Fact]
    public async Task OrphanedFiles_ThrowingPurgePublisher_DoesNotStopPurge()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        string first = Path.Combine(orphanedDir, "a.bin");
        string second = Path.Combine(orphanedDir, "b.bin");
        foreach (string file in new[] { first, second })
        {
            File.WriteAllText(file, "old");
            File.SetLastWriteTimeUtc(file, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }
        _fixture.EventPublisher.PublishOrphanedFilePurged(Arg.Any<string>(), Arg.Any<int>())
            .ThrowsAsync(new InvalidOperationException("publish failed"));

        await RunScanAsync(scanDir, orphanedDir, purgeAfterHours: 24);

        File.Exists(first).ShouldBeFalse();
        File.Exists(second).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasLogContainingAtLeastOnce(LogLevel.Error, "Failed to publish orphaned entry purged event").ShouldBeTrue();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Error, "Failed to purge orphaned entry").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_DryRunSameNameInTwoScanDirectories_PublishesDistinctDestinations()
    {
        _fixture.DryRunInterceptor.ClearSubstitute(ClearOptions.CallActions);
        string tvDir = Path.Combine(_tempRoot, "tv");
        string moviesDir = Path.Combine(_tempRoot, "movies");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(tvDir);
        Directory.CreateDirectory(moviesDir);
        File.WriteAllText(Path.Combine(tvDir, "dupe.mkv"), "tv");
        File.WriteAllText(Path.Combine(moviesDir, "dupe.mkv"), "movie");
        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [tvDir, moviesDir],
            orphanedDirectory: orphanedDir);
        SetupDownloadService(dbClient, [DecoyTorrent()]);

        await ExecuteWithTimeAdvance(CreateSut());

        List<string> destinations = _fixture.EventPublisher.ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IEventPublisher.PublishOrphanedFileMoved))
            .Select(call => (string)call.GetArguments()[1]!)
            .ToList();
        destinations.Count.ShouldBe(2);
        destinations.Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task OrphanedFiles_FailedPurge_LogsErrorAndPublishesNothing()
    {
        _fixture.TimeProvider.SetUtcNow(new DateTimeOffset(2030, 1, 1, 12, 0, 0, TimeSpan.Zero));
        _fixture.DryRunInterceptor.ClearSubstitute(ClearOptions.CallActions);
        _fixture.DryRunInterceptor.When(x => x.Intercept(Arg.Any<Action>(), Arg.Is<string?>(e => e != null && e.Contains("DeleteOrphanedEntry"))))
            .Do(_ => throw new IOException("read-only"));
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        Directory.CreateDirectory(orphanedDir);
        string aged = Path.Combine(orphanedDir, "aged.bin");
        File.WriteAllText(aged, "old");
        File.SetLastWriteTimeUtc(aged, new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        await RunScanAsync(scanDir, orphanedDir, purgeAfterHours: 24);

        _fixture.OrphanedFilesLogger.HasLogContaining(LogLevel.Error, "Failed to purge orphaned entry").ShouldBeTrue();
        await _fixture.EventPublisher.DidNotReceiveWithAnyArgs().PublishOrphanedFilePurged(default!, default);
    }

    [Fact]
    public async Task OrphanedFiles_CancelledDuringFirstEntry_CompletesFirstAndStops()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        File.WriteAllText(Path.Combine(scanDir, "one.mkv"), "1");
        File.WriteAllText(Path.Combine(scanDir, "two.mkv"), "2");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);
        SetupDownloadService(dbClient, [DecoyTorrent()]);

        using CancellationTokenSource cts = new();
        OrphanedFilesCleanupService orphanedService = (OrphanedFilesCleanupService)_fixture.OrphanedFilesService;
        Action<string, DateTime, bool> original = orphanedService.SetLastWriteTimeUtc;
        orphanedService.SetLastWriteTimeUtc = (path, date, isDirectory) =>
        {
            original(path, date, isDirectory);
            cts.Cancel();
        };

        DownloadCleaner sut = CreateSut();
        Task execute = sut.ExecuteAsync(cts.Token);
        _fixture.TimeProvider.Advance(TimeSpan.FromSeconds(10));

        await Should.ThrowAsync<OperationCanceledException>(() => execute);

        Directory.GetFiles(scanDir).Length.ShouldBe(1);
        Directory.GetFiles(orphanedDir).Length.ShouldBe(1);
        await _fixture.EventPublisher.Received(1).PublishOrphanedFileMoved(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task OrphanedFiles_PendingGetAllDownloadsLite_CancelsAtOnceWithoutMovingEntries()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphan = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IMockDownloadService svc = SetupDownloadService(dbClient, []);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<List<IDownloadItem>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.GetAllDownloadsLite().Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });

        using CancellationTokenSource cts = new();
        Task process = _fixture.OrphanedFilesService.ProcessAsync([svc], cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => process.WaitAsync(TimeSpan.FromSeconds(30)));
        File.Exists(orphan).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Error, "Failed to get torrents").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_PendingGetRelativeFilePaths_CancelsAtOnceWithoutMovingEntries()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphan = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IMockDownloadService svc = SetupDownloadService(dbClient, [MakeTorrent("claimed", scanDir)]);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyCollection<string>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.GetRelativeFilePathsAsync(Arg.Any<IDownloadItem>()).Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });

        using CancellationTokenSource cts = new();
        Task process = _fixture.OrphanedFilesService.ProcessAsync([svc], cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => process.WaitAsync(TimeSpan.FromSeconds(30)));
        File.Exists(orphan).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Debug, "failed to resolve files").ShouldBeTrue();
    }

    [Fact]
    public async Task OrphanedFiles_PendingGetClientClaimedPaths_CancelsAtOnceWithoutMovingEntries()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string orphan = Path.Combine(scanDir, "orphan.mkv");
        File.WriteAllText(orphan, "x");

        TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        DownloadClientConfig dbClient = _fixture.DataContext.DownloadClients.First();
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext, dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IMockDownloadService svc = SetupDownloadService(dbClient, []);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<string>> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        svc.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>()).Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });

        using CancellationTokenSource cts = new();
        Task process = _fixture.OrphanedFilesService.ProcessAsync([svc], cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => process.WaitAsync(TimeSpan.FromSeconds(30)));
        File.Exists(orphan).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
        _fixture.OrphanedFilesLogger.HasNoLogContaining(LogLevel.Error, "Failed to get torrents").ShouldBeTrue();
    }

    [Theory]
    [InlineData("relative-orphaned")]
    [InlineData("/data/../orphaned")]
    public async Task OrphanedFiles_InvalidOrphanedDirectory_SkipLogNamesClient(string orphanedDirectory)
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(scanDir);

        DownloadClientConfig client = TestDataContextFactory.AddDownloadClient(_fixture.DataContext, name: "Legacy Client");
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext,
            client,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDirectory);

        IMockDownloadService svc = SetupDownloadService(client, [DecoyTorrent()]);

        await _fixture.OrphanedFilesService.ProcessAsync([svc], CancellationToken.None);

        _fixture.OrphanedFilesLogger
            .HasLogContainingAtLeastOnce(LogLevel.Warning, "Legacy Client")
            .ShouldBeTrue();
    }
}
