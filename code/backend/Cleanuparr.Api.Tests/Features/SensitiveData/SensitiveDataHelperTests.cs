using System.Text.RegularExpressions;
using Cleanuparr.Shared.Helpers;
using Shouldly;

namespace Cleanuparr.Api.Tests.Features.SensitiveData;

public class SensitiveDataHelperTests
{
    [Fact]
    public void IsPlaceholder_WithPlaceholder_ReturnsTrue()
    {
        SensitiveDataHelper.Placeholder.IsPlaceholder().ShouldBeTrue();
    }

    [Fact]
    public void IsPlaceholder_WithAppriseStyledPlaceholder_ReturnsTrue()
    {
        $"discord://{SensitiveDataHelper.Placeholder}".IsPlaceholder().ShouldBeTrue();
    }

    [Fact]
    public void IsPlaceholder_WithNull_ReturnsFalse()
    {
        ((string?)null).IsPlaceholder().ShouldBeFalse();
    }

    [Fact]
    public void IsPlaceholder_WithEmptyString_ReturnsFalse()
    {
        "".IsPlaceholder().ShouldBeFalse();
    }

    [Fact]
    public void IsPlaceholder_WithRealValue_ReturnsFalse()
    {
        "my-secret-api-key-123".IsPlaceholder().ShouldBeFalse();
    }

    [Theory]
    [InlineData("discord://webhook_id/webhook_token", "discord")]
    [InlineData("slack://tokenA/tokenB/tokenC", "slack")]
    [InlineData("mailto://user:pass@gmail.com", "mailto")]
    [InlineData("json+http://user:pass@host/path", "json+http")]
    public void MaskAppriseUrls_SingleUrl_MasksCorrectly(string input, string scheme)
    {
        SensitiveDataHelper.MaskAppriseUrls(input).ShouldNotBeNull()
            .ShouldMatch($"^{Regex.Escape(scheme)}://••••••••#[0-9a-f]{{8}}$");
    }

    [Fact]
    public void MaskAppriseUrls_MultipleUrls_MasksAll()
    {
        var input = "discord://token1 slack://tokenA/tokenB";
        var result = SensitiveDataHelper.MaskAppriseUrls(input);

        result.ShouldNotBeNull().ShouldMatch("^discord://••••••••#[0-9a-f]{8} slack://••••••••#[0-9a-f]{8}$");
    }

    [Fact]
    public void MaskAppriseUrls_MultilineUrls_MasksAll()
    {
        var input = "discord://token1\ndiscord://token2";
        var result = SensitiveDataHelper.MaskAppriseUrls(input);

        result.ShouldNotBeNull().ShouldMatch("^discord://••••••••#[0-9a-f]{8}\ndiscord://••••••••#[0-9a-f]{8}$");
    }

    [Fact]
    public void MaskAppriseUrls_SameSchemeWithDifferentTokens_GivesEachUrlItsOwnMask()
    {
        string[] masks = SensitiveDataHelper.MaskAppriseUrls("discord://token1\ndiscord://token2")!.Split('\n');

        masks[0].ShouldNotBe(masks[1]);
        SensitiveDataHelper.MaskAppriseUrls("discord://token2").ShouldBe(masks[1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MaskAppriseUrls_EmptyOrNull_ReturnsAsIs(string? input)
    {
        SensitiveDataHelper.MaskAppriseUrls(input).ShouldBe(input);
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithOneAddress_MasksIt()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Could not load Discord URL: discord://webhook_id/secret_token",
            ["discord://webhook_id/secret_token"]);

        result.ShouldBe("Could not load Discord URL: discord://***");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithSeveralAddresses_MasksAll()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Failed discord://webhook_id/token one and slack://tokenA/tokenB",
            ["discord://webhook_id/token", "slack://tokenA/tokenB"]);

        result.ShouldBe("Failed discord://*** one and slack://***");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithPrefixedAddresses_MasksLongestFirst()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Failed secret-abcdef",
            ["secret-abc", "secret-abcdef"]);

        result.ShouldBe("Failed ***");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithEncodedAddress_MasksScheme()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Unparseable discord%3A%2F%2Fwebhook%2Fsecret%3Fq%3D1",
            ["discord://webhook/secret"]);

