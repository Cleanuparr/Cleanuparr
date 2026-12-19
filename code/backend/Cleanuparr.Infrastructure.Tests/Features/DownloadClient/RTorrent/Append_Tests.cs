using Cleanuparr.Infrastructure.Features.DownloadClient.RTorrent;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient.RTorrent;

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
