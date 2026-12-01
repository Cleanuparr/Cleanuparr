using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class FloodTagsTests
{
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

    public class Append_Tests
    {
        [Fact]
        public void ReturnsEncodedTag_WhenLabelIsEmpty()
        {
            FloodTags.Append("", "cleanuparr-unlinked").ShouldBe("cleanuparr-unlinked");
            FloodTags.Append(null, "cleanuparr-unlinked").ShouldBe("cleanuparr-unlinked");
        }

        [Fact]
        public void AppendsToExistingTags()
        {
            FloodTags.Append("example,sonarr", "cleanuparr-unlinked").ShouldBe("example,sonarr,cleanuparr-unlinked");
        }

        [Fact]
        public void EncodesSpaces()
        {
            FloodTags.Append("sonarr", "my tag").ShouldBe("sonarr,my%20tag");
        }

        [Theory]
        [InlineData("example,Cleanuparr-Unlinked")]
        [InlineData("cleanuparr-unlinked")]
        public void ReturnsNull_WhenTagAlreadyPresent(string label)
        {
            FloodTags.Append(label, "cleanuparr-unlinked").ShouldBeNull();
        }

        [Fact]
        public void KeepsExistingRawSegments()
        {
            FloodTags.Append("TrackerName%20API", "x").ShouldBe("TrackerName%20API,x");
        }
    }
}
