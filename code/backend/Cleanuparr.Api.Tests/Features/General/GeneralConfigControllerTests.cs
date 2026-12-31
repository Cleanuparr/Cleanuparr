using Cleanuparr.Api.Features.Auth;
using Cleanuparr.Api.Features.General.Contracts.Requests;
using Cleanuparr.Api.Features.General.Contracts.Responses;
using Cleanuparr.Api.Features.General.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Auth;
using Cleanuparr.Infrastructure.Features.DryRun;
using Cleanuparr.Infrastructure.Features.ItemStriker;
using Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.State;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Features.General;

public class GeneralConfigControllerTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly EventsContext _eventsContext;
    private readonly IDynamicHttpClientFactory _dynamicHttpClientFactory;
    private readonly DryRunActivity _dryRunActivity;
    private readonly UsersContext _usersContext;
    private readonly CurrentPasswordService _currentPasswordService;
    private readonly GeneralConfigController _controller;

    public GeneralConfigControllerTests()
    {
        _dataContext = ConfigControllerTestDataFactory.CreateDataContext();
        _eventsContext = ConfigControllerTestDataFactory.CreateEventsContext();
        _dynamicHttpClientFactory = Substitute.For<IDynamicHttpClientFactory>();
        _dryRunActivity = new DryRunActivity();

        var logger = Substitute.For<ILogger<GeneralConfigController>>();
        _controller = new GeneralConfigController(logger, _dataContext, _dryRunActivity);
        _usersContext = new UsersContext(
            new DbContextOptionsBuilder<UsersContext>()
                .UseSqlite("DataSource=:memory:")
                .Options);
        ProblemDetailsFactory problemDetailsFactory = Substitute.For<ProblemDetailsFactory>();
        problemDetailsFactory
            .CreateProblemDetails(
                Arg.Any<HttpContext>(),
                Arg.Any<int?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                Arg.Any<string?>())
            .Returns(call => new ProblemDetails
            {
                Status = call.ArgAt<int?>(1),
                Title = call.ArgAt<string?>(2),
                Detail = call.ArgAt<string?>(4),
            });
        _currentPasswordService = new CurrentPasswordService(
            _usersContext,
            Substitute.For<IPasswordService>(),
            new LoginAttemptTracker(_usersContext, NullLogger<LoginAttemptTracker>.Instance, TimeProvider.System),
            problemDetailsFactory);

        // Mount a DefaultHttpContext with a ServiceProvider that resolves IDynamicHttpClientFactory
        var services = new ServiceCollection();
        services.AddSingleton(_dynamicHttpClientFactory);
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() },
        };

        Striker.RecurringHashes.Clear();
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        _eventsContext.Dispose();
        _usersContext.Dispose();
        Striker.RecurringHashes.Clear();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task GetGeneralConfig_ReturnsExistingConfig()
    {
        // Act
        var result = await _controller.GetGeneralConfig();

        // Assert
        var ok = result.ShouldBeOfType<OkObjectResult>();
        ok.Value.ShouldBeOfType<GeneralConfigResponse>();
    }

    [Fact]
    public async Task UpdateGeneralConfig_PersistsChangesAndUpdatesHttpClients()
    {
        // Arrange — keep Log defaults matching DB so loggingChanged=false (avoid LoggingConfigManager statics)
        var existing = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        var request = new UpdateGeneralConfigRequest
        {
            DisplaySupportBanner = false,
            DryRun = false,
            HttpMaxRetries = 5,
            HttpTimeout = 60,
            HttpSendUserAgent = true,
            StatusCheckEnabled = false,
            IgnoredDownloads = new List<string> { "ignored-item" },
            StrikeInactivityWindowHours = 48,
            Log = MatchingLogRequest(existing.Log),
            Auth = new UpdateAuthConfigRequest(),
        };

        // Act
        var result = await _controller.UpdateGeneralConfig(request, _currentPasswordService);

        // Assert
        result.ShouldBeOfType<OkObjectResult>();
        _dynamicHttpClientFactory.Received(1).UpdateAllClientsFromGeneralConfig(Arg.Any<GeneralConfig>());

        var saved = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        saved.DisplaySupportBanner.ShouldBeFalse();
        saved.HttpMaxRetries.ShouldBe((ushort)5);
        saved.HttpTimeout.ShouldBe((ushort)60);
        saved.HttpSendUserAgent.ShouldBeTrue();
        saved.StrikeInactivityWindowHours.ShouldBe((ushort)48);
        saved.IgnoredDownloads.ShouldContain("ignored-item");
    }

    [Fact]
    public async Task UpdateGeneralConfig_InvalidHttpTimeout_Throws()
    {
        // Arrange — HttpTimeout=0 fails validation
        var existing = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        var request = new UpdateGeneralConfigRequest
        {
            HttpTimeout = 0,
            StrikeInactivityWindowHours = 24,
            Log = MatchingLogRequest(existing.Log),
            Auth = new UpdateAuthConfigRequest(),
        };

        // Act / Assert
        await Should.ThrowAsync<Exception>(() => _controller.UpdateGeneralConfig(request, _currentPasswordService));
    }

    [Fact]
    public async Task UpdateGeneralConfig_InvalidStrikeWindow_Throws()
    {
        // Arrange — StrikeInactivityWindowHours > 168 fails validation
        var existing = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        var request = new UpdateGeneralConfigRequest
        {
            HttpTimeout = 60,
            StrikeInactivityWindowHours = 200,
            Log = MatchingLogRequest(existing.Log),
            Auth = new UpdateAuthConfigRequest(),
        };

        // Act / Assert
        await Should.ThrowAsync<Exception>(() => _controller.UpdateGeneralConfig(request, _currentPasswordService));
    }

    [Fact]
    public async Task UpdateGeneralConfig_ConnectivityCheckEnabledWithNoUrls_Throws()
    {
        // Arrange — connectivity check enabled but no URLs fails validation
        var existing = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        var request = new UpdateGeneralConfigRequest
        {
            HttpTimeout = 60,
            StrikeInactivityWindowHours = 24,
            ConnectivityCheckEnabled = true,
            ConnectivityCheckUrls = new List<string>(),
            Log = MatchingLogRequest(existing.Log),
            Auth = new UpdateAuthConfigRequest(),
        };

        // Act / Assert
        await Should.ThrowAsync<Exception>(() => _controller.UpdateGeneralConfig(request, _currentPasswordService));
    }

    [Fact]
    public async Task UpdateGeneralConfig_DryRunDisabled_RequestsAPurgeAfterSaving()
    {
        // Arrange
        var config = await _dataContext.GeneralConfigs.FirstAsync();
        config.DryRun = true;
        await _dataContext.SaveChangesAsync();

        var request = new UpdateGeneralConfigRequest
        {
            DryRun = false,
            HttpTimeout = 60,
            StrikeInactivityWindowHours = 24,
            Log = MatchingLogRequest(config.Log),
            Auth = new UpdateAuthConfigRequest(),
        };

        // Act
        await _controller.UpdateGeneralConfig(request, _currentPasswordService);

        // Assert
        (await _dryRunActivity.WaitForPurgeRequestAsync(CancellationToken.None)).ShouldBeTrue();

        var saved = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        saved.DryRun.ShouldBeFalse();
    }

    [Fact]
    public async Task UpdateGeneralConfig_DryRunStaysOnOrStaysOff_RequestsNoPurge()
    {
        // Arrange - dry run stays on
        var config = await _dataContext.GeneralConfigs.FirstAsync();
        config.DryRun = true;
        await _dataContext.SaveChangesAsync();

        var request = new UpdateGeneralConfigRequest
        {
            DryRun = true,
            HttpTimeout = 60,
            StrikeInactivityWindowHours = 24,
            Log = MatchingLogRequest(config.Log),
            Auth = new UpdateAuthConfigRequest(),
        };

        // Act
        await _controller.UpdateGeneralConfig(request, _currentPasswordService);

        // Assert
        Task<bool> waitTask = _dryRunActivity.WaitForPurgeRequestAsync(CancellationToken.None).AsTask();
        await Task.Yield();
        waitTask.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task UpdateGeneralConfig_AuthChangeWhileWaitingForLock_IsRefused()
    {
        GeneralConfig existing = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        UpdateGeneralConfigRequest request = new()
        {
            DryRun = existing.DryRun,
            HttpTimeout = 60,
            StrikeInactivityWindowHours = 24,
            Log = MatchingLogRequest(existing.Log),
            Auth = new UpdateAuthConfigRequest
            {
                DisableAuthForLocalAddresses = existing.Auth.DisableAuthForLocalAddresses,
                TrustForwardedHeaders = existing.Auth.TrustForwardedHeaders,
                TrustedNetworks = [.. existing.Auth.TrustedNetworks],
            },
        };

        await DataContext.Lock.WaitAsync();
        Task<IActionResult> pending;
        try
        {
            pending = _controller.UpdateGeneralConfig(request, _currentPasswordService);

            GeneralConfig changed = await _dataContext.GeneralConfigs.FirstAsync();
            changed.Auth.DisableAuthForLocalAddresses = true;
            await _dataContext.SaveChangesAsync();
        }
        finally
        {
            DataContext.Lock.Release();
        }

        IActionResult result = await pending;

        result.ShouldBeOfType<ObjectResult>().StatusCode.ShouldBe(StatusCodes.Status403Forbidden);
        GeneralConfig saved = await _dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        saved.Auth.DisableAuthForLocalAddresses.ShouldBeTrue();
    }

    [Fact]
    public async Task PurgeAllStrikes_ReturnsDeletedCounts()
    {
        // Act
        var result = await _controller.PurgeAllStrikes(_eventsContext);

        // Assert — initially empty, but the endpoint still succeeds with zero counts
        var ok = result.ShouldBeOfType<OkObjectResult>();
        ok.Value.ShouldNotBeNull();
    }

    [Fact]
    public async Task PurgeAllStrikes_DeletesStrikesAndDownloadItems()
    {
        JobRun jobRun = new() { Id = Guid.NewGuid(), Type = JobType.QueueCleaner };
        DownloadItem first = new() { DownloadId = "hash1", Title = "First" };
        DownloadItem second = new() { DownloadId = "hash2", Title = "Second" };
        DownloadItem third = new() { DownloadId = "hash3", Title = "Third" };
        _eventsContext.JobRuns.Add(jobRun);
        _eventsContext.DownloadItems.AddRange(first, second, third);
        _eventsContext.Strikes.AddRange(
            new Strike
            {
                DownloadItemId = first.Id,
                JobRunId = jobRun.Id,
                Type = StrikeType.Stalled,
            },
            new Strike
            {
                DownloadItemId = first.Id,
                JobRunId = jobRun.Id,
                Type = StrikeType.Stalled,
            },
            new Strike
            {
                DownloadItemId = second.Id,
                JobRunId = jobRun.Id,
                Type = StrikeType.FailedImport,
            },
            new Strike
            {
                DownloadItemId = second.Id,
                JobRunId = jobRun.Id,
                Type = StrikeType.FailedImport,
            });
        await _eventsContext.SaveChangesAsync();

        IActionResult result = await _controller.PurgeAllStrikes(_eventsContext);

        OkObjectResult ok = result.ShouldBeOfType<OkObjectResult>();
        ok.Value.ShouldNotBeNull();
        int deletedStrikes = (int)ok.Value.GetType().GetProperty("DeletedStrikes")!.GetValue(ok.Value)!;
        int deletedItems = (int)ok.Value.GetType().GetProperty("DeletedItems")!.GetValue(ok.Value)!;
        deletedStrikes.ShouldBe(4);
        deletedItems.ShouldBe(3);

        _eventsContext.ChangeTracker.Clear();
        (await _eventsContext.Strikes.CountAsync()).ShouldBe(0);
        (await _eventsContext.DownloadItems.CountAsync()).ShouldBe(0);
    }

    private static UpdateLoggingConfigRequest MatchingLogRequest(LoggingConfig existing) => new()
    {
        Level = existing.Level,
        RollingSizeMB = existing.RollingSizeMB,
        RetainedFileCount = existing.RetainedFileCount,
        TimeLimitHours = existing.TimeLimitHours,
        ArchiveEnabled = existing.ArchiveEnabled,
        ArchiveRetainedCount = existing.ArchiveRetainedCount,
        ArchiveTimeLimitHours = existing.ArchiveTimeLimitHours,
    };
}
