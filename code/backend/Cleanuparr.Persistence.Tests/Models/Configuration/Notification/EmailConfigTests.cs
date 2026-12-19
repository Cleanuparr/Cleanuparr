using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Shouldly;
using Xunit;

namespace Cleanuparr.Persistence.Tests.Models.Configuration.Notification;

public sealed class EmailConfigTests
{
    private static EmailConfig CreateConfig(
        string host = "smtp.example.com",
        int port = 587,
        string from = "cleanuparr@example.com",
        string? username = null,
        string? password = null,
        params string[] to)
    {
        return new EmailConfig
        {
            Host = host,
            Port = port,
            From = from,
            Username = username,
            Password = password,
            To = to.Length == 0 ? ["admin@example.com"] : [.. to]
        };
    }

    #region IsValid Tests

    [Fact]
    public void IsValid_WithHostFromAndRecipient_ReturnsTrue()
    {
        CreateConfig().IsValid().ShouldBeTrue();
    }

    [Theory]
    [InlineData("", "cleanuparr@example.com")]
    [InlineData("   ", "cleanuparr@example.com")]
    [InlineData("smtp.example.com", "")]
    [InlineData("smtp.example.com", "   ")]
    public void IsValid_WithBlankHostOrFrom_ReturnsFalse(string host, string from)
    {
        CreateConfig(host: host, from: from).IsValid().ShouldBeFalse();
    }

    [Fact]
    public void IsValid_WithoutRecipients_ReturnsFalse()
    {
        (CreateConfig() with { To = [] }).IsValid().ShouldBeFalse();
    }

    [Fact]
    public void IsValid_WithOnlyBlankRecipients_ReturnsFalse()
    {
        (CreateConfig() with { To = ["  "] }).IsValid().ShouldBeFalse();
    }

    #endregion

    #region Validate Tests

    [Fact]
    public void Validate_WithValidConfig_DoesNotThrow()
    {
        Should.NotThrow(() => CreateConfig(username: "user", password: "pass").Validate());
    }

    [Fact]
    public void Validate_WithBlankHost_ThrowsValidationException()
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() => CreateConfig(host: " ").Validate());

        exception.Message.ShouldBe("Email host is required");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Validate_WithPortOutOfRange_ThrowsValidationException(int port)
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() => CreateConfig(port: port).Validate());

        exception.Message.ShouldBe("Email port must be between 1 and 65535");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(465)]
    [InlineData(65535)]
    public void Validate_WithPortInRange_DoesNotThrow(int port)
    {
        Should.NotThrow(() => CreateConfig(port: port).Validate());
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("two@@example.com")]
    [InlineData("has space@example.com")]
    [InlineData("Name <broken>")]
    public void Validate_WithBadFrom_ThrowsValidationException(string from)
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() => CreateConfig(from: from).Validate());

        exception.Message.ShouldContain("sender");
    }

    [Theory]
    [InlineData("Cleanuparr <cleanuparr@example.com>")]
    [InlineData("cleanuparr@example.com")]
    public void Validate_WithPlainOrNamedFrom_DoesNotThrow(string from)
    {
        Should.NotThrow(() => CreateConfig(from: from).Validate());
    }

    [Fact]
    public void Validate_WithoutRecipients_ThrowsValidationException()
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() =>
            (CreateConfig() with { To = [] }).Validate());

        exception.Message.ShouldBe("At least one email recipient is required");
    }

    [Fact]
    public void Validate_WithBadRecipient_ThrowsValidationException()
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() =>
            CreateConfig(to: ["admin@example.com", "nope"]).Validate());

        exception.Message.ShouldContain("recipient 'nope'");
    }

    [Fact]
    public void Validate_WithDuplicateRecipients_ThrowsValidationException()
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() =>
            CreateConfig(to: ["admin@example.com", "ADMIN@example.com"]).Validate());

        exception.Message.ShouldContain("more than once");
    }

    [Fact]
    public void Validate_WithPasswordButNoUsername_ThrowsValidationException()
    {
        CustomValidationException exception = Should.Throw<CustomValidationException>(() =>
            CreateConfig(password: "secret").Validate());

        exception.Message.ShouldBe("Email password requires a username");
    }

    [Fact]
    public void Validate_WithUsernameButNoPassword_DoesNotThrow()
    {
        Should.NotThrow(() => CreateConfig(username: "user").Validate());
    }

    #endregion
}
