using Cleanuparr.Domain.Entities.RTorrent.Response;
using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class ChangeCategoryInClientAsync_Tests : RTorrentServiceDCTests
{
    public ChangeCategoryInClientAsync_Tests(RTorrentServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task UseTagFalse_ChangesLabel()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" }, null, TimeProvider.System, false);

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .SetLabelAsync("HASH1", "target");
    }

    [Fact]
    public async Task UseTagTrue_BehavesLikeUseTagFalse_BecauseRTorrentDoesNotSupportTags()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" }, null, TimeProvider.System, false);

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .SetLabelAsync("HASH1", "target");
    }

    [Fact]
    public async Task FloodTags_AppendsTargetTag_RefreshesLabel()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "example,sonarr" }, null, TimeProvider.System, true);

        _fixture.ClientWrapper
            .GetLabelAsync("HASH1")
            .Returns("example,sonarr");

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "cleanuparr-unlinked", useTag: false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .SetLabelAsync("HASH1", "example,sonarr,cleanuparr-unlinked");
        wrapper.Category.ShouldBe("example,sonarr,cleanuparr-unlinked");
        wrapper.Tags.ShouldBe(["example", "sonarr", "cleanuparr-unlinked"]);
    }

    [Fact]
    public async Task FloodTags_SkipsWrite_WhenTagAlreadyPresent()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "example,sonarr" }, null, TimeProvider.System, true);

        _fixture.ClientWrapper
            .GetLabelAsync("HASH1")
            .Returns("example,sonarr,cleanuparr-unlinked");

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "cleanuparr-unlinked", useTag: true);

        // Assert
        await _fixture.ClientWrapper.DidNotReceive()
            .SetLabelAsync(Arg.Any<string>(), Arg.Any<string>());
        wrapper.Tags.ShouldBe(["example", "sonarr", "cleanuparr-unlinked"]);
    }

    [Fact]
    public async Task FloodTags_WriteFails_KeepsWrapper()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut(CreateFloodConfig());
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "example,sonarr" }, null, TimeProvider.System, true);

        _fixture.ClientWrapper
            .GetLabelAsync("HASH1")
            .Returns("example,sonarr");
        _fixture.ClientWrapper
            .SetLabelAsync("HASH1", Arg.Any<string>())
            .ThrowsAsync(new HttpRequestException("write failed"));

        // Act & Assert
        await Should.ThrowAsync<HttpRequestException>(() => sut.ChangeCategoryInClientAsync(wrapper, "cleanuparr-unlinked", useTag: false));
        wrapper.Category.ShouldBe("example,sonarr");
        wrapper.Tags.ShouldBe(["example", "sonarr"]);
    }

    [Fact]
    public async Task FloodTagsOff_NeverReadsLabel()
    {
        // Arrange
        RTorrentService sut = _fixture.CreateSut();
        RTorrentItemWrapper wrapper = new RTorrentItemWrapper(new RTorrentTorrent { Hash = "HASH1", Name = "Test", Label = "movies" }, null, TimeProvider.System, false);

        // Act
        await sut.ChangeCategoryInClientAsync(wrapper, "target", useTag: false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .SetLabelAsync("HASH1", "target");
        await _fixture.ClientWrapper.DidNotReceive()
            .GetLabelAsync(Arg.Any<string>());
    }
}
