using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Events;
using Cleanuparr.Infrastructure.Features.DryRun;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Events;

/// <summary>
/// Integration tests for the cleanup logic that actually deletes events
/// </summary>
public class EventCleanupServiceIntegrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly EventsContext _context;
    private readonly DataContext _dataContext;
    private readonly ServiceProvider _provider;
    private readonly ILogger<EventCleanupService> _logger;
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly EventCleanupService _service;

    public EventCleanupServiceIntegrationTests()
    {
        _context = TestEventsContextFactory.Create();
        _dataContext = TestDataContextFactory.Create();
        _logger = Substitute.For<ILogger<EventCleanupService>>();

        ServiceCollection services = new();
        services.AddSingleton(_context);
        services.AddSingleton(_dataContext);
        services.AddSingleton(Substitute.For<IDryRunPurger>());
        _provider = services.BuildServiceProvider();

        _service = new EventCleanupService(
            _logger,
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _clock,
            new DryRunActivity());
    }

    public void Dispose()
    {
        _provider.Dispose();
        _dataContext.Dispose();
        _context.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task CleanupService_PreservesRecentEvents()
    {
        _context.Events.Add(new AppEvent
        {
            EventType = EventType.QueueItemDeleted,
            Message = "Recent event",
            Severity = EventSeverity.Information,
            Timestamp = Now.AddDays(-5),
        });
        _context.Events.Add(new AppEvent
        {
            EventType = EventType.DownloadCleaned,
            Message = "Stale event",
            Severity = EventSeverity.Important,
            Timestamp = Now.AddDays(-400),
        });
        await _context.SaveChangesAsync();

        await _service.PerformCleanupAsync();

        List<AppEvent> remaining = await _context.Events.AsNoTracking().ToListAsync();
        remaining.ShouldHaveSingleItem().Message.ShouldBe("Recent event");
    }

    [Fact]
    public async Task EventCleanupService_CanStartAndStop()
    {
        await _service.StartAsync(CancellationToken.None);

        Task executeTask = _service.ExecuteTask!;
        executeTask.IsCompleted.ShouldBeFalse();

        await _service.StopAsync(CancellationToken.None);

        await executeTask.WaitAsync(TimeSpan.FromSeconds(5));
        executeTask.IsCompletedSuccessfully.ShouldBeTrue();
        _logger.HasLogContaining(LogLevel.Information, "started").ShouldBeTrue();
        _logger.HasLogContaining(LogLevel.Information, "stopped").ShouldBeTrue();
    }

    [Fact]
    public async Task EventCleanupService_HandlesExceptionsGracefully()
    {
        using ServiceProvider emptyProvider = new ServiceCollection().BuildServiceProvider();
        EventCleanupService service = new(
            _logger,
            emptyProvider.GetRequiredService<IServiceScopeFactory>(),
            _clock,
            new DryRunActivity());

        bool purgeFailed = await service.PerformCleanupAsync();

        purgeFailed.ShouldBeFalse();
        _logger.HasLogContaining(LogLevel.Error, "Failed to perform event cleanup").ShouldBeTrue();
    }
}
