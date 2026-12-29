using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Files;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs;

public sealed class HardLinkScannerTests
{
    public interface IPlainUnlinkedClient : IUnlinkedCapable
    {
    }

    private readonly IHardLinkFileService _hardLinkFileService;
    private readonly ILogger<HardLinkScanner> _logger;
    private readonly ITorrentItemWrapper _torrent;
    private readonly HardLinkScanner _sut;

    public HardLinkScannerTests()
    {
        _hardLinkFileService = Substitute.For<IHardLinkFileService>();
        _logger = Substitute.For<ILogger<HardLinkScanner>>();
        _torrent = Substitute.For<ITorrentItemWrapper>();
        _sut = new HardLinkScanner(_logger, _hardLinkFileService);
    }

    private static IPlainUnlinkedClient CreateClient(IEnumerable<(string FilePath, HardLinkScanAction Action)>? files)
    {
        IPlainUnlinkedClient client = Substitute.For<IPlainUnlinkedClient>();
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(Task.FromResult(files));
        return client;
    }

    [Fact]
    public async Task NoScanItems_ReportsAnError()
    {
        IPlainUnlinkedClient client = CreateClient(null);

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeFalse();
        hasErrors.ShouldBeTrue();
        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
    }

    [Fact]
    public async Task ScanItemsThrow_ReportsAnError_AndLogsError()
    {
        IPlainUnlinkedClient client = Substitute.For<IPlainUnlinkedClient>();
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>()).ThrowsAsync(new InvalidOperationException("boom"));

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeFalse();
        hasErrors.ShouldBeTrue();
        _logger.HasLogContaining(LogLevel.Error, "failed to find torrent files for").ShouldBeTrue();
        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
    }

    [Fact]
    public async Task TreatAsLinked_ReportsHardlinks_WithoutCheckingTheFile()
    {
        IPlainUnlinkedClient client = CreateClient([("/downloads/file1.mkv", HardLinkScanAction.TreatAsLinked)]);

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeTrue();
        hasErrors.ShouldBeFalse();
        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
    }

    [Fact]
    public async Task SkipUnwanted_DoesNotCheckTheFile()
    {
        IPlainUnlinkedClient client = CreateClient([("/downloads/skipped.mkv", HardLinkScanAction.SkipUnwanted)]);

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeFalse();
        hasErrors.ShouldBeFalse();
        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
        _logger.HasLogContaining(LogLevel.Debug, "file is not downloaded").ShouldBeTrue();
    }

    [Fact]
    public async Task NegativeCount_ReportsAnError_AndLogsError()
    {
        _hardLinkFileService.GetHardLinkCount("/downloads/file1.mkv", false).Returns(-1);
        IPlainUnlinkedClient client = CreateClient([("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks)]);

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeFalse();
        hasErrors.ShouldBeTrue();
        _logger.HasLogContaining(LogLevel.Error, "file does not exist or insufficient permissions").ShouldBeTrue();
    }

    [Fact]
    public async Task PositiveCount_ReportsHardlinks_AndStopsAtTheFirstOne()
    {
        _hardLinkFileService.GetHardLinkCount("/downloads/file1.mkv", false).Returns(1);
        IPlainUnlinkedClient client = CreateClient(
        [
            ("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks),
            ("/downloads/file2.mkv", HardLinkScanAction.CheckHardLinks),
        ]);

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeTrue();
        hasErrors.ShouldBeFalse();
        _hardLinkFileService.DidNotReceive().GetHardLinkCount("/downloads/file2.mkv", Arg.Any<bool>());
    }

    [Fact]
    public async Task AllCountsZero_ReportsNoHardlinks()
    {
        _hardLinkFileService.GetHardLinkCount(Arg.Any<string>(), Arg.Any<bool>()).Returns(0);
        IPlainUnlinkedClient client = CreateClient(
        [
            ("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks),
            ("/downloads/file2.mkv", HardLinkScanAction.CheckHardLinks),
        ]);

        (bool hasHardlinks, bool hasErrors) = await _sut.ScanForHardLinksAsync(client, _torrent, false);

        hasHardlinks.ShouldBeFalse();
        hasErrors.ShouldBeFalse();
        _hardLinkFileService.Received(2).GetHardLinkCount(Arg.Any<string>(), false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IgnoreRootDirsFlag_IsPassedToTheHardLinkCount(bool ignoreRootDirs)
    {
        IPlainUnlinkedClient client = CreateClient([("/downloads/file1.mkv", HardLinkScanAction.CheckHardLinks)]);

        await _sut.ScanForHardLinksAsync(client, _torrent, ignoreRootDirs);

        _hardLinkFileService.Received(1).GetHardLinkCount("/downloads/file1.mkv", ignoreRootDirs);
    }

    [Fact]
    public async Task ScanItemsHang_Stop_CancelsWithoutCheckingFiles()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IEnumerable<(string FilePath, HardLinkScanAction Action)>?> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IPlainUnlinkedClient client = Substitute.For<IPlainUnlinkedClient>();
        client.GetHardLinkScanItemsAsync(Arg.Any<ITorrentItemWrapper>()).Returns(_ =>
        {
            started.SetResult();
            return pending.Task;
        });
        using CancellationTokenSource cts = new();

        Task<(bool HasHardlinks, bool HasErrors)> scan = _sut.ScanForHardLinksAsync(client, _torrent, false, cts.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() => scan.WaitAsync(TimeSpan.FromSeconds(30)));
        _hardLinkFileService.DidNotReceiveWithAnyArgs().GetHardLinkCount(default!, default);
    }
}
