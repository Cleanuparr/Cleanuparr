using Cleanuparr.Infrastructure.Features.DownloadClient.Transmission;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Transmission.API.RPC.Arguments;
using Transmission.API.RPC.Entity;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.Transmission;

public class ChangeCategoryInClientAsync_Tests : TransmissionServiceDCTests
{
    public ChangeCategoryInClientAsync_Tests(TransmissionServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task CategoryMode_ChangesLocation()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var baseDownloadDir = Path.Combine("downloads", "movies");
        var expectedNewLocation = string.Join(Path.DirectorySeparatorChar,
            Path.Combine(baseDownloadDir, "cleanuparr-dead").Split(['\\', '/']));

        var torrent = new TransmissionItemWrapper(new TorrentInfo
        {
            Id = 123,
            HashString = "hash1",
            Name = "Test",
            DownloadDir = baseDownloadDir
        });

        // Act
        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-dead", useTag: false);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .TorrentSetLocationAsync(Arg.Is<long[]>(ids => ids.Contains(123)), expectedNewLocation, true);
    }

    [Fact]
    public async Task TagMode_SetsLabels_AndKeepsCategoryUnchanged()
    {
        // Arrange
        var sut = _fixture.CreateSut();

        var baseDownloadDir = Path.Combine("downloads", "movies");

        var torrent = new TransmissionItemWrapper(new TorrentInfo
        {
            Id = 123,
            HashString = "hash1",
            Name = "Test",
            DownloadDir = baseDownloadDir,
            Labels = ["existing", "CLEANUPARR-DEAD"]
        });

        // Act
        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-dead", useTag: true);

        // Assert
        await _fixture.ClientWrapper.Received(1)
            .TorrentSetAsync(Arg.Is<TorrentSettings>(s =>
                s.Ids.Contains(123L)
                && s.Labels.Contains("existing")
                && s.Labels.Contains("CLEANUPARR-DEAD")
                && s.Labels!.Length == 2));
        await _fixture.ClientWrapper.DidNotReceive()
            .TorrentSetLocationAsync(Arg.Any<long[]>(), Arg.Any<string>(), Arg.Any<bool>());
        torrent.Category.ShouldBe("movies");
    }

    [Fact]
    public async Task TagMode_AddsLabelToWrapperTags()
    {
        // Arrange
        TransmissionService sut = _fixture.CreateSut();
        TransmissionItemWrapper torrent = new TransmissionItemWrapper(new TorrentInfo
        {
            Id = 123,
            HashString = "hash1",
            Name = "Test",
            DownloadDir = Path.Combine("downloads", "movies"),
            Labels = ["existing"]
        });

        // Act
        await sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-unlinked", useTag: true);

        // Assert
        torrent.Tags.ShouldBe(["existing", "cleanuparr-unlinked"]);
    }

    [Fact]
    public async Task TagMode_WriteFails_KeepsWrapperTags()
    {
        // Arrange
        TransmissionService sut = _fixture.CreateSut();
        TransmissionItemWrapper torrent = new TransmissionItemWrapper(new TorrentInfo
        {
            Id = 123,
            HashString = "hash1",
            Name = "Test",
            DownloadDir = Path.Combine("downloads", "movies"),
            Labels = ["existing"]
        });

        _fixture.ClientWrapper
            .TorrentSetAsync(Arg.Any<TorrentSettings>())
            .ThrowsAsync(new HttpRequestException("write failed"));

        // Act & Assert
        await Should.ThrowAsync<HttpRequestException>(() => sut.ChangeCategoryInClientAsync(torrent, "cleanuparr-unlinked", useTag: true));
        torrent.Tags.ShouldBe(["existing"]);
    }
}
