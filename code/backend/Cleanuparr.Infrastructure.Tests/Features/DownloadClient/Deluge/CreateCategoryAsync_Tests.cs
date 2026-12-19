using NSubstitute;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Deluge;

public class CreateCategoryAsync_Tests : DelugeServiceDCTests
{
    public CreateCategoryAsync_Tests(DelugeServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CreatesLabel_WhenMissing()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetLabels()
            .Returns(new List<string>());

        _fixture.ClientWrapper
            .CreateLabel("new-label")
            .Returns(Task.CompletedTask);

        // Act
        await sut.CreateCategoryAsync("new-label");

        // Assert
        await _fixture.ClientWrapper.Received(1).CreateLabel("new-label");
    }

    [Fact]
    public async Task SkipsCreation_WhenLabelExists()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetLabels()
            .Returns(new List<string> { "existing" });

        // Act
        await sut.CreateCategoryAsync("existing");

        // Assert
        await _fixture.ClientWrapper.DidNotReceive().CreateLabel(Arg.Any<string>());
    }

    [Fact]
    public async Task IsCaseInsensitive()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetLabels()
            .Returns(new List<string> { "Existing" });

        // Act
        await sut.CreateCategoryAsync("existing");

        // Assert
        await _fixture.ClientWrapper.DidNotReceive().CreateLabel(Arg.Any<string>());
    }
}
