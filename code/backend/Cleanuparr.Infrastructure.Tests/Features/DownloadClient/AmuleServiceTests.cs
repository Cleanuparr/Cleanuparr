using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Entities.HealthCheck;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class AmuleServiceTests : IDisposable
{
    private readonly AmuleServiceFixture _fixture = new();

    public AmuleServiceTests()
    {
        _fixture.ResetMocks();
    }

    public void Dispose()
    {
        _fixture.Dispose();
    }

    private void ArrangeDownloads(params AmuleDownload[] downloads)
    {
        _fixture.ClientWrapper.GetDownloadsAsync().Returns(downloads.ToList());
        _fixture.ClientWrapper.GetCategoriesAsync().Returns([AmuleTestData.Category(0, "Default", "/downloads/incoming")]);
    }

    private void ArrangeFinishedShared()
    {
        _fixture.ClientWrapper.GetSharedAsync().Returns([AmuleTestData.SharedFile()]);
        _fixture.ClientWrapper.GetSharedFileAsync(AmuleTestData.Hash).Returns(AmuleTestData.SharedDetail());
    }

    private static void SetErroredStrikes(ushort maxStrikes) =>
        ContextProvider.Set(nameof(QueueCleanerConfig), new QueueCleanerConfig
        {
            Id = Guid.NewGuid(),
            Errored = new ErroredConfig { MaxStrikes = maxStrikes },
        });

    private void SetMalwareBlockerContext(ContentBlockerConfig? config = null)
    {
        ContextProvider.Set(config ?? new ContentBlockerConfig());
        ContextProvider.Set(nameof(InstanceType), (object)InstanceType.Sonarr);

        _fixture.BlocklistProvider.GetBlocklistType(Arg.Any<InstanceType>()).Returns(BlocklistType.Blacklist);
        _fixture.BlocklistProvider.GetPatterns(Arg.Any<InstanceType>()).Returns(new ConcurrentBag<string>());
        _fixture.BlocklistProvider.GetRegexes(Arg.Any<InstanceType>()).Returns(new ConcurrentBag<Regex>());
    }

    private void ArrangeNameIsBlocked(bool blocked) =>
        _fixture.FilenameEvaluator
            .IsValid(Arg.Any<string>(), Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>())
            .Returns(!blocked);

    #region Login and health

    [Fact]
    public async Task LoginAsync_DaemonReady_LogsIn()
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = true, SnapshotReady = true });

        await _fixture.CreateSut().LoginAsync();

        await _fixture.ClientWrapper.Received(1).LoginAsync();
    }

    [Theory]
    [InlineData(false, true, "not connected")]
    [InlineData(true, false, "not loaded")]
    public async Task LoginAsync_DaemonNotReady_ThrowsWithoutLoggingIn(bool ecConnected, bool snapshotReady, string expected)
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = ecConnected, SnapshotReady = snapshotReady });

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().LoginAsync());

        exception.Message.ShouldContain(expected);
        await _fixture.ClientWrapper.DidNotReceive().LoginAsync();
    }

    [Theory]
    [InlineData("3.1.0")]
    [InlineData("3.1")]
    public async Task LoginAsync_OldAmuleApi_ThrowsWithoutLoggingIn(string version)
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = true, SnapshotReady = true });
        _fixture.ClientWrapper.GetVersionAsync().Returns(new AmuleVersionResponse { AmuleapiVersion = version });

        AmuleClientException exception = await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().LoginAsync());

        exception.Message.ShouldContain("3.2.0 or newer");
        await _fixture.ClientWrapper.DidNotReceive().LoginAsync();
    }

    [Theory]
    [InlineData("3.2.0")]
    [InlineData("3.2")]
    [InlineData("3.10.1")]
    [InlineData("GIT")]
    [InlineData("")]
    public async Task LoginAsync_SupportedOrUnparseableVersion_LogsIn(string version)
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = true, SnapshotReady = true });
        _fixture.ClientWrapper.GetVersionAsync().Returns(new AmuleVersionResponse { AmuleapiVersion = version });

        await _fixture.CreateSut().LoginAsync();

        await _fixture.ClientWrapper.Received(1).LoginAsync();
    }

    [Fact]
    public async Task HealthCheckAsync_OldAmuleApi_IsUnhealthy()
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = true, SnapshotReady = true });
        _fixture.ClientWrapper.GetVersionAsync().Returns(new AmuleVersionResponse { AmuleapiVersion = "3.1.0" });

        HealthCheckResult result = await _fixture.CreateSut().HealthCheckAsync();

        result.IsHealthy.ShouldBeFalse();
        result.ErrorMessage.ShouldContain("3.2.0 or newer");
    }

    [Fact]
    public async Task LoginAsync_NoHealthBody_Throws()
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns((AmuleHealthResponse?)null);

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().LoginAsync());
    }

    [Fact]
    public async Task HealthCheckAsync_DaemonReady_IsHealthy()
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = true, SnapshotReady = true });

        HealthCheckResult result = await _fixture.CreateSut().HealthCheckAsync();

        result.IsHealthy.ShouldBeTrue();
    }

    [Fact]
    public async Task HealthCheckAsync_LoginFails_IsUnhealthyWithMessage()
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = true, SnapshotReady = true });
        _fixture.ClientWrapper.LoginAsync().ThrowsAsync(new AmuleClientException("invalid_credentials"));

        HealthCheckResult result = await _fixture.CreateSut().HealthCheckAsync();

        result.IsHealthy.ShouldBeFalse();
        result.ErrorMessage.ShouldContain("invalid_credentials");
    }

    [Fact]
    public async Task HealthCheckAsync_DaemonNotConnected_IsUnhealthy()
    {
        _fixture.ClientWrapper.GetHealthAsync().Returns(new AmuleHealthResponse { EcConnected = false, SnapshotReady = true });

        HealthCheckResult result = await _fixture.CreateSut().HealthCheckAsync();

        result.IsHealthy.ShouldBeFalse();
        await _fixture.ClientWrapper.DidNotReceive().LoginAsync();
    }

    #endregion

    #region Queue check

    [Fact]
    public async Task ShouldRemove_DownloadNotFound_ReturnsEmptyResult()
    {
        ArrangeDownloads(AmuleTestData.Download(hash: "ffffffffffffffffffffffffffffffff"));

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    [Fact]
    public async Task ShouldRemove_QueueMissAndFinishedSharedFile_FindsItWithTheArrId()
    {
        ArrangeDownloads();
        ArrangeFinishedShared();

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash + "00000000", []);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.Item!.DownloadId.ShouldBe(AmuleTestData.Hash + "00000000");
        result.Item.Category.ShouldBe("Default");
    }

    [Fact]
    public async Task ShouldRemove_QueueMissAndIncompleteSharedFile_ReturnsNotFound()
    {
        ArrangeDownloads();
        _fixture.ClientWrapper.GetSharedAsync().Returns([AmuleTestData.SharedFile(incomplete: true)]);

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.Found.ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldRemove_NoDownloadList_Throws()
    {
        _fixture.ClientWrapper.GetDownloadsAsync().Returns((List<AmuleDownload>?)null);

        await Should.ThrowAsync<AmuleClientException>(() => _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []));
    }

    [Theory]
    [InlineData("5B1B97AEFE77A46998F2332E63DE076E")]
    [InlineData("5b1b97aefe77a46998f2332e63de076e00000000")]
    public async Task ShouldRemove_MatchesBridgeIdForms_AndKeepsTheArrIdLowercased(string downloadId)
    {
        ArrangeDownloads(AmuleTestData.Download());
        _fixture.RuleEvaluator.EvaluateStallRulesAsync(Arg.Any<AmuleItemWrapper>()).Returns((false, DeleteReason.None, false, false));

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(downloadId, []);

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
        result.Item!.DownloadId.ShouldBe(downloadId.ToLowerInvariant());
        result.Item.Category.ShouldBe("Default");
        result.Item.SavePath.ShouldBe("/downloads/incoming");
    }

    [Fact]
    public async Task ShouldRemove_IgnoredDownload_IsFoundButNotEvaluated()
    {
        ArrangeDownloads(AmuleTestData.Download());

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, [AmuleTestData.Hash + "00000000"]);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        await _fixture.RuleEvaluator.DidNotReceive().EvaluateStallRulesAsync(Arg.Any<AmuleItemWrapper>());
        await _fixture.RuleEvaluator.DidNotReceive().EvaluateSlowRulesAsync(Arg.Any<AmuleItemWrapper>());
    }

    [Fact]
    public async Task ShouldRemove_StalledDownload_AsksTheStallRules()
    {
        ArrangeDownloads(AmuleTestData.Download(speed: 0, totalSources: 2, unavailableSources: 2));
        _fixture.RuleEvaluator.EvaluateStallRulesAsync(Arg.Any<AmuleItemWrapper>()).Returns((true, DeleteReason.Stalled, true, false));

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.Stalled);
        result.DeleteFromClient.ShouldBeTrue();
        await _fixture.RuleEvaluator.Received(1).EvaluateStallRulesAsync(Arg.Any<AmuleItemWrapper>());
    }

    [Fact]
    public async Task ShouldRemove_IdleDownloadWithAvailableSource_IsNotStalled()
    {
        ArrangeDownloads(AmuleTestData.Download(speed: 0, totalSources: 3, unavailableSources: 1));

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeFalse();
        await _fixture.RuleEvaluator.DidNotReceive().EvaluateStallRulesAsync(Arg.Any<AmuleItemWrapper>());
    }

    [Fact]
    public async Task ShouldRemove_SlowDownload_AsksTheSlowRules()
    {
        ArrangeDownloads(AmuleTestData.Download(speed: 10, totalSources: 2));
        _fixture.RuleEvaluator.EvaluateSlowRulesAsync(Arg.Any<AmuleItemWrapper>()).Returns((true, DeleteReason.SlowSpeed, true, false));

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.SlowSpeed);
    }

    [Theory]
    [InlineData("erroneous")]
    [InlineData("insufficient_disk")]
    public async Task ShouldRemove_ErroredBelowMaxStrikes_StrikesAndResumes(string status)
    {
        SetErroredStrikes(3);
        ArrangeDownloads(AmuleTestData.Download(status: status));
        _fixture.Striker
            .StrikeAndCheckLimit(AmuleTestData.Hash, Arg.Any<string>(), (ushort)3, StrikeType.Errored, Arg.Any<long?>())
            .Returns(false);

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeFalse();
        await _fixture.ClientWrapper.Received(1).SetActionAsync(AmuleTestData.Hash, "resume");
    }

    [Fact]
    public async Task ShouldRemove_ErroredAtMaxStrikes_RemovesWithoutResuming()
    {
        SetErroredStrikes(3);
        ArrangeDownloads(AmuleTestData.Download(status: "erroneous"));
        _fixture.Striker
            .StrikeAndCheckLimit(AmuleTestData.Hash, Arg.Any<string>(), (ushort)3, StrikeType.Errored, Arg.Any<long?>())
            .Returns(true);

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.Errored);
        await _fixture.ClientWrapper.DidNotReceive().SetActionAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task ShouldRemove_ResumeFails_StillReportsNoRemoval()
    {
        SetErroredStrikes(3);
        ArrangeDownloads(AmuleTestData.Download(status: "erroneous"));
        _fixture.Striker
            .StrikeAndCheckLimit(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ushort>(), StrikeType.Errored, Arg.Any<long?>())
            .Returns(false);
        _fixture.ClientWrapper.SetActionAsync(Arg.Any<string>(), Arg.Any<string>()).ThrowsAsync(new AmuleClientException("boom"));

        DownloadCheckResult result = await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task ShouldRemove_RecoveredDownload_ResetsTheErroredStrike()
    {
        SetErroredStrikes(3);
        ArrangeDownloads(AmuleTestData.Download(status: "downloading", speed: 0, totalSources: 1));

        await _fixture.CreateSut().ShouldRemoveFromArrQueueAsync(AmuleTestData.Hash, []);

        await _fixture.Striker.Received(1).ResetStrikeAsync(AmuleTestData.Hash, Arg.Any<string>(), StrikeType.Errored);
    }

    #endregion

    #region Malware blocker

    [Fact]
    public async Task BlockUnwantedFiles_DownloadNotFound_ReturnsEmptyResult()
    {
        ArrangeDownloads();

        BlockFilesResult result = await _fixture.CreateSut().BlockUnwantedFilesAsync(AmuleTestData.Hash, []);

        result.Found.ShouldBeFalse();
        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task BlockUnwantedFiles_QueueMissAndFinishedSharedFile_IsScanned()
    {
        ArrangeDownloads();
        ArrangeFinishedShared();
        SetMalwareBlockerContext();
        ArrangeNameIsBlocked(false);

        BlockFilesResult result = await _fixture.CreateSut().BlockUnwantedFilesAsync(AmuleTestData.Hash, []);

        result.Found.ShouldBeTrue();
        result.Item!.Name.ShouldBe("Shared.Movie.2020.mkv");
        _fixture.FilenameEvaluator.Received(1).IsValid("Shared.Movie.2020.mkv", Arg.Any<BlocklistType>(), Arg.Any<ConcurrentBag<string>>(), Arg.Any<ConcurrentBag<Regex>>());
    }

    [Fact]
    public async Task BlockUnwantedFiles_IgnoredDownload_IsNotScanned()
    {
        ArrangeDownloads(AmuleTestData.Download());
        SetMalwareBlockerContext();
        ArrangeNameIsBlocked(true);

        BlockFilesResult result = await _fixture.CreateSut().BlockUnwantedFilesAsync(AmuleTestData.Hash, ["default"]);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        _fixture.FilenameEvaluator.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task BlockUnwantedFiles_BlockedName_RemovesTheWholeDownload()
    {
        ArrangeDownloads(AmuleTestData.Download(name: "setup.exe"));
        SetMalwareBlockerContext();
        ArrangeNameIsBlocked(true);

        BlockFilesResult result = await _fixture.CreateSut().BlockUnwantedFilesAsync(AmuleTestData.Hash, []);

        result.Found.ShouldBeTrue();
        result.IsPrivate.ShouldBeFalse();
        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AllFilesBlocked);
        await _fixture.ClientWrapper.DidNotReceive().SetActionAsync(Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task BlockUnwantedFiles_BlockedNameWithDeleteIfAnyFileBlocked_RemovesTheDownload()
    {
        ArrangeDownloads(AmuleTestData.Download(name: "setup.exe"));
        SetMalwareBlockerContext(new ContentBlockerConfig { DeleteIfAnyFileBlocked = true });
        ArrangeNameIsBlocked(true);

        BlockFilesResult result = await _fixture.CreateSut().BlockUnwantedFilesAsync(AmuleTestData.Hash, []);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.AtLeastOneFileBlocked);
    }

    [Fact]
    public async Task BlockUnwantedFiles_CleanName_KeepsTheDownload()
    {
        ArrangeDownloads(AmuleTestData.Download());
        SetMalwareBlockerContext();
        ArrangeNameIsBlocked(false);

        BlockFilesResult result = await _fixture.CreateSut().BlockUnwantedFilesAsync(AmuleTestData.Hash, []);

        result.Found.ShouldBeTrue();
        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
    }

    #endregion
}
