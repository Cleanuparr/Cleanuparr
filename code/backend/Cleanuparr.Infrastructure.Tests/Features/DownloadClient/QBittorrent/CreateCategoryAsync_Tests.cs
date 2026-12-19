using NSubstitute;
using QBittorrent.Client;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class CreateCategoryAsync_Tests : QBitServiceDCTests
{
    public CreateCategoryAsync_Tests(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CreatesCategory_WhenMissing()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetCategoriesAsync()
            .Returns(new Dictionary<string, Category>());

        _fixture.ClientWrapper
            .AddCategoryAsync("new-category")
            .Returns(Task.CompletedTask);

        // Act
        await sut.CreateCategoryAsync("new-category");

        // Assert
        await _fixture.ClientWrapper.Received(1).AddCategoryAsync("new-category");
    }

    [Fact]
    public async Task SkipsCreation_WhenCategoryExists()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetCategoriesAsync()
            .Returns(new Dictionary<string, Category>
            {
                { "existing", new Category { Name = "existing" } }
            });

        // Act
        await sut.CreateCategoryAsync("existing");

        // Assert
        await _fixture.ClientWrapper.DidNotReceive().AddCategoryAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task IsCaseInsensitive()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        _fixture.ClientWrapper
            .GetCategoriesAsync()
            .Returns(new Dictionary<string, Category>
            {
                { "existing", new Category { Name = "Existing" } }
            });

        // Act
        await sut.CreateCategoryAsync("existing");

        // Assert
        await _fixture.ClientWrapper.DidNotReceive().AddCategoryAsync(Arg.Any<string>());
    }
}
