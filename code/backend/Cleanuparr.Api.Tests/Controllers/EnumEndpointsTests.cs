using Cleanuparr.Api.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Infrastructure.Stats;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Providers;
using Microsoft.AspNetCore.Mvc;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Controllers;

public sealed class EnumEndpointsTests : IDisposable
{
    private readonly EventsContext _context;
    private readonly EventsController _eventsController;
    private readonly ManualEventsController _manualEventsController;
    private readonly StrikesController _strikesController;

    public EnumEndpointsTests()
    {
        _context = ConfigControllerTestDataFactory.CreateEventsContext();
        _eventsController = new EventsController(_context, new SqliteDatabaseProvider(), TimeProvider.System);
        _manualEventsController = new ManualEventsController(_context, TimeProvider.System);
        _strikesController = new StrikesController(_context);
    }

    public void Dispose()
    {
        _context.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task GetEventTypes_ReturnsEveryEventTypeName()
    {
        ActionResult<List<string>> result = await _eventsController.GetEventTypes();

        result.Result.ShouldBeOfType<OkObjectResult>().Value.ShouldBe(new List<string>
        {
            "FailedImportStrike",
            "StalledStrike",
            "DownloadingMetadataStrike",
            "SlowSpeedStrike",
            "SlowTimeStrike",
            "DeadTorrentStrike",
            "QueueItemDeleted",
            "DownloadCleaned",
            "CategoryChanged",
            "DownloadMarkedForDeletion",
            "SearchTriggered",
            "StrikeReset",
            "ForceImported",
            "DownloadStopped",
            "ErroredStrike",
            "SeekerCycleCompleted",
            "OrphanedFileMoved",
            "OrphanedFilePurged",
            "ArrUnreachable",
            "ArrRecovered",
            "DownloadClientUnreachable",
            "DownloadClientRecovered",
        });
    }

    [Fact]
    public async Task GetEventSeverities_ReturnsEverySeverityName()
    {
        ActionResult<List<string>> result = await _eventsController.GetSeverities();

        result.Result.ShouldBeOfType<OkObjectResult>().Value.ShouldBe(new List<string>
        {
            "Test",
            "Information",
            "Warning",
            "Important",
            "Error",
        });
    }

    [Fact]
    public async Task GetManualEventSeverities_ReturnsEverySeverityName()
    {
        ActionResult<List<string>> result = await _manualEventsController.GetSeverities();

        result.Result.ShouldBeOfType<OkObjectResult>().Value.ShouldBe(new List<string>
        {
            "Test",
            "Information",
            "Warning",
            "Important",
            "Error",
        });
    }

    [Fact]
    public void GetStrikeTypes_ReturnsEveryStrikeTypeName()
    {
        ActionResult<List<string>> result = _strikesController.GetStrikeTypes();

        result.Result.ShouldBeOfType<OkObjectResult>().Value.ShouldBe(new List<string>
        {
            "Stalled",
            "DownloadingMetadata",
            "FailedImport",
            "SlowSpeed",
            "SlowTime",
            "DeadTorrent",
            "Errored",
        });
    }
}
