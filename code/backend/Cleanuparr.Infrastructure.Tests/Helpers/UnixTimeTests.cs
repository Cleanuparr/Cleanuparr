using Cleanuparr.Domain.Helpers;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Helpers;

public class UnixTimeTests
{
    [Fact]
    public void FromUnixTimeSecondsOrNull_ValidSeconds_ReturnsTheInstant()
    {
        UnixTime.FromUnixTimeSecondsOrNull(1_700_000_000).ShouldBe(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
    }

    [Fact]
    public void FromUnixTimeSecondsOrNull_MaxSeconds_ReturnsTheInstant()
    {
        UnixTime.FromUnixTimeSecondsOrNull(253402300799).ShouldBe(DateTimeOffset.FromUnixTimeSeconds(253402300799));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(-62_135_596_801L)]
    [InlineData(253_402_300_800L)]
    [InlineData(1_700_000_000_000L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void FromUnixTimeSecondsOrNull_UnknownValue_ReturnsNull(long? value)
    {
        UnixTime.FromUnixTimeSecondsOrNull(value).ShouldBeNull();
    }
}
