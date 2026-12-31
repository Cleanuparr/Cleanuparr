using Cleanuparr.Api.Controllers;
using Cleanuparr.Api.Tests.TestHelpers;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.State;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shouldly;
using Xunit;

namespace Cleanuparr.Api.Tests.Controllers;

public sealed class StrikesControllerTests : IDisposable
{
    private readonly EventsContext _context;
    private readonly StrikesController _controller;

    public StrikesControllerTests()
    {
        _context = ConfigControllerTestDataFactory.CreateEventsContext();
        _controller = new StrikesController(_context);
    }

    public void Dispose()
    {
        _context.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<DownloadItem> AddItemWithStrikesAsync(string title)
    {
        JobRun jobRun = new() { Id = Guid.NewGuid(), Type = JobType.QueueCleaner };
        DownloadItem item = new() { DownloadId = $"hash-{title}", Title = title };
        item.Strikes.Add(new Strike { DownloadItem = item, JobRun = jobRun, Type = StrikeType.Stalled });
        item.Strikes.Add(new Strike { DownloadItem = item, JobRun = jobRun, Type = StrikeType.FailedImport });
        _context.DownloadItems.Add(item);
        await _context.SaveChangesAsync();
        return item;
    }

    [Fact]
    public async Task DeleteStrikesForItem_RemovesTheItemAndItsStrikes()
    {
        DownloadItem doomed = await AddItemWithStrikesAsync("delete-me");
        DownloadItem survivor = await AddItemWithStrikesAsync("keep-me");

        IActionResult result = await _controller.DeleteStrikesForItem(doomed.Id);

        result.ShouldBeOfType<NoContentResult>();
        (await _context.DownloadItems.CountAsync()).ShouldBe(1);
        (await _context.DownloadItems.SingleAsync()).Id.ShouldBe(survivor.Id);
        (await _context.Strikes.CountAsync(s => s.DownloadItemId == doomed.Id)).ShouldBe(0);
        (await _context.Strikes.CountAsync(s => s.DownloadItemId == survivor.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task DeleteStrikesForItem_UnknownId_ReturnsNotFound()
    {
        IActionResult result = await _controller.DeleteStrikesForItem(Guid.NewGuid());

        result.ShouldBeOfType<NotFoundResult>();
    }

    [Fact]
    public void GetStrikeTypes_ReturnsEverySelectableStrikeType()
    {
        ActionResult<List<string>> result = _controller.GetStrikeTypes();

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
