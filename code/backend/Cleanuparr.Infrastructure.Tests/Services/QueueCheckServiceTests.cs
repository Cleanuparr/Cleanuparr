using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Interceptors;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.QueueCleaner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Services;

public sealed class QueueCheckServiceTests
{
    public interface IPlainClient : IQueueCheckCapable
    {
    }

    public interface IRecoveringClient : IQueueCheckCapable, IErrorRecoveryCapable
    {
    }

    public interface IAltSpeedClient : IQueueCheckCapable, IAltSpeedLimitCapable
    {
    }

    public interface IMetadataClient : IQueueCheckCapable, IMetadataStallCapable, IErrorRecoveryCapable
    {
    }

    private const string Hash = "test-hash";

    private static readonly (bool ShouldRemove, DeleteReason Reason, bool DeleteFromClient, bool ChangeCategory) NoRemoval =
        (false, DeleteReason.None, false, false);

    private static readonly DownloadClientConfig ClientConfig = new()
    {
        Id = Guid.NewGuid(),
        Name = "Test qBittorrent",
        TypeName = DownloadClientTypeName.qBittorrent,
        Type = DownloadClientType.Torrent,
        Enabled = true,
        Host = new Uri("http://localhost:8080"),
    };

    private readonly IStriker _striker = Substitute.For<IStriker>();
    private readonly IQueueRuleEvaluator _ruleEvaluator = Substitute.For<IQueueRuleEvaluator>();
    private readonly IDryRunInterceptor _dryRunInterceptor = Substitute.For<IDryRunInterceptor>();
    private readonly QueueCheckService _sut;

