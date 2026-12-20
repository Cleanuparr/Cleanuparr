using NSubstitute;
using Shouldly;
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

        // Assert
        _fixture.ClientWrapper.ReceivedCalls().ShouldBeEmpty();
    }
}
