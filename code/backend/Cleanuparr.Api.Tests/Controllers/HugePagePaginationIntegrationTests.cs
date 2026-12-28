using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Models.State;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Cleanuparr.Api.Tests.Controllers;

/// <summary>
/// A page far past the end must answer 200 with no items and the real totals, not fail on an overflowed offset.
/// </summary>
[Collection("Auth Integration Tests")]
[TestCaseOrderer("Cleanuparr.Api.Tests.PriorityOrderer", "Cleanuparr.Api.Tests")]
public class HugePagePaginationIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private const string Username = "paginationadmin";
    private const string Password = "PaginationPassword123!";

    private readonly CustomWebApplicationFactory _factory;
    private readonly HttpClient _client;

    private static string? _accessToken;

    public HugePagePaginationIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();

        if (_accessToken is not null)
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);
        }
    }

    [Fact, TestPriority(0)]
    public async Task Setup_CreateAccountLoginAndSeedLists()
    {
        HttpResponseMessage createResponse = await _client.PostAsJsonAsync("/api/auth/setup/account", new
        {
            username = Username,
            password = Password,
        });
        createResponse.StatusCode.ShouldBe(HttpStatusCode.Created);

        HttpResponseMessage completeResponse = await _client.PostAsJsonAsync("/api/auth/setup/complete", new { });
        completeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        HttpResponseMessage loginResponse = await _client.PostAsJsonAsync("/api/auth/login", new
        {
            username = Username,
            password = Password,
        });
        loginResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        JsonElement body = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        _accessToken = body.GetProperty("tokens").GetProperty("accessToken").GetString();
        _accessToken.ShouldNotBeNullOrEmpty();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _accessToken);

        using IServiceScope scope = _factory.Services.CreateScope();
        EventsContext context = scope.ServiceProvider.GetRequiredService<EventsContext>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid arrInstanceId = Guid.NewGuid();

        JobRun jobRun = new()
        {
            Id = Guid.NewGuid(),
            Type = JobType.QueueCleaner,
            StartedAt = now,
        };
        context.JobRuns.Add(jobRun);

        DownloadItem downloadItem = new()
        {
            Id = Guid.NewGuid(),
            DownloadId = "pagination-hash",
            Title = "Pagination item",
        };
        context.DownloadItems.Add(downloadItem);
        context.Strikes.Add(new Strike
        {
            Id = Guid.NewGuid(),
            DownloadItemId = downloadItem.Id,
            JobRunId = jobRun.Id,
            Type = StrikeType.Stalled,
            CreatedAt = now,
        });

        context.Events.Add(new AppEvent
        {
            EventType = EventType.StalledStrike,
            Message = "first event",
            Severity = EventSeverity.Important,
            Timestamp = now,
        });
        context.Events.Add(new AppEvent
        {
            EventType = EventType.SearchTriggered,
            Message = "search event",
            Severity = EventSeverity.Information,
            Timestamp = now,
            ItemTitle = "Search item",
        });

        context.ManualEvents.Add(new ManualEvent
        {
            Type = ManualEventType.RecurringDownload,
            Message = "manual event",
            Severity = EventSeverity.Warning,
            Timestamp = now,
        });

        context.CustomFormatScoreEntries.Add(new CustomFormatScoreEntry
        {
            ArrInstanceId = arrInstanceId,
            ExternalItemId = 1,
            EpisodeId = 0,
            ItemType = InstanceType.Radarr,
            Title = "Score item",
            FileId = 10,
            CurrentScore = 100,
            CutoffScore = 500,
            QualityProfileName = "HD",
            LastSyncedAt = now,
        });
        context.CustomFormatScoreHistory.Add(new CustomFormatScoreHistory
        {
            ArrInstanceId = arrInstanceId,
            ExternalItemId = 1,
            EpisodeId = 0,
            ItemType = InstanceType.Radarr,
            Title = "Score item",
            Score = 100,
            CutoffScore = 500,
            RecordedAt = now.AddHours(-2),
        });
        context.CustomFormatScoreHistory.Add(new CustomFormatScoreHistory
        {
            ArrInstanceId = arrInstanceId,
            ExternalItemId = 1,
            EpisodeId = 0,
            ItemType = InstanceType.Radarr,
            Title = "Score item",
            Score = 200,
            CutoffScore = 500,
            RecordedAt = now.AddHours(-1),
        });

        await context.SaveChangesAsync();
    }

    [Fact, TestPriority(1)]
    public async Task GetEvents_WithHugePage_ReturnsEmptyPageAndTotals()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/events?page=2147483647&pageSize=50");

        await AssertEmptyPageWithTotals(response, expectedTotal: 2);
    }

    [Fact, TestPriority(2)]
    public async Task GetManualEvents_WithHugePage_ReturnsEmptyPageAndTotals()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/ManualEvents?page=2147483647&pageSize=50");

        await AssertEmptyPageWithTotals(response, expectedTotal: 1);
    }

    [Fact, TestPriority(3)]
    public async Task GetStrikes_WithHugePage_ReturnsEmptyPageAndTotals()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/strikes?page=2147483647&pageSize=50");

        await AssertEmptyPageWithTotals(response, expectedTotal: 1);
    }

    [Fact, TestPriority(4)]
    public async Task GetCustomFormatScores_WithHugePage_ReturnsEmptyPageAndTotals()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/seeker/cf-scores?page=2147483647&pageSize=50");

        await AssertEmptyPageWithTotals(response, expectedTotal: 1);
    }

    [Fact, TestPriority(5)]
    public async Task GetRecentUpgrades_WithHugePage_ReturnsEmptyPageAndTotals()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/seeker/cf-scores/upgrades?page=2147483647&pageSize=50");

        await AssertEmptyPageWithTotals(response, expectedTotal: 1);
    }

    [Fact, TestPriority(6)]
    public async Task GetSearchStatsEvents_WithHugePage_ReturnsEmptyPageAndTotals()
    {
        HttpResponseMessage response = await _client.GetAsync("/api/seeker/search-stats/events?page=2147483647&pageSize=50");

        await AssertEmptyPageWithTotals(response, expectedTotal: 1);
    }

    private static async Task AssertEmptyPageWithTotals(HttpResponseMessage response, int expectedTotal)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("items").GetArrayLength().ShouldBe(0);
        body.GetProperty("page").GetInt32().ShouldBe(int.MaxValue);
        body.GetProperty("pageSize").GetInt32().ShouldBe(50);
        body.GetProperty("totalCount").GetInt32().ShouldBe(expectedTotal);
        body.GetProperty("totalPages").GetInt32().ShouldBeGreaterThan(0);
    }
}