    public QueueCheckServiceTests()
    {
        _dryRunInterceptor
            .InterceptAsync(Arg.Any<Func<Task>>(), Arg.Any<string?>())
            .Returns(call => call.Arg<Func<Task>>()());

        _ruleEvaluator
            .EvaluateSlowRulesAsync(Arg.Any<ITorrentItemWrapper>(), Arg.Any<Func<Task<bool>>?>())
            .Returns(NoRemoval);
        _ruleEvaluator
            .EvaluateStallRulesAsync(Arg.Any<ITorrentItemWrapper>())
            .Returns(NoRemoval);

        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid() });

        _sut = new QueueCheckService(
            Substitute.For<ILogger<QueueCheckService>>(),
            _striker,
            _ruleEvaluator,
            _dryRunInterceptor);
    }

    private static void SetQueueCleanerConfig(QueueCleanerConfig config) =>
        ContextProvider.Set(nameof(QueueCleanerConfig), config);

    private static void SetErrored(ErroredConfig errored) =>
        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid(), Errored = errored });

    private static ITorrentItemWrapper CreateTorrent(
        bool downloading = false,
        long speed = 0,
        bool stalled = false,
        bool errored = false,
        bool isPrivate = false)
    {
        ITorrentItemWrapper torrent = Substitute.For<ITorrentItemWrapper>();
        torrent.DownloadId.Returns(Hash);
        torrent.Name.Returns("Test Torrent");
        torrent.IsDownloading().Returns(downloading);
        torrent.DownloadSpeed.Returns(speed);
        torrent.IsStalled().Returns(stalled);
        torrent.IsErrored().Returns(errored);
        torrent.IsPrivate.Returns(isPrivate);
        return torrent;
    }

    private static TClient CreateClient<TClient>(DownloadCheckResult result, ITorrentItemWrapper torrent)
        where TClient : class, IQueueCheckCapable
    {
        TClient client = Substitute.For<TClient>();
        client.ClientConfig.Returns(ClientConfig);
        client
            .FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new EvaluateLookup(result, torrent));
        return client;
    }

    private static DownloadCheckResult FoundResult(bool isPrivate = false) =>
        new() { Found = true, IsPrivate = isPrivate };

    private Task<DownloadCheckResult> Check(IQueueCheckCapable client) =>
        _sut.CheckAsync(client, Hash, []);

    private void StubStrike(StrikeType type, ushort maxStrikes, bool limitReached) =>
        _striker
            .StrikeAndCheckLimit(Hash, Arg.Any<string>(), maxStrikes, type, Arg.Any<long?>())
            .Returns(limitReached);

    #region Lookup types

    [Fact]
    public async Task CheckAsync_DecidedLookup_ReturnsTheResultWithoutRunningRules()
    {
        DownloadCheckResult result = new()
        {
            Found = true,
            IsPrivate = true,
            ShouldRemove = true,
            DeleteReason = DeleteReason.AllFilesSkipped,
            DeleteFromClient = true,
        };
        IPlainClient client = Substitute.For<IPlainClient>();
        client
            .FindQueueItemAsync(Hash, Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(result));

        DownloadCheckResult actual = await Check(client);

        actual.ShouldBeSameAs(result);
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateSlowRulesAsync(default!, default);
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateStallRulesAsync(default!);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task CheckAsync_PassesTheDownloadIdAndIgnoredDownloadsToTheClient()
    {
        IPlainClient client = Substitute.For<IPlainClient>();
        client
            .FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(new DecidedLookup(new DownloadCheckResult()));
        string[] ignored = ["ignored-id"];

        await _sut.CheckAsync(client, Hash, ignored);

        await client.Received(1).FindQueueItemAsync(Hash, ignored);
    }

    [Fact]
    public async Task CheckAsync_EvaluateLookup_KeepsTheLookupFactsOnTheResult()
    {
        DownloadCheckResult result = FoundResult(isPrivate: true);
        ITorrentItemWrapper torrent = CreateTorrent();
        IPlainClient client = CreateClient<IPlainClient>(result, torrent);

        DownloadCheckResult actual = await Check(client);

        actual.ShouldBeSameAs(result);
        actual.Found.ShouldBeTrue();
        actual.IsPrivate.ShouldBeTrue();
        actual.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task CheckAsync_EvaluateLookup_StrikesWithTheDownloadClientInContext()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        IRecoveringClient client = Substitute.For<IRecoveringClient>();
        client.ClientConfig.Returns(ClientConfig);
        client
            .FindQueueItemAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<string>>())
            .Returns(async _ =>
            {
                await Task.Yield();
                return (QueueItemLookup)new EvaluateLookup(FoundResult(), CreateTorrent(errored: true));
            });
        object? strikeClientId = null;
        object? strikeClientName = null;
        _striker
            .StrikeAndCheckLimit(Hash, Arg.Any<string>(), (ushort)3, StrikeType.Errored, Arg.Any<long?>())
            .Returns(_ =>
            {
                strikeClientId = ContextProvider.Get(ContextProvider.Keys.DownloadClientId);
                strikeClientName = ContextProvider.Get(ContextProvider.Keys.DownloadClientName);
                return false;
            });

        await Check(client);

        strikeClientId.ShouldBe(ClientConfig.Id);
        strikeClientName.ShouldBe(ClientConfig.Name);
    }

    #endregion

    #region Slow rules

    [Fact]
    public async Task Slow_NotDownloading_SkipsTheSlowRules()
    {
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), CreateTorrent(downloading: false, speed: 1000));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateSlowRulesAsync(default!, default);
    }

    [Fact]
    public async Task Slow_ZeroSpeed_SkipsTheSlowRules()
    {
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), CreateTorrent(downloading: true, speed: 0));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateSlowRulesAsync(default!, default);
    }

    [Fact]
    public async Task Slow_MatchesRule_RemovesAndSkipsTheStallRules()
    {
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000, stalled: true);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);
        _ruleEvaluator
            .EvaluateSlowRulesAsync(torrent, Arg.Any<Func<Task<bool>>?>())
            .Returns((true, DeleteReason.SlowSpeed, true, false));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.SlowSpeed);
        result.DeleteFromClient.ShouldBeTrue();
        result.ChangeCategory.ShouldBeFalse();
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateStallRulesAsync(default!);
    }

    [Fact]
    public async Task Slow_RuleWithChangeCategory_PropagatesChangeCategoryFlag()
    {
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);
        _ruleEvaluator
            .EvaluateSlowRulesAsync(torrent, Arg.Any<Func<Task<bool>>?>())
            .Returns((true, DeleteReason.SlowSpeed, false, true));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.SlowSpeed);
        result.DeleteFromClient.ShouldBeFalse();
        result.ChangeCategory.ShouldBeTrue();
    }

    [Fact]
    public async Task Slow_ClientWithAltSpeedLimit_PassesItsProbeToTheEvaluator()
    {
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000);
        IAltSpeedClient client = CreateClient<IAltSpeedClient>(FoundResult(), torrent);
        client.IsAltSpeedLimitActiveAsync().Returns(true);
        Func<Task<bool>>? capturedProbe = null;
        _ruleEvaluator
            .EvaluateSlowRulesAsync(torrent, Arg.Do<Func<Task<bool>>?>(probe => capturedProbe = probe))
            .Returns(NoRemoval);

        await Check(client);

        capturedProbe.ShouldNotBeNull();
        (await capturedProbe()).ShouldBeTrue();
    }

    [Fact]
    public async Task Slow_ClientWithoutAltSpeedLimit_PassesNoProbe()
    {
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);

        await Check(client);

        await _ruleEvaluator.Received(1).EvaluateSlowRulesAsync(torrent, null);
    }

    #endregion

    #region Stall rules

    [Fact]
    public async Task Stall_NotStalled_SkipsTheStallRules()
    {
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), CreateTorrent(stalled: false));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateStallRulesAsync(default!);
    }

    [Fact]
    public async Task Stall_MatchesRule_Removes()
    {
        ITorrentItemWrapper torrent = CreateTorrent(stalled: true);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);
        _ruleEvaluator.EvaluateStallRulesAsync(torrent).Returns((true, DeleteReason.Stalled, true, false));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.Stalled);
        result.DeleteFromClient.ShouldBeTrue();
        result.ChangeCategory.ShouldBeFalse();
    }

    [Fact]
    public async Task Stall_RuleWithChangeCategory_PropagatesChangeCategoryFlag()
    {
        ITorrentItemWrapper torrent = CreateTorrent(stalled: true);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);
        _ruleEvaluator.EvaluateStallRulesAsync(torrent).Returns((true, DeleteReason.Stalled, false, true));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteFromClient.ShouldBeFalse();
        result.ChangeCategory.ShouldBeTrue();
    }

    [Fact]
    public async Task SlowAndStall_SlowPassesButStallFails_Removes()
    {
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000, stalled: true);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);
        _ruleEvaluator.EvaluateStallRulesAsync(torrent).Returns((true, DeleteReason.Stalled, true, false));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.Stalled);
        await _ruleEvaluator.Received(1).EvaluateSlowRulesAsync(torrent, Arg.Any<Func<Task<bool>>?>());
    }

    [Fact]
    public async Task SlowAndStall_BothPass_DoesNotRemove()
    {
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000, stalled: true);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        result.DeleteReason.ShouldBe(DeleteReason.None);
        await _ruleEvaluator.Received(1).EvaluateSlowRulesAsync(torrent, Arg.Any<Func<Task<bool>>?>());
        await _ruleEvaluator.Received(1).EvaluateStallRulesAsync(torrent);
    }

    #endregion

    #region Errored

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Errored_BelowMaxStrikes_ResumesWithoutRemoving(bool isPrivate)
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(errored: true, isPrivate: isPrivate, stalled: true);
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(isPrivate), torrent);
        StubStrike(StrikeType.Errored, 3, limitReached: false);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _striker.Received(1).StrikeAndCheckLimit(Hash, Arg.Any<string>(), (ushort)3, StrikeType.Errored, Arg.Any<long?>());
        await client.Received(1).ResumeDownload(torrent);
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateStallRulesAsync(default!);
    }

    [Fact]
    public async Task Errored_Resume_IsLoggedAsResumeByTheDryRunInterceptor()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), CreateTorrent(errored: true));
        StubStrike(StrikeType.Errored, 3, limitReached: false);

        await Check(client);

        await _dryRunInterceptor.Received(1).InterceptAsync(Arg.Any<Func<Task>>(), "resume");
    }

    [Fact]
    public async Task Errored_ExceedsMaxStrikes_RemovesWithoutResuming()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), CreateTorrent(errored: true));
        StubStrike(StrikeType.Errored, 3, limitReached: true);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.Errored);
        result.DeleteFromClient.ShouldBeFalse();
        result.ChangeCategory.ShouldBeFalse();
        await client.DidNotReceiveWithAnyArgs().ResumeDownload(default!);
    }

    [Fact]
    public async Task Errored_WithDeletePrivate_DeletesFromClient()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3, DeletePrivate = true });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(isPrivate: true), CreateTorrent(errored: true, isPrivate: true));
        StubStrike(StrikeType.Errored, 3, limitReached: true);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteFromClient.ShouldBeTrue();
    }

    [Fact]
    public async Task Errored_WithChangeCategory_ChangesCategoryInsteadOfDeleting()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3, ChangeCategory = true, DeletePrivate = true });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), CreateTorrent(errored: true));
        StubStrike(StrikeType.Errored, 3, limitReached: true);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.ChangeCategory.ShouldBeTrue();
        result.DeleteFromClient.ShouldBeFalse();
    }

    [Fact]
    public async Task Errored_WithIgnorePrivate_SkipsPrivateDownload()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3, IgnorePrivate = true });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(isPrivate: true), CreateTorrent(errored: true, isPrivate: true));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
        await client.DidNotReceiveWithAnyArgs().ResumeDownload(default!);
    }

    [Fact]
    public async Task Errored_WithIgnorePrivate_StillChecksPublicDownload()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3, IgnorePrivate = true });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), CreateTorrent(errored: true));
        StubStrike(StrikeType.Errored, 3, limitReached: false);

        await Check(client);

        await _striker.Received(1).StrikeAndCheckLimit(Hash, Arg.Any<string>(), (ushort)3, StrikeType.Errored, Arg.Any<long?>());
    }

    [Fact]
    public async Task Errored_WithStrikesDisabled_DoesNothing()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 0 });
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), CreateTorrent(errored: true));

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
        await client.DidNotReceiveWithAnyArgs().ResumeDownload(default!);
    }

    [Fact]
    public async Task Errored_ResumeFailure_DoesNotFailTheCheck()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(errored: true);
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), torrent);
        client.ResumeDownload(torrent).ThrowsAsync(new InvalidOperationException("client refused"));
        StubStrike(StrikeType.Errored, 3, limitReached: false);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
    }

    [Fact]
    public async Task NotErrored_ResetsErroredStrikesAndRunsTheStallRules()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(errored: false, stalled: true);
        IRecoveringClient client = CreateClient<IRecoveringClient>(FoundResult(), torrent);

        await Check(client);

        await _striker.Received(1).ResetStrikeAsync(Hash, Arg.Any<string>(), StrikeType.Errored);
        await _ruleEvaluator.Received(1).EvaluateStallRulesAsync(torrent);
    }

    [Fact]
    public async Task Errored_ClientWithoutErrorRecovery_SkipsTheErroredCheck()
    {
        SetErrored(new ErroredConfig { MaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(errored: true, stalled: true);
        IPlainClient client = CreateClient<IPlainClient>(FoundResult(), torrent);

        await Check(client);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _striker.DidNotReceiveWithAnyArgs().ResetStrikeAsync(default!, default!, default);
        await _ruleEvaluator.Received(1).EvaluateStallRulesAsync(torrent);
    }

    #endregion

    #region Metadata stall

    private static IMetadataClient CreateMetadataClient(ITorrentItemWrapper torrent, bool fetchingMetadata)
    {
        IMetadataClient client = CreateClient<IMetadataClient>(FoundResult(), torrent);
        client.IsMetadataDownloading(torrent).Returns(fetchingMetadata);
        return client;
    }

    [Fact]
    public async Task Metadata_WithStrikesEnabled_IncreasesStrikes()
    {
        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid(), DownloadingMetadataMaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(stalled: true);
        IMetadataClient client = CreateMetadataClient(torrent, fetchingMetadata: true);
        StubStrike(StrikeType.DownloadingMetadata, 3, limitReached: false);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _striker.Received(1).StrikeAndCheckLimit(Hash, Arg.Any<string>(), (ushort)3, StrikeType.DownloadingMetadata, Arg.Any<long?>());
        await _ruleEvaluator.DidNotReceiveWithAnyArgs().EvaluateStallRulesAsync(default!);
    }

    [Fact]
    public async Task Metadata_ExceedsMaxStrikes_RemovesFromQueue()
    {
        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid(), DownloadingMetadataMaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent();
        IMetadataClient client = CreateMetadataClient(torrent, fetchingMetadata: true);
        StubStrike(StrikeType.DownloadingMetadata, 3, limitReached: true);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeTrue();
        result.DeleteReason.ShouldBe(DeleteReason.DownloadingMetadata);
        result.DeleteFromClient.ShouldBeTrue();
        result.ChangeCategory.ShouldBeFalse();
    }

    [Fact]
    public async Task Metadata_WithStrikesDisabled_DoesNotRemove()
    {
        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid(), DownloadingMetadataMaxStrikes = 0 });
        ITorrentItemWrapper torrent = CreateTorrent();
        IMetadataClient client = CreateMetadataClient(torrent, fetchingMetadata: true);

        DownloadCheckResult result = await Check(client);

        result.ShouldRemove.ShouldBeFalse();
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    [Fact]
    public async Task Metadata_NotFetchingMetadata_FallsThroughToTheStallRules()
    {
        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid(), DownloadingMetadataMaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(stalled: true);
        IMetadataClient client = CreateMetadataClient(torrent, fetchingMetadata: false);

        await Check(client);

        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
        await _ruleEvaluator.Received(1).EvaluateStallRulesAsync(torrent);
    }

    [Fact]
    public async Task Metadata_SlowRuleMatches_RemovesBeforeTheMetadataStall()
    {
        SetQueueCleanerConfig(new QueueCleanerConfig { Id = Guid.NewGuid(), DownloadingMetadataMaxStrikes = 3 });
        ITorrentItemWrapper torrent = CreateTorrent(downloading: true, speed: 1000);
        IMetadataClient client = CreateMetadataClient(torrent, fetchingMetadata: true);
        _ruleEvaluator
            .EvaluateSlowRulesAsync(torrent, Arg.Any<Func<Task<bool>>?>())
            .Returns((true, DeleteReason.SlowSpeed, true, false));

        DownloadCheckResult result = await Check(client);

        result.DeleteReason.ShouldBe(DeleteReason.SlowSpeed);
        await _striker.DidNotReceiveWithAnyArgs().StrikeAndCheckLimit(default!, default!, default, default);
    }

    #endregion
}
