using System.Security.Cryptography;
using System.Text;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class AmuleItemWrapperTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(10_000);

    private static AmuleItemWrapper Active(AmuleDownload? download = null, string? requestedId = null) =>
        new(download ?? AmuleTestData.Download(), "Default", "/downloads/incoming", requestedId);

    private static AmuleItemWrapper Finished(AmuleSharedFileDetail? detail = null, string category = "radarr") =>
        new(detail ?? AmuleTestData.SharedDetail(), category, Now);

    [Fact]
    public void Constructor_NullDownload_Throws()
    {
        Should.Throw<ArgumentNullException>(() => new AmuleItemWrapper((AmuleDownload)null!, "", ""));
    }

    [Fact]
    public void Constructor_NullSharedFile_Throws()
    {
        Should.Throw<ArgumentNullException>(() => new AmuleItemWrapper((AmuleSharedFileDetail)null!, "", Now));
    }

    [Fact]
    public void ActiveDownload_MapsEveryMember()
    {
        AmuleItemWrapper wrapper = Active(AmuleTestData.Download(
            hash: "5B1B97AEFE77A46998F2332E63DE076E", speed: 100, size: 1000, completed: 400, percent: 40, categoryIndex: 2));

        wrapper.Hash.ShouldBe("5b1b97aefe77a46998f2332e63de076e");
        wrapper.DownloadId.ShouldBe("5b1b97aefe77a46998f2332e63de076e");
        wrapper.Name.ShouldBe("Some.Show.S01E01.mkv");
        wrapper.Size.ShouldBe(1000);
        wrapper.DownloadedBytes.ShouldBe(400);
        wrapper.CompletionPercentage.ShouldBe(40);
        wrapper.DownloadSpeed.ShouldBe(100);
        wrapper.Eta.ShouldBe(6);
        wrapper.Category.ShouldBe("Default");
        wrapper.SavePath.ShouldBe("/downloads/incoming");
        wrapper.Ratio.ShouldBe(0);
        wrapper.SeedingTimeSeconds.ShouldBe(0);
        wrapper.LastActivityTime.ShouldBeNull();
        wrapper.IsPrivate.ShouldBeFalse();
        wrapper.SeederCount.ShouldBeNull();
        wrapper.TrackerHealth.ShouldBe(TrackerHealth.Unsupported);
        wrapper.AddedOn.ShouldBeNull();
        wrapper.TrackerDomains.ShouldBeEmpty();
        wrapper.Tags.ShouldBeEmpty();
        wrapper.Download.ShouldNotBeNull();
        wrapper.SharedFile.ShouldBeNull();
    }

    [Fact]
    public void ActiveDownload_RequestedId_ReplacesDownloadIdOnly()
    {
        AmuleItemWrapper wrapper = Active(requestedId: "abc00000000");

        wrapper.DownloadId.ShouldBe("abc00000000");
        wrapper.Hash.ShouldBe(AmuleTestData.Hash);
    }

    [Fact]
    public void ActiveDownload_WithoutSpeed_HasNoEta()
    {
        Active(AmuleTestData.Download(speed: 0)).Eta.ShouldBe(0);
    }

    [Fact]
    public void ActiveDownload_MissingFields_FallBackToDefaults()
    {
        AmuleItemWrapper wrapper = new(new AmuleDownload(), "", "");

        wrapper.Hash.ShouldBe(string.Empty);
        wrapper.Name.ShouldBe(string.Empty);
        wrapper.CompletionPercentage.ShouldBe(0);
        wrapper.IsStalled().ShouldBeFalse();
    }

    [Fact]
    public void FinishedFile_MapsEveryMember()
    {
        AmuleItemWrapper wrapper = Finished(AmuleTestData.SharedDetail(size: 2000, uploadedTotal: 5000, sharedSince: 4_000, lastUpload: 9_000));

        wrapper.DownloadId.ShouldBe(AmuleTestData.Hash);
        wrapper.Hash.ShouldBe(AmuleTestData.Hash);
        wrapper.Name.ShouldBe("Shared.Movie.2020.mkv");
        wrapper.Size.ShouldBe(2000);
        wrapper.DownloadedBytes.ShouldBe(2000);
        wrapper.CompletionPercentage.ShouldBe(100);
        wrapper.DownloadSpeed.ShouldBe(0);
        wrapper.Eta.ShouldBe(0);
        wrapper.Ratio.ShouldBe(2.5);
        wrapper.SeedingTimeSeconds.ShouldBe(6_000);
        wrapper.LastActivityTime.ShouldBe(DateTimeOffset.FromUnixTimeSeconds(9_000).UtcDateTime);
        wrapper.Category.ShouldBe("radarr");
        wrapper.SavePath.ShouldBe("/downloads/incoming");
        wrapper.IsStopped.ShouldBeFalse();
        wrapper.IsDownloading().ShouldBeFalse();
        wrapper.IsErrored().ShouldBeFalse();
        wrapper.IsStalled().ShouldBeFalse();
        wrapper.SharedFile.ShouldNotBeNull();
        wrapper.Download.ShouldBeNull();
    }

    [Fact]
    public void FinishedFile_ZeroSize_HasZeroRatio()
    {
        Finished(AmuleTestData.SharedDetail(size: 0, uploadedTotal: 100)).Ratio.ShouldBe(0);
    }

    [Theory]
    [InlineData(1_700_000_000_000L)]
    [InlineData(long.MaxValue)]
    public void FinishedFile_OutOfRangeDates_LeaveSeedingTimeAndActivityUnknown(long value)
    {
        AmuleItemWrapper wrapper = Finished(AmuleTestData.SharedDetail(sharedSince: value, lastUpload: value));

        wrapper.SeedingTimeSeconds.ShouldBe(0);
        wrapper.LastActivityTime.ShouldBeNull();
    }

    [Fact]
    public void FinishedFile_NegativeOutOfRangeSharedSince_HasNoSeedingTime()
    {
        Finished(AmuleTestData.SharedDetail(sharedSince: -1_000_000_000_000L)).SeedingTimeSeconds.ShouldBe(0);
    }

    [Fact]
    public void FinishedFile_WithoutSharedSinceOrLastUpload_HasNoSeedingTimeOrActivity()
    {
        AmuleItemWrapper wrapper = Finished(AmuleTestData.SharedDetail(sharedSince: null, lastUpload: null));

        wrapper.SeedingTimeSeconds.ShouldBe(0);
        wrapper.LastActivityTime.ShouldBeNull();
    }

    [Fact]
    public void FinishedFile_SharedInTheFuture_HasNoNegativeSeedingTime()
    {
        Finished(AmuleTestData.SharedDetail(sharedSince: 20_000)).SeedingTimeSeconds.ShouldBe(0);
    }

    [Theory]
    [InlineData("downloading", true, false)]
    [InlineData("waiting", false, false)]
    [InlineData("paused", false, true)]
    [InlineData("stopped", false, true)]
    [InlineData("completed", false, false)]
    public void StatusFlags_FollowTheStatus(string status, bool downloading, bool stopped)
    {
        AmuleItemWrapper wrapper = Active(AmuleTestData.Download(status: status));

        wrapper.IsDownloading().ShouldBe(downloading);
        wrapper.IsStopped.ShouldBe(stopped);
    }

    [Theory]
    [InlineData("erroneous", true)]
    [InlineData("insufficient_disk", true)]
    [InlineData("downloading", false)]
    [InlineData("paused", false)]
    public void IsErrored_OnlyForErrorStatuses(string status, bool errored)
    {
        AmuleItemWrapper wrapper = Active(AmuleTestData.Download(status: status));

        wrapper.IsErrored().ShouldBe(errored);
        wrapper.ErrorMessage.ShouldBe(errored ? status : null);
    }

    [Theory]
    [InlineData("downloading", 0, 0, 0, true)]
    [InlineData("waiting", 0, 0, 0, false)]
    [InlineData("downloading", 0, 3, 3, true)]
    [InlineData("downloading", 0, 3, 2, false)]
    [InlineData("waiting", 0, 1, 0, false)]
    [InlineData("downloading", 5, 0, 0, false)]
    [InlineData("paused", 0, 0, 0, false)]
    [InlineData("stopped", 0, 0, 0, false)]
    [InlineData("completed", 0, 0, 0, false)]
    [InlineData("hashing", 0, 0, 0, false)]
    [InlineData("allocating", 0, 0, 0, false)]
    [InlineData("completing", 0, 0, 0, false)]
    [InlineData("erroneous", 0, 0, 0, false)]
    [InlineData("insufficient_disk", 0, 0, 0, false)]
    public void IsStalled_OnlyWhenActiveIdleAndWithoutAvailableSources(string status, long speed, int total, int unavailable, bool stalled)
    {
        AmuleItemWrapper wrapper = Active(AmuleTestData.Download(status: status, speed: speed, totalSources: total, unavailableSources: unavailable));

        wrapper.IsStalled().ShouldBe(stalled);
    }

    [Fact]
    public void IsIgnored_NoPatterns_ReturnsFalse()
    {
        Active().IsIgnored([]).ShouldBeFalse();
    }

    [Theory]
    [InlineData("5B1B97AEFE77A46998F2332E63DE076E")]
    [InlineData("5b1b97aefe77a46998f2332e63de076e00000000")]
    public void IsIgnored_HashInABridgeForm_ReturnsTrue(string pattern)
    {
        Active().IsIgnored([pattern]).ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_Sha1OfTheHash_ReturnsTrue()
    {
        string sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(AmuleTestData.Hash)));

        Active().IsIgnored([sha1]).ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_RequestedId_ReturnsTrue()
    {
        Active(requestedId: "arr-id").IsIgnored(["ARR-ID"]).ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_Category_ReturnsTrueIgnoringCase()
    {
        Active().IsIgnored(["default"]).ShouldBeTrue();
    }

    [Fact]
    public void IsIgnored_UnrelatedPattern_ReturnsFalse()
    {
        Active().IsIgnored(["radarr", "ffffffffffffffffffffffffffffffff"]).ShouldBeFalse();
    }

    [Fact]
    public void Category_CanBeChanged()
    {
        AmuleItemWrapper wrapper = Finished();

        wrapper.Category = "moved";

        wrapper.Category.ShouldBe("moved");
    }

    [Fact]
    public void IsHeldBy_PaddedId_ReturnsTrue()
    {
        AmuleItemWrapper wrapper = Finished();

        wrapper.IsHeldBy(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { wrapper.Hash.ToUpperInvariant() + "00000000" }).ShouldBeTrue();
    }

    [Fact]
    public void IsHeldBy_Sha1Id_ReturnsTrue()
    {
        AmuleItemWrapper wrapper = Finished();
        string sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(wrapper.Hash)));

        wrapper.IsHeldBy(new HashSet<string> { sha1 }).ShouldBeTrue();
    }

    [Fact]
    public void IsHeldBy_UppercaseSha1InIgnoreCaseSet_ReturnsTrue()
    {
        AmuleItemWrapper wrapper = Finished();
        string sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(wrapper.Hash)));

        wrapper.IsHeldBy(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sha1.ToUpperInvariant(), "other" }).ShouldBeTrue();
    }

    [Fact]
    public void IsHeldBy_UnrelatedId_ReturnsFalse()
    {
        Finished().IsHeldBy(new HashSet<string> { "ffffffffffffffffffffffffffffffff", "other" }).ShouldBeFalse();
    }
}
