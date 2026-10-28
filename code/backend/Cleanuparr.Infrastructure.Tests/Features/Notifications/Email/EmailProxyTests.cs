using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Notifications.Email;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using MailKit.Security;
using MimeKit;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications.Email;

public class EmailProxyTests
{
    private static EmailPayload CreatePayload() => new()
    {
        Subject = "Strike received",
        TextBody = "plain body",
        HtmlBody = "<p>html body</p>"
    };

    private static EmailConfig CreateConfig(string from, params string[] to) => new()
    {
        Host = "smtp.example.com",
        From = from,
        To = [.. to]
    };

    [Fact]
    public void BuildMessage_ParsesFromAndRecipients()
    {
        EmailConfig config = CreateConfig("Cleanuparr <cleanuparr@example.com>", "admin@example.com", "Ops <ops@example.com>");

        MimeMessage message = EmailProxy.BuildMessage(CreatePayload(), config);

        message.From.Mailboxes.Single().Name.ShouldBe("Cleanuparr");
        message.From.Mailboxes.Single().Address.ShouldBe("cleanuparr@example.com");
        message.To.Mailboxes.Select(mailbox => mailbox.Address).ShouldBe(["admin@example.com", "ops@example.com"]);
        message.Subject.ShouldBe("Strike received");
    }

    [Fact]
    public void BuildMessage_BuildsMultipartAlternativeWithBothParts()
    {
        MimeMessage message = EmailProxy.BuildMessage(CreatePayload(), CreateConfig("cleanuparr@example.com", "admin@example.com"));

        Multipart body = message.Body.ShouldBeAssignableTo<Multipart>()!;
        body.ContentType.MimeType.ShouldBe("multipart/alternative");
        message.TextBody.ShouldBe("plain body");
        message.HtmlBody.ShouldBe("<p>html body</p>");
    }

    [Fact]
    public void BuildMessage_WithInvalidAddress_Throws()
    {
        Should.Throw<ParseException>(() =>
            EmailProxy.BuildMessage(CreatePayload(), CreateConfig("cleanuparr@example.com", "not an address")));
    }

    [Theory]
    [InlineData(EmailEncryption.Preferred, 465, SecureSocketOptions.Auto)]
    [InlineData(EmailEncryption.Preferred, 587, SecureSocketOptions.Auto)]
    [InlineData(EmailEncryption.Preferred, 25, SecureSocketOptions.Auto)]
    [InlineData(EmailEncryption.Always, 465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailEncryption.Always, 587, SecureSocketOptions.StartTls)]
    [InlineData(EmailEncryption.Always, 25, SecureSocketOptions.StartTls)]
    [InlineData(EmailEncryption.Never, 465, SecureSocketOptions.None)]
    [InlineData(EmailEncryption.Never, 587, SecureSocketOptions.None)]
    [InlineData(EmailEncryption.Never, 25, SecureSocketOptions.None)]
    public void MapEncryption_FollowsTheSonarrMapping(EmailEncryption encryption, int port, SecureSocketOptions expected)
    {
        EmailProxy.MapEncryption(encryption, port).ShouldBe(expected);
    }

    [Fact]
    public void MapEncryption_UndefinedValue_Throws()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => EmailProxy.MapEncryption((EmailEncryption)99, 587));
    }
}
