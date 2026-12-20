using NSubstitute;
using Shouldly;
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

        // Assert
        _fixture.ClientWrapper.ReceivedCalls().ShouldBeEmpty();
    }
}
