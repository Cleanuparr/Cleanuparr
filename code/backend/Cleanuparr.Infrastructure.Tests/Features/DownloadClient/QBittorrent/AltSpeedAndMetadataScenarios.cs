using Cleanuparr.Infrastructure.Features.DownloadClient.QBittorrent;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using QBittorrent.Client;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.QBittorrent;

public class AltSpeedAndMetadataScenarios : QBitServiceTests
{
    public AltSpeedAndMetadataScenarios(QBitServiceFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task IsAltSpeedLimitActiveAsync_ReportsTheClientStateAndCachesIt()
    {
        QBitService sut = _fixture.CreateSut();
        _fixture.ClientWrapper.GetAlternativeSpeedLimitsEnabledAsync().Returns(true);

        bool first = await sut.IsAltSpeedLimitActiveAsync();
        bool second = await sut.IsAltSpeedLimitActiveAsync();

        first.ShouldBeTrue();
        second.ShouldBeTrue();
        await _fixture.ClientWrapper.Received(1).GetAlternativeSpeedLimitsEnabledAsync();
    }

    [Fact]
    public async Task IsAltSpeedLimitActiveAsync_ClientThrows_Rethrows()
    {
        QBitService sut = _fixture.CreateSut();
        _fixture.ClientWrapper
            .GetAlternativeSpeedLimitsEnabledAsync()
            .ThrowsAsync(new InvalidOperationException("unreachable"));

        await Should.ThrowAsync<InvalidOperationException>(() => sut.IsAltSpeedLimitActiveAsync());
    }

    [Theory]
    [InlineData(TorrentState.FetchingMetadata, true)]
    [InlineData(TorrentState.ForcedFetchingMetadata, true)]
    [InlineData(TorrentState.Downloading, false)]
    public void IsMetadataDownloading_ReflectsTheTorrentState(TorrentState state, bool expected)
    {
        QBitService sut = _fixture.CreateSut();
        QBitItemWrapper wrapper = new(new TorrentInfo { Hash = "test-hash", Name = "Test Torrent", State = state }, [], false);

        sut.IsMetadataDownloading(wrapper).ShouldBe(expected);
    }
}
