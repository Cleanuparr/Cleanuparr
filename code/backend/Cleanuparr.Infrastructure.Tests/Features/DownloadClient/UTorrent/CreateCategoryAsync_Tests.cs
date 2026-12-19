using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.UTorrent;

public class CreateCategoryAsync_Tests : UTorrentServiceDCTests
{
    public CreateCategoryAsync_Tests(UTorrentServiceFixture fixture) : base(fixture)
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
    }
}
