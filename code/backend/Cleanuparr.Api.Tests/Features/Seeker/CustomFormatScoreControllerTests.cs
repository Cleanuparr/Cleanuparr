using System.Text.Json;
using Cleanuparr.Api.Features.Seeker.Contracts.Responses;
using Cleanuparr.Api.Features.Seeker.Controllers;
using Cleanuparr.Api.Tests.Features.Seeker.TestHelpers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.Arr;
using Cleanuparr.Persistence.Models.State;
using Cleanuparr.Persistence.Providers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.Seeker;

public class CustomFormatScoreControllerTests : IDisposable
{
    private readonly DataContext _dataContext;
    private readonly EventsContext _eventsContext;
    private readonly CustomFormatScoreController _controller;

    public CustomFormatScoreControllerTests()
    {
        _dataContext = SeekerTestDataFactory.CreateDataContext();
        _eventsContext = SeekerTestDataFactory.CreateEventsContext();
        _controller = new CustomFormatScoreController(_dataContext, _eventsContext, new SqliteDatabaseProvider(), TimeProvider.System);
    }

    public void Dispose()
    {
        _dataContext.Dispose();
        _eventsContext.Dispose();
        GC.SuppressFinalize(this);
    }

    private static JsonElement GetResponseBody(IActionResult result)
    {
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var json = JsonSerializer.Serialize(okResult.Value);
        return JsonDocument.Parse(json).RootElement;
    }

    #region GetCustomFormatScores Tests

    [Fact]
    public async Task GetCustomFormatScores_WithPageBelowMinimum_ClampsToOne()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie A", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "Movie B", currentScore: 200, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(page: -5, pageSize: 50);
        var body = GetResponseBody(result);

