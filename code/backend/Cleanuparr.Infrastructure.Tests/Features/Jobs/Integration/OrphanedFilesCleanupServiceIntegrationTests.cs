using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs.Integration;

[Collection(IntegrationTestCollection.Name)]
public class OrphanedFilesCleanupServiceIntegrationTests : IDisposable
{
    private readonly IntegrationTestFixture _fixture;
    private readonly string _tempRoot;

    public OrphanedFilesCleanupServiceIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.DryRunInterceptor.When(x => x.Intercept(Arg.Any<Action>(), Arg.Any<string?>()))
            .Do(callInfo => ((Action)callInfo.Args()[0]).Invoke());
        _tempRoot = Path.Combine(Path.GetTempPath(), "cleanuparr-integration", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private async Task RunServiceAsync(string scanDir, string orphanedDir, DateTimeOffset listLoadAt)
    {
        DownloadClientConfig dbClient = TestDataContextFactory.AddDownloadClient(_fixture.DataContext);
        TestDataContextFactory.AddOrphanedFilesConfig(
            _fixture.DataContext,
            dbClient,
            scanDirectories: [scanDir],
            orphanedDirectory: orphanedDir);

        IMockDownloadService service = Substitute.For<IMockDownloadService>();
        service.ClientConfig.Returns(dbClient);
        service.GetAllDownloadsLite().Returns([]);
        service.GetClientClaimedPathsAsync(Arg.Any<IReadOnlyList<IDownloadItem>>())
            .Returns(Task.FromResult<IReadOnlyList<string>>([]));

        _fixture.TimeProvider.SetUtcNow(listLoadAt);
        await _fixture.OrphanedFilesService.ProcessAsync([service], CancellationToken.None);
    }

    [Fact]
    public async Task FreshFileAndFolder_StayInScanDirectory()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "fresh.mkv");
        File.WriteAllText(file, "x");
        string folder = Path.Combine(scanDir, "fresh-dir");
        Directory.CreateDirectory(folder);

        DateTimeOffset latestCreated = File.GetCreationTimeUtc(file);
        if (Directory.GetCreationTimeUtc(folder) > latestCreated)
        {
            latestCreated = Directory.GetCreationTimeUtc(folder);
        }

        await RunServiceAsync(scanDir, orphanedDir, latestCreated.AddSeconds(30));

        File.Exists(file).ShouldBeTrue();
        Directory.Exists(folder).ShouldBeTrue();
        Directory.Exists(orphanedDir).ShouldBeFalse();
    }

    [Fact]
    public async Task AgedFileAndFolder_MoveToOrphanedDirectory()
    {
        string scanDir = Path.Combine(_tempRoot, "downloads");
        string orphanedDir = Path.Combine(_tempRoot, "orphaned");
        Directory.CreateDirectory(scanDir);
        string file = Path.Combine(scanDir, "aged.mkv");
        File.WriteAllText(file, "aged");
        string folder = Path.Combine(scanDir, "aged-dir");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "episode.mkv"), "episode");

        await RunServiceAsync(scanDir, orphanedDir, DateTimeOffset.UtcNow.AddMinutes(5));

        File.Exists(file).ShouldBeFalse();
        Directory.Exists(folder).ShouldBeFalse();
        File.ReadAllText(Path.Combine(orphanedDir, "aged.mkv")).ShouldBe("aged");
        File.ReadAllText(Path.Combine(orphanedDir, "aged-dir", "episode.mkv")).ShouldBe("episode");
    }
}
