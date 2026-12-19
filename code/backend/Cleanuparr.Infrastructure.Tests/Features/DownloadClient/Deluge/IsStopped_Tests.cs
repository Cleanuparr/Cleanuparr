using Cleanuparr.Domain.Entities.Deluge.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.Deluge;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class IsStopped_Tests : DelugeServiceDCTests
{
    public IsStopped_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void ReturnsTrueWhenPaused()
    {
        // Arrange
        DelugeItemWrapper wrapper = new DelugeItemWrapper(
            new DownloadStatus { Hash = "hash1", State = DelugeState.Paused, Trackers = new List<Tracker>() });

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalseWhenSeeding()
    {
        // Arrange
        DelugeItemWrapper wrapper = new DelugeItemWrapper(
            new DownloadStatus { Hash = "hash1", State = DelugeState.Seeding, Trackers = new List<Tracker>() });

        // Act & Assert
        wrapper.IsStopped.ShouldBeFalse();
    }
}
