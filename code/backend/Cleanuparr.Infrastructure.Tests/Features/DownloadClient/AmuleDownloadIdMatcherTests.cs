using System.Security.Cryptography;
using System.Text;
using Cleanuparr.Infrastructure.Features.DownloadClient.Amule;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.DownloadClient;

public class AmuleDownloadIdMatcherTests
{
    private const string Hash = "5B1B97AEFE77A46998F2332E63DE076E";

    private static string Sha1Of(string hash) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(hash.ToLowerInvariant())));

    [Fact]
    public void IsMatch_RawHash_Matches()
    {
        AmuleDownloadIdMatcher.IsMatch(Hash, Hash).ShouldBeTrue();
    }

    [Fact]
    public void IsMatch_HashWithBridgeSuffix_Matches()
    {
        AmuleDownloadIdMatcher.IsMatch(Hash + "00000000", Hash).ShouldBeTrue();
    }

    [Fact]
    public void IsMatch_Sha1OfLowercasedHash_Matches()
    {
        AmuleDownloadIdMatcher.IsMatch(Sha1Of(Hash), Hash).ShouldBeTrue();
    }

    [Theory]
    [InlineData("lower")]
    [InlineData("upper")]
    public void IsMatch_IgnoresLetterCaseOfEveryForm(string casing)
    {
        string Apply(string value) => casing == "lower" ? value.ToLowerInvariant() : value.ToUpperInvariant();

        AmuleDownloadIdMatcher.IsMatch(Apply(Hash), Hash).ShouldBeTrue();
        AmuleDownloadIdMatcher.IsMatch(Apply(Hash + "00000000"), Hash).ShouldBeTrue();
        AmuleDownloadIdMatcher.IsMatch(Apply(Sha1Of(Hash)), Hash).ShouldBeTrue();
        AmuleDownloadIdMatcher.IsMatch(Apply(Sha1Of(Hash)), Hash.ToLowerInvariant()).ShouldBeTrue();
    }

    [Fact]
    public void IsMatch_OtherHash_DoesNotMatch()
    {
        AmuleDownloadIdMatcher.IsMatch("0123456789ABCDEF0123456789ABCDEF", Hash).ShouldBeFalse();
    }

    [Fact]
    public void IsMatch_WrongSuffix_DoesNotMatch()
    {
        AmuleDownloadIdMatcher.IsMatch(Hash + "00000001", Hash).ShouldBeFalse();
    }

    [Theory]
    [InlineData("", Hash)]
    [InlineData(Hash, "")]
    public void IsMatch_EmptyValue_DoesNotMatch(string requestedId, string hash)
    {
        AmuleDownloadIdMatcher.IsMatch(requestedId, hash).ShouldBeFalse();
    }
}
