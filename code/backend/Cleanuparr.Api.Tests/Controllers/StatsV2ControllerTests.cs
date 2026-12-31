using Cleanuparr.Api.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Health;
using Cleanuparr.Infrastructure.Models;
using Cleanuparr.Infrastructure.Services.Interfaces;
using Cleanuparr.Infrastructure.Stats;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Cleanuparr.Persistence.Providers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Controllers;

public sealed class StatsV2ControllerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2024, 6, 12, 12, 0, 0, TimeSpan.Zero);

    private readonly EventsContext _context;
    private readonly StatsV2Controller _controller;

    public StatsV2ControllerTests()
    {
        _context = ConfigControllerTestDataFactory.CreateEventsContext();

        IHealthCheckService health = Substitute.For<IHealthCheckService>();
        health.GetAllClientHealth().Returns(new Dictionary<Guid, HealthStatus>());
        health.GetAllArrInstanceHealth().Returns(new Dictionary<Guid, ArrHealthStatus>());

        IJobManagementService jobs = Substitute.For<IJobManagementService>();
        jobs.GetAllJobs().ReturnsForAnyArgs(Task.FromResult<IReadOnlyList<JobInfo>>([]));

        StatsService service = new(
            Substitute.For<ILogger<StatsService>>(),
            _context,
            health,
            jobs,
            new SqliteDatabaseProvider(),
            new FakeTimeProvider(Now));
        _controller = new StatsV2Controller(service);
    }

    public void Dispose()
    {
        _context.Dispose();
        GC.SuppressFinalize(this);
    }

    private static AppEvent Event(EventType type, DateTimeOffset timestamp, EventSeverity severity = EventSeverity.Information, DeleteReason? deleteReason = null) => new()
    {
        EventType = type,
        Message = type.ToString(),
        Severity = severity,
        Timestamp = timestamp,
        DeleteReason = deleteReason,
    };

    [Fact]
    public async Task GetStats_ReturnsTheTimeframeMetrics()
    {
        _context.Events.Add(Event(EventType.StalledStrike, Now.AddHours(-1), EventSeverity.Warning));
        _context.Events.Add(Event(EventType.StalledStrike, Now.AddHours(-2), EventSeverity.Warning));
        _context.Events.Add(Event(EventType.StrikeReset, Now.AddHours(-2)));
        _context.Events.Add(Event(EventType.QueueItemDeleted, Now.AddHours(-3), deleteReason: DeleteReason.Stalled));
        _context.Events.Add(Event(EventType.StalledStrike, Now.AddHours(-48)));
        await _context.SaveChangesAsync();

        IActionResult result = await _controller.GetStats(hours: 24);

        StatsV2Response stats = result.ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<StatsV2Response>();
        stats.TimeframeHours.ShouldBe(24);
        stats.GeneratedAt.ShouldBe(Now);
        stats.Events.Total.ShouldBe(4);
        stats.Events.ByType["StalledStrike"].ShouldBe(2);
        stats.Events.BySeverity["Warning"].ShouldBe(2);
        stats.Strikes.Total.ShouldBe(2);
        stats.Strikes.ByType["Stalled"].ShouldBe(2);
        stats.Strikes.Recovered.ShouldBe(1);
        stats.Removals.Total.ShouldBe(1);
        stats.Removals.ByReason["Stalled"].ShouldBe(1);
    }

    [Fact]
    public async Task GetTimeline_ReturnsHourlyCountsForTheWindow()
    {
        _context.Events.Add(Event(EventType.StalledStrike, Now.AddHours(-1)));
        _context.Events.Add(Event(EventType.StalledStrike, Now.AddHours(-2)));
        _context.Events.Add(Event(EventType.StrikeReset, Now.AddHours(-3)));
        _context.Events.Add(Event(EventType.StalledStrike, Now.AddHours(-48)));
        await _context.SaveChangesAsync();

        IActionResult result = await _controller.GetTimeline(metric: "events", hours: 24, bucket: "hour");

        List<TimelineBucketDto> series = result.ShouldBeOfType<OkObjectResult>().Value.ShouldBeOfType<List<TimelineBucketDto>>();
        series.Sum(bucket => bucket.Count).ShouldBe(3);
        series.Count(bucket => bucket.Count > 0).ShouldBe(3);
        series.Single(bucket => bucket.Date == new DateTimeOffset(2024, 6, 12, 11, 0, 0, TimeSpan.Zero)).Count.ShouldBe(1);
        series.Single(bucket => bucket.Date == new DateTimeOffset(2024, 6, 12, 10, 0, 0, TimeSpan.Zero)).Count.ShouldBe(1);
        series.Single(bucket => bucket.Date == new DateTimeOffset(2024, 6, 12, 9, 0, 0, TimeSpan.Zero)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTimeline_WithUnsupportedBucket_ReturnsBadRequest()
    {
        IActionResult result = await _controller.GetTimeline(bucket: "fortnight");

        result.ShouldBeOfType<BadRequestObjectResult>().Value
            .ShouldBe("Unsupported bucket 'fortnight'. Supported values: hour, day, week, month.");
    }
}