        result.ShouldBe("Unparseable discord://***");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithAddressWithoutScheme_BecomesStars()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Failed plain-secret",
            ["plain-secret"]);

        result.ShouldBe("Failed ***");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithOtherCaseAndQuotes_MasksAddress()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Failed \"Discord://WEBHOOK/SECRET\" and 'slack://TOKEN'",
            []);

        result.ShouldBe("Failed \"Discord://***\" and 'slack://***'");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithSpaces_KeepsSurroundingText()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "  Could not load Discord URL: discord://secret_token  try again  ",
            ["  discord://secret_token  "]);

        result.ShouldBe("  Could not load Discord URL: discord://***  try again  ");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithNoAddress_LeavesOutputUnchanged()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "You must specify at least one server URL",
            []);

        result.ShouldBe("You must specify at least one server URL");
    }

    [Fact]
    public void MaskAppriseServiceAddresses_WithoutConfiguredAddresses_MasksSchemeUrls()
    {
        string result = SensitiveDataHelper.MaskAppriseServiceAddresses(
            "Failed to reach https://example.com/path",
            []);

        result.ShouldBe("Failed to reach https://***");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MaskAppriseServiceAddresses_WithEmptyOutput_ReturnsEmpty(string? output)
    {
        SensitiveDataHelper.MaskAppriseServiceAddresses(output, ["discord://token"]).ShouldBe(string.Empty);
    }

    [Theory]
    [InlineData("apikey=secret-key", "secret-key", "apikey=***")]
    [InlineData("apikey=secret%2Bkey%2F1%3D", "secret+key/1=", "apikey=***")]
    [InlineData("plain secret-key and secret%2Bkey%2F1%3D", "secret+key/1=", "plain secret-key and ***")]
    public void MaskSecret_ReplacesPlainAndEncodedSecret(string text, string secret, string expected)
    {
        SensitiveDataHelper.MaskSecret(text, secret).ShouldBe(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MaskSecret_WithEmptySecret_ReturnsTextUnchanged(string? secret)
    {
        SensitiveDataHelper.MaskSecret("apikey=secret-key", secret).ShouldBe("apikey=secret-key");
    }

    [Theory]
    [InlineData("http://user:secret@host:8000/path?x=1", "http://user:••••••••@host:8000/path?x=1")]
    [InlineData("https://user:p%40ss%3Aword@host/base", "https://user:••••••••@host/base")]
    [InlineData("http://user:pa:ss@host/base", "http://user:••••••••@host/base")]
    [InlineData("http://host:8000/path", "http://host:8000/path")]
    [InlineData("http://user@host/path", "http://user@host/path")]
    [InlineData("http://user:@host/path", "http://user:@host/path")]
    public void MaskUrlPassword_MasksOnlyPassword(string url, string expected)
    {
        SensitiveDataHelper.MaskUrlPassword(url).ShouldBe(expected);
    }

    [Theory]
    [InlineData("http://user:••••••••@host:8000/new", "http://user:p%40ss%3Aword@host:8000/old", "http://user:p%40ss%3Aword@host:8000/new")]
    [InlineData("http://user:••••••••@host/new", "http://user:plain-secret@host/old", "http://user:plain-secret@host/new")]
    [InlineData("http://user:new-secret@host/new", "http://user:old-secret@host/old", "http://user:new-secret@host/new")]
    [InlineData("http://user@host/new", "http://user:old-secret@host/old", "http://user@host/new")]
    public void RestoreUrlPassword_ReplacesPlaceholderWithStoredRawPassword(string requested, string saved, string expected)
    {
        SensitiveDataHelper.RestoreUrlPassword(requested, saved).ShouldBe(expected);
    }

    [Theory]
    [InlineData("http://user:••••••••@host:8000/new", "http://user:secret@host:8000/old", false)]
    [InlineData("http://user:••••••••@other:8000/new", "http://user:secret@host:8000/old", true)]
    [InlineData("https://user:••••••••@host:8000/new", "http://user:secret@host:8000/old", true)]
    [InlineData("http://user:••••••••@host:9000/new", "http://user:secret@host:8000/old", true)]
    [InlineData("http://other:••••••••@host:8000/new", "http://user:secret@host:8000/old", true)]
    [InlineData("http://user:new-secret@host:8000/new", "http://user:secret@host:8000/old", false)]
    public void IsUrlPasswordRetainedForAnotherServer_ComparesSchemeHostPortAndUser(
        string requested,
        string saved,
        bool expected)
    {
        SensitiveDataHelper.IsUrlPasswordRetainedForAnotherServer(requested, saved).ShouldBe(expected);
    }

    [Theory]
    [InlineData("X-Api-Key: secret", "X-Api-Key: ••••••••")]
    [InlineData("Authorization:Bearer abc:def", "Authorization: ••••••••")]
    [InlineData("X-Empty:", "X-Empty: ••••••••")]
    [InlineData("no-colon-here", "••••••••")]
    public void MaskHeaderValues_KeepsNameAndHidesValue(string input, string expected)
    {
        SensitiveDataHelper.MaskHeaderValues([input]).ShouldBe([expected]);
    }

    [Theory]
    [InlineData("http://example.com", "https://example.com", true)]
    [InlineData("http://example.com", "http://other.example.com", true)]
    [InlineData("http://example.com:8080", "http://example.com:9090", true)]
    [InlineData("http://example.com", "http://EXAMPLE.COM", false)]
    [InlineData("http://example.com", "http://example.com:80", false)]
    [InlineData("https://example.com", "https://example.com:443", false)]
    [InlineData("http://example.com/a", "http://example.com/b", false)]
    [InlineData("http://example.com", "http://example.com/", false)]
    [InlineData("http://example.com/api?x=1", "http://example.com/other?x=2", false)]
    [InlineData("http://example.com", "http://other.example.com/••••••••", true)]
    [InlineData("https://example.com", "", true)]
    public void HasServerAddressChanged_ComparesSchemeHostAndPort(string saved, string requested, bool expected)
    {
        SensitiveDataHelper.HasServerAddressChanged(saved, requested).ShouldBe(expected);
    }

    [Theory]
    [InlineData("smtp.example.com", 587, "smtp.example.com", 587, false)]
    [InlineData("smtp.example.com", 587, "SMTP.EXAMPLE.COM", 587, false)]
    [InlineData("smtp.example.com", 587, "smtp.example.com", 465, true)]
    [InlineData("smtp.example.com", 587, "smtp.other.com", 587, true)]
    public void HasServerAddressChanged_ComparesHostAndPort(
        string savedHost,
        int savedPort,
        string requestedHost,
        int requestedPort,
        bool expected)
    {
        SensitiveDataHelper.HasServerAddressChanged(savedHost, savedPort, requestedHost, requestedPort)
            .ShouldBe(expected);
    }

    [Theory]
    [InlineData("••••••••", "saved", "http://saved", "http://other", true)]
    [InlineData("••••••••", "saved", "http://saved/a", "http://saved/b", false)]
    [InlineData("••••••••", "saved", "http://saved", "http://other/••••••••", true)]
    [InlineData("••••••••", null, "http://saved", "http://other", false)]
    [InlineData("••••••••", "", "http://saved", "http://other", false)]
    [InlineData("new-secret", "saved", "http://saved", "http://other", false)]
    public void IsSecretRetainedForAnotherServer_RequiresPlaceholderStoredSecretAndAddressChange(
        string requestedSecret,
        string? savedSecret,
        string savedAddress,
        string requestedAddress,
        bool expected)
    {
        SensitiveDataHelper.IsSecretRetainedForAnotherServer(
            requestedSecret, savedSecret, savedAddress, requestedAddress).ShouldBe(expected);
    }

    [Fact]
    public void ServerAddressChangedMessage_UsesFieldName()
    {
        SensitiveDataHelper.ServerAddressChangedMessage("API key")
            .ShouldBe("Enter the API key again, because the server address changed");
    }
}
