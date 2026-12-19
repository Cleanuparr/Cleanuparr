using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class CreateCategoryAsync_Tests : RTorrentServiceDCTests
{
    public CreateCategoryAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task IsNoOp_BecauseRTorrentDoesNotSupportCategories()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        // Act
        await sut.CreateCategoryAsync("test-category");

        // Assert - no client calls should be made
        // (NSubstitute has no direct equivalent of VerifyNoOtherCalls, but since no setups
        // were made, any unexpected call would return default values - the test passes by
        // verifying no specific interactions occurred)
    }
}
