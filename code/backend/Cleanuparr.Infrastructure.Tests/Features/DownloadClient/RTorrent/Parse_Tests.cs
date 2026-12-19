using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

public class Parse_Tests
{
    [Fact]
    public void DecodesEachTag()
    {
        FloodTags.Parse("TrackerName%20API,anothertag,sonarr").ShouldBe(["TrackerName API", "anothertag", "sonarr"]);
    }

    [Fact]
    public void ReturnsSingleTag()
    {
        FloodTags.Parse("sonarr").ShouldBe(["sonarr"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ReturnsEmpty_WhenLabelIsNullOrEmpty(string? label)
    {
        FloodTags.Parse(label).ShouldBeEmpty();
    }

    [Fact]
    public void DropsEmptyEntries()
    {
        FloodTags.Parse("a,,b").ShouldBe(["a", "b"]);
    }

    [Fact]
    public void KeepsMalformedEscapeLiteral()
    {
        FloodTags.Parse("%ZZ").ShouldBe(["%ZZ"]);
    }
}
