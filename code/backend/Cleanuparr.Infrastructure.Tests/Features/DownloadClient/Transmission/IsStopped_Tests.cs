using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class IsStopped_Tests : TransmissionServiceDCTests
{
    public IsStopped_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void ReturnsTrueWhenStatusIsStopped()
    {
        // Arrange
        TransmissionItemWrapper wrapper = new TransmissionItemWrapper(
            new TorrentInfo { Id = 1, HashString = "test-hash", Status = 0 });

        // Act & Assert
        wrapper.IsStopped.ShouldBeTrue();
    }

    [Fact]
    public void ReturnsFalseWhenSeeding()
    {
        // Arrange
        TransmissionItemWrapper wrapper = new TransmissionItemWrapper(
            new TorrentInfo { Id = 1, HashString = "test-hash", Status = 6 });

        // Act & Assert
        wrapper.IsStopped.ShouldBeFalse();
    }
}