        body.GetProperty("Page").GetInt32().ShouldBe(1);
        body.GetProperty("Items").GetArrayLength().ShouldBe(2);
    }

    // The sentinel is not a database value.
    [Fact]
    public async Task GetCustomFormatScores_WithTheUnknownItemType_IgnoresTheFilter()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie A", currentScore: 100, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(itemType: InstanceType.Unknown);
        var body = GetResponseBody(result);

        body.GetProperty("Items").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithPageSizeAboveMaximum_ClampsToFiveHundred()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie A", currentScore: 100, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(page: 1, pageSize: 999);
        var body = GetResponseBody(result);

        body.GetProperty("PageSize").GetInt32().ShouldBe(500);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithHideMetTrue_ExcludesItemsAtOrAboveCutoff()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Below Cutoff", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "At Cutoff", currentScore: 500, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 3, "Above Cutoff", currentScore: 600, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(cutoffFilter: CutoffFilter.Below);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("Below Cutoff");
    }

    [Fact]
    public async Task GetCustomFormatScores_WithHideUnmonitoredTrue_ExcludesUnmonitoredItems()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Monitored Movie", currentScore: 100, cutoffScore: 500, isMonitored: true);
        AddScoreEntry(radarr.Id, 2, "Unmonitored Movie", currentScore: 200, cutoffScore: 500, isMonitored: false);
        AddScoreEntry(radarr.Id, 3, "Another Monitored", currentScore: 300, cutoffScore: 500, isMonitored: true);

        var result = await _controller.GetCustomFormatScores(monitoredFilter: MonitoredFilter.Monitored);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(2);
        var items = body.GetProperty("Items");
        items.GetArrayLength().ShouldBe(2);
        items[0].GetProperty("Title").GetString().ShouldBe("Another Monitored");
        items[1].GetProperty("Title").GetString().ShouldBe("Monitored Movie");
    }

    [Fact]
    public async Task GetCustomFormatScores_WithSearchFilter_ReturnsMatchingTitlesOnly()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "The Matrix", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "Inception", currentScore: 200, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 3, "The Matrix Reloaded", currentScore: 300, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(search: "matrix");
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithSortByDate_OrdersByLastSyncedDescending()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Older", currentScore: 100, cutoffScore: 500,
            lastSynced: DateTime.UtcNow.AddHours(-2));
        AddScoreEntry(radarr.Id, 2, "Newer", currentScore: 200, cutoffScore: 500,
            lastSynced: DateTime.UtcNow.AddHours(-1));

        var result = await _controller.GetCustomFormatScores(sortBy: CfScoresSortBy.LastSyncedAt);
        var body = GetResponseBody(result);

        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("Newer");
        body.GetProperty("Items")[1].GetProperty("Title").GetString().ShouldBe("Older");
    }

    [Fact]
    public async Task GetCustomFormatScores_WithInstanceIdFilter_ReturnsOnlyThatInstance()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        var sonarr = SeekerTestDataFactory.AddSonarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(sonarr.Id, 2, "Series", currentScore: 200, cutoffScore: 500,
            itemType: InstanceType.Sonarr);

        var result = await _controller.GetCustomFormatScores(instanceId: radarr.Id);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("Movie");
    }

    [Fact]
    public async Task GetCustomFormatScores_ReturnsCorrectTotalPagesCalculation()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        for (int i = 1; i <= 7; i++)
        {
            AddScoreEntry(radarr.Id, i, $"Movie {i}", currentScore: 100, cutoffScore: 500);
        }

        var result = await _controller.GetCustomFormatScores(page: 1, pageSize: 3);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(7);
        body.GetProperty("TotalPages").GetInt32().ShouldBe(3); // ceil(7/3) = 3
        body.GetProperty("Items").GetArrayLength().ShouldBe(3);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithCutoffFilterMet_ExcludesBelowCutoff()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Below", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "At", currentScore: 500, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 3, "Above", currentScore: 600, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(cutoffFilter: CutoffFilter.Met);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithCutoffFilterAll_IncludesEverything()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Below", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "Above", currentScore: 600, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(cutoffFilter: CutoffFilter.All);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithMonitoredFilterUnmonitored_ReturnsOnlyUnmonitored()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "A", currentScore: 100, cutoffScore: 500, isMonitored: true);
        AddScoreEntry(radarr.Id, 2, "B", currentScore: 100, cutoffScore: 500, isMonitored: false);

        var result = await _controller.GetCustomFormatScores(monitoredFilter: MonitoredFilter.Unmonitored);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("B");
    }

    [Fact]
    public async Task GetCustomFormatScores_WithQualityProfileFilter_ReturnsOnlyMatchingProfile()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "HD Movie", currentScore: 100, cutoffScore: 500, qualityProfileName: "HD");
        AddScoreEntry(radarr.Id, 2, "UHD Movie", currentScore: 200, cutoffScore: 500, qualityProfileName: "UHD");

        var result = await _controller.GetCustomFormatScores(qualityProfile: "UHD");
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("UHD Movie");
    }

    [Fact]
    public async Task GetCustomFormatScores_WithExplicitSortDirectionAsc_OverridesDefault()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "A", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "B", currentScore: 300, cutoffScore: 500);

        // CurrentScore default is descending; overriding with Asc should flip it.
        var result = await _controller.GetCustomFormatScores(
            sortBy: CfScoresSortBy.CurrentScore,
            sortDirection: Cleanuparr.Domain.Enums.SortDirection.Asc);
        var body = GetResponseBody(result);

        var items = body.GetProperty("Items");
        items[0].GetProperty("CurrentScore").GetInt32().ShouldBe(100);
        items[1].GetProperty("CurrentScore").GetInt32().ShouldBe(300);
    }

    [Fact]
    public async Task GetCustomFormatScores_WithSortByTitleDescending_OrdersReverseAlphabetically()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Apple", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "Banana", currentScore: 200, cutoffScore: 500);

        var result = await _controller.GetCustomFormatScores(
            sortBy: CfScoresSortBy.Title,
            sortDirection: Cleanuparr.Domain.Enums.SortDirection.Desc);
        var body = GetResponseBody(result);

        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("Banana");
    }

    #endregion

    #region GetRecentUpgrades Tests

    [Fact]
    public async Task GetRecentUpgrades_WithNoHistory_ReturnsEmptyList()
    {
        var result = await _controller.GetRecentUpgrades();
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(0);
        body.GetProperty("Items").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithSingleEntryPerItem_ReturnsNoUpgrades()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetRecentUpgrades();
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithScoreIncrease_DetectsUpgrade()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-2));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 250, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetRecentUpgrades();
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        var upgrade = body.GetProperty("Items")[0];
        upgrade.GetProperty("PreviousScore").GetInt32().ShouldBe(100);
        upgrade.GetProperty("NewScore").GetInt32().ShouldBe(250);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithScoreDecrease_DoesNotCountAsUpgrade()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 300, recordedAt: DateTime.UtcNow.AddDays(-2));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 150, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetRecentUpgrades();
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithMultipleUpgradesInSameGroup_CountsEach()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        // 100 -> 200 -> 300 = two upgrades for the same item
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 200, recordedAt: DateTime.UtcNow.AddDays(-2));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 300, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetRecentUpgrades();
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithDaysFilter_ExcludesOlderHistory()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        // Old upgrade (outside 7-day window)
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-20));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 250, recordedAt: DateTime.UtcNow.AddDays(-15));
        // Recent upgrade (inside 7-day window)
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 300, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetRecentUpgrades(days: 7);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithUpgradeCrossingWindowBoundary_IsDetected()
    {
        // CR2: pre-window baseline must still participate so the first in-window
        // row can be recognised as an upgrade.
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-10));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 200, recordedAt: DateTime.UtcNow.AddDays(-3));

        var result = await _controller.GetRecentUpgrades(days: 7);
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        var upgrade = body.GetProperty("Items")[0];
        upgrade.GetProperty("PreviousScore").GetInt32().ShouldBe(100);
        upgrade.GetProperty("NewScore").GetInt32().ShouldBe(200);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithSortByScoreDeltaDescending_OrdersByLargestDelta()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        // Item 1: +50
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 150, recordedAt: DateTime.UtcNow.AddDays(-2));
        // Item 2: +400
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 500, recordedAt: DateTime.UtcNow.AddDays(-2));

        var result = await _controller.GetRecentUpgrades(sortBy: CfUpgradesSortBy.ScoreDelta);
        var body = GetResponseBody(result);

        var items = body.GetProperty("Items");
        items[0].GetProperty("NewScore").GetInt32().ShouldBe(500);
        items[1].GetProperty("NewScore").GetInt32().ShouldBe(150);
    }

    [Fact]
    public async Task GetRecentUpgrades_WithSortByTitleAscending_OrdersAlphabetically()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 200, recordedAt: DateTime.UtcNow.AddDays(-2));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 200, recordedAt: DateTime.UtcNow.AddDays(-2));

        var result = await _controller.GetRecentUpgrades(sortBy: CfUpgradesSortBy.Title);
        var body = GetResponseBody(result);

        var items = body.GetProperty("Items");
        items[0].GetProperty("Title").GetString().ShouldBe("Item 1");
        items[1].GetProperty("Title").GetString().ShouldBe("Item 2");
    }

    [Fact]
    public async Task GetRecentUpgrades_WithSearchFilter_ReturnsMatchingTitlesOnly()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        // AddHistoryEntry titles as "Item {externalItemId}".
        AddHistoryEntry(radarr.Id, externalItemId: 42, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 42, score: 200, recordedAt: DateTime.UtcNow.AddDays(-2));
        AddHistoryEntry(radarr.Id, externalItemId: 99, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 99, score: 200, recordedAt: DateTime.UtcNow.AddDays(-2));

        var result = await _controller.GetRecentUpgrades(search: "42");
        var body = GetResponseBody(result);

        body.GetProperty("TotalCount").GetInt32().ShouldBe(1);
        body.GetProperty("Items")[0].GetProperty("Title").GetString().ShouldBe("Item 42");
    }

    [Fact]
    public async Task GetRecentUpgrades_ReturnsSortedByMostRecentFirst()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        // Item 1: upgrade happened 5 days ago
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-6));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 200, recordedAt: DateTime.UtcNow.AddDays(-5));
        // Item 2: upgrade happened 1 day ago
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 100, recordedAt: DateTime.UtcNow.AddDays(-2));
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 300, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetRecentUpgrades();
        var body = GetResponseBody(result);

        var items = body.GetProperty("Items");
        items.GetArrayLength().ShouldBe(2);
        // Most recent upgrade (item 2) should be first
        items[0].GetProperty("NewScore").GetInt32().ShouldBe(300);
        items[1].GetProperty("NewScore").GetInt32().ShouldBe(200);
    }

    #endregion

    #region GetStats Tests

    [Fact]
    public async Task GetStats_WithNoEntries_ReturnsZeroes()
    {
        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.TotalTracked.ShouldBe(0);
        stats.BelowCutoff.ShouldBe(0);
        stats.AtOrAboveCutoff.ShouldBe(0);
        stats.RecentUpgrades.ShouldBe(0);
    }

    [Fact]
    public async Task GetStats_CorrectlyCategorizesBelowAndAboveCutoff()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Below", currentScore: 100, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 2, "At", currentScore: 500, cutoffScore: 500);
        AddScoreEntry(radarr.Id, 3, "Above", currentScore: 600, cutoffScore: 500);

        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.TotalTracked.ShouldBe(3);
        stats.BelowCutoff.ShouldBe(1);
        stats.AtOrAboveCutoff.ShouldBe(2);
    }

    [Fact]
    public async Task GetStats_CountsRecentUpgradesFromLast7Days()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie", currentScore: 300, cutoffScore: 500);

        // Upgrade within 7 days
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 300, recordedAt: DateTime.UtcNow.AddDays(-1));

        // Upgrade outside 7 days (should not be counted)
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 50, recordedAt: DateTime.UtcNow.AddDays(-20));
        AddHistoryEntry(radarr.Id, externalItemId: 2, score: 200, recordedAt: DateTime.UtcNow.AddDays(-15));

        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.RecentUpgrades.ShouldBe(1);
    }

    [Fact]
    public async Task GetStats_WithSeveralInstances_AggregatesEntriesAndUpgradesPerInstance()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        var sonarr = SeekerTestDataFactory.AddSonarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Radarr Below", currentScore: 100, cutoffScore: 500, isMonitored: true);
        AddScoreEntry(radarr.Id, 2, "Radarr Above", currentScore: 600, cutoffScore: 500, isMonitored: false);
        AddScoreEntry(sonarr.Id, 3, "Sonarr Item", currentScore: 500, cutoffScore: 500, itemType: InstanceType.Sonarr, isMonitored: true);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 300, recordedAt: DateTime.UtcNow.AddDays(-1));
        AddHistoryEntry(sonarr.Id, externalItemId: 3, score: 100, recordedAt: DateTime.UtcNow.AddDays(-4), itemType: InstanceType.Sonarr);
        AddHistoryEntry(sonarr.Id, externalItemId: 3, score: 200, recordedAt: DateTime.UtcNow.AddDays(-2), itemType: InstanceType.Sonarr);
        AddHistoryEntry(sonarr.Id, externalItemId: 3, score: 400, recordedAt: DateTime.UtcNow.AddDays(-1), itemType: InstanceType.Sonarr);

        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.TotalTracked.ShouldBe(3);
        stats.BelowCutoff.ShouldBe(1);
        stats.AtOrAboveCutoff.ShouldBe(2);
        stats.Monitored.ShouldBe(2);
        stats.Unmonitored.ShouldBe(1);
        stats.RecentUpgrades.ShouldBe(3);
        stats.PerInstanceStats.Count.ShouldBe(2);

        InstanceCfScoreStat radarrStats = stats.PerInstanceStats[0];
        radarrStats.InstanceId.ShouldBe(radarr.Id);
        radarrStats.InstanceName.ShouldBe("Test Radarr");
        radarrStats.InstanceType.ShouldBe("Radarr");
        radarrStats.TotalTracked.ShouldBe(2);
        radarrStats.BelowCutoff.ShouldBe(1);
        radarrStats.AtOrAboveCutoff.ShouldBe(1);
        radarrStats.Monitored.ShouldBe(1);
        radarrStats.Unmonitored.ShouldBe(1);
        radarrStats.RecentUpgrades.ShouldBe(1);

        InstanceCfScoreStat sonarrStats = stats.PerInstanceStats[1];
        sonarrStats.InstanceId.ShouldBe(sonarr.Id);
        sonarrStats.InstanceName.ShouldBe("Test Sonarr");
        sonarrStats.InstanceType.ShouldBe("Sonarr");
        sonarrStats.TotalTracked.ShouldBe(1);
        sonarrStats.BelowCutoff.ShouldBe(0);
        sonarrStats.AtOrAboveCutoff.ShouldBe(1);
        sonarrStats.Monitored.ShouldBe(1);
        sonarrStats.Unmonitored.ShouldBe(0);
        sonarrStats.RecentUpgrades.ShouldBe(2);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_234_567)]
    public async Task GetStats_WithHistoryAtWindowBoundary_IncludesUpgrade(long extraTicks)
    {
        DateTimeOffset now = new DateTimeOffset(2026, 1, 10, 12, 0, 0, TimeSpan.Zero).AddTicks(extraTicks);
        FakeTimeProvider timeProvider = new(now);
        CustomFormatScoreController controller = new(_dataContext, _eventsContext, new SqliteDatabaseProvider(), timeProvider);
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie", currentScore: 200, cutoffScore: 500);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: now.AddDays(-7).UtcDateTime);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 200, recordedAt: now.AddDays(-1).UtcDateTime);

        var result = await controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.RecentUpgrades.ShouldBe(1);
    }

    [Fact]
    public async Task GetStats_WithUpgradeWhosePreviousRowIsOlderThanSevenDays_DoesNotCountIt()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie", currentScore: 300, cutoffScore: 500);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-10));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 300, recordedAt: DateTime.UtcNow.AddDays(-2));

        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.RecentUpgrades.ShouldBe(0);
        stats.PerInstanceStats[0].RecentUpgrades.ShouldBe(0);
    }

    [Fact]
    public async Task GetStats_WithScoreDrop_DoesNotCountUpgrade()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie", currentScore: 150, cutoffScore: 500);
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 300, recordedAt: DateTime.UtcNow.AddDays(-3));
        AddHistoryEntry(radarr.Id, externalItemId: 1, score: 150, recordedAt: DateTime.UtcNow.AddDays(-1));

        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.RecentUpgrades.ShouldBe(0);
        stats.PerInstanceStats[0].RecentUpgrades.ShouldBe(0);
    }

    [Fact]
    public async Task GetStats_WithHistoryForInstanceWithoutEntries_CountsUpgradeInTotalOnly()
    {
        var radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        var sonarr = SeekerTestDataFactory.AddSonarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie", currentScore: 100, cutoffScore: 500);
        AddHistoryEntry(sonarr.Id, externalItemId: 1, score: 100, recordedAt: DateTime.UtcNow.AddDays(-3), itemType: InstanceType.Sonarr);
        AddHistoryEntry(sonarr.Id, externalItemId: 1, score: 200, recordedAt: DateTime.UtcNow.AddDays(-1), itemType: InstanceType.Sonarr);

        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.TotalTracked.ShouldBe(1);
        stats.RecentUpgrades.ShouldBe(1);
        stats.PerInstanceStats.Count.ShouldBe(1);
        stats.PerInstanceStats[0].InstanceId.ShouldBe(radarr.Id);
        stats.PerInstanceStats[0].RecentUpgrades.ShouldBe(0);
    }

    [Fact]
    public async Task GetStats_WithEmptyTables_ReturnsEmptyPerInstanceStats()
    {
        var result = await _controller.GetStats();
        var okResult = result.ShouldBeOfType<OkObjectResult>();
        var stats = okResult.Value.ShouldBeOfType<CustomFormatScoreStatsResponse>();

        stats.TotalTracked.ShouldBe(0);
        stats.BelowCutoff.ShouldBe(0);
        stats.AtOrAboveCutoff.ShouldBe(0);
        stats.Monitored.ShouldBe(0);
        stats.Unmonitored.ShouldBe(0);
        stats.RecentUpgrades.ShouldBe(0);
        stats.PerInstanceStats.ShouldBeEmpty();
    }

    #endregion

    #region GetInstances Tests

    [Fact]
    public async Task GetInstances_ReturnsTrackedInstancesWithTheirProfiles()
    {
        ArrInstance radarr = SeekerTestDataFactory.AddRadarrInstance(_dataContext);
        ArrInstance sonarr = SeekerTestDataFactory.AddSonarrInstance(_dataContext);
        AddScoreEntry(radarr.Id, 1, "Movie A", currentScore: 100, cutoffScore: 500, qualityProfileName: "HD");
        AddScoreEntry(radarr.Id, 2, "Movie B", currentScore: 100, cutoffScore: 500, qualityProfileName: "UHD");
        AddScoreEntry(radarr.Id, 3, "Movie C", currentScore: 100, cutoffScore: 500, qualityProfileName: "HD");
        AddScoreEntry(sonarr.Id, 4, "Series", currentScore: 100, cutoffScore: 500, itemType: InstanceType.Sonarr, qualityProfileName: "SD");

        IActionResult result = await _controller.GetInstances();

        JsonElement instances = ResponseContract.Body(result).GetProperty("instances");
        instances.GetArrayLength().ShouldBe(2);

        JsonElement first = instances[0];
        first.GetProperty("id").GetGuid().ShouldBe(radarr.Id);
        first.GetProperty("name").GetString().ShouldBe("Test Radarr");
        first.GetProperty("itemType").GetString().ShouldBe("Radarr");
        first.GetProperty("qualityProfiles").EnumerateArray().Select(profile => profile.GetString()).ShouldBe(["HD", "UHD"]);

        JsonElement second = instances[1];
        second.GetProperty("id").GetGuid().ShouldBe(sonarr.Id);
        second.GetProperty("name").GetString().ShouldBe("Test Sonarr");
        second.GetProperty("itemType").GetString().ShouldBe("Sonarr");
        second.GetProperty("qualityProfiles").EnumerateArray().Select(profile => profile.GetString()).ShouldBe(["SD"]);
    }

    #endregion

    #region GetItemHistory Tests

    [Fact]
    public async Task GetItemHistory_ReturnsScoresNewestFirstForTheRequestedItem()
    {
        Guid instanceId = Guid.NewGuid();
        DateTime older = new(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        DateTime newer = new(2026, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        AddHistoryEntry(instanceId, externalItemId: 7, score: 100, recordedAt: older, episodeId: 2, cutoffScore: 500);
        AddHistoryEntry(instanceId, externalItemId: 7, score: 250, recordedAt: newer, episodeId: 2, cutoffScore: 500);
        AddHistoryEntry(instanceId, externalItemId: 7, score: 999, recordedAt: newer, episodeId: 3, cutoffScore: 500);
        AddHistoryEntry(instanceId, externalItemId: 8, score: 999, recordedAt: newer, episodeId: 2, cutoffScore: 500);

        IActionResult result = await _controller.GetItemHistory(instanceId, itemId: 7, episodeId: 2);

        JsonElement entries = ResponseContract.Body(result).GetProperty("entries");
        entries.GetArrayLength().ShouldBe(2);
        entries[0].GetProperty("score").GetInt32().ShouldBe(250);
        entries[0].GetProperty("cutoffScore").GetInt32().ShouldBe(500);
        entries[0].GetProperty("recordedAt").GetDateTimeOffset().ShouldBe(new DateTimeOffset(newer));
        entries[1].GetProperty("score").GetInt32().ShouldBe(100);
        entries[1].GetProperty("recordedAt").GetDateTimeOffset().ShouldBe(new DateTimeOffset(older));
    }

    [Fact]
    public async Task GetItemHistory_UnknownItem_ReturnsNoEntries()
    {
        Guid instanceId = Guid.NewGuid();
        AddHistoryEntry(instanceId, externalItemId: 7, score: 100, recordedAt: new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc));

        IActionResult result = await _controller.GetItemHistory(instanceId, itemId: 42);

        JsonElement entries = ResponseContract.Body(result).GetProperty("entries");
        entries.GetArrayLength().ShouldBe(0);
    }

    #endregion

    #region Helpers

    private void AddScoreEntry(
        Guid arrInstanceId,
        long externalItemId,
        string title,
        int currentScore,
        int cutoffScore,
        InstanceType itemType = InstanceType.Radarr,
        DateTime? lastSynced = null,
        bool isMonitored = true,
        string qualityProfileName = "HD")
    {
        _eventsContext.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = arrInstanceId,
            ExternalItemId = externalItemId,
            EpisodeId = 0,
            ItemType = itemType,
            Title = title,
            FileId = externalItemId * 10,
            CurrentScore = currentScore,
            CutoffScore = cutoffScore,
            QualityProfileName = qualityProfileName,
            IsMonitored = isMonitored,
            LastSyncedAt = lastSynced ?? DateTime.UtcNow
        });
        _eventsContext.SaveChanges();
    }

    private void AddHistoryEntry(
        Guid arrInstanceId,
        long externalItemId,
        int score,
        DateTime recordedAt,
        long episodeId = 0,
        int cutoffScore = 500,
        InstanceType itemType = InstanceType.Radarr)
    {
        _eventsContext.CustomFormatScoreHistory.Add(new CustomFormatScoreHistory
        {
            ArrInstanceId = arrInstanceId,
            ExternalItemId = externalItemId,
            EpisodeId = episodeId,
            ItemType = itemType,
            Title = $"Item {externalItemId}",
            Score = score,
            CutoffScore = cutoffScore,
            RecordedAt = recordedAt
        });
        _eventsContext.SaveChanges();
    }

    #endregion
}
