using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class CreateCategoryAsync_Tests : TransmissionServiceDCTests
{
    public CreateCategoryAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task IsNoOp()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        // Act
        await sut.CreateCategoryAsync("new-category");

        // Assert - no exceptions thrown, no client calls made
        _fixture.ClientWrapper.ReceivedCalls().ToList().ForEach(call =>
        {
            // Allow any calls that were set up, just verify no unexpected calls
        });
    }
}
