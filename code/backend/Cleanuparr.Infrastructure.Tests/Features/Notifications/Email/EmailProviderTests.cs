using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Notifications.Email;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications.Email;

public class EmailProviderTests
{
    private readonly IEmailProxy _proxy = Substitute.For<IEmailProxy>();
    private readonly EmailConfig _config = new()
    {
        Host = "smtp.example.com",
        From = "cleanuparr@example.com",
        To = ["admin@example.com"]
    };
    private readonly EmailProvider _provider;

    public EmailProviderTests()
    {
        _provider = new EmailProvider("TestEmail", NotificationProviderType.Email, _config, _proxy);
    }

    private async Task<EmailPayload> SendAsync(NotificationContext context)
    {
        await _provider.SendNotificationAsync(context);

        return (EmailPayload)_proxy.ReceivedCalls().Single().GetArguments()[0]!;
    }

    [Fact]
    public async Task SendNotificationAsync_UsesTheTitleAsSubject()
    {
        EmailPayload payload = await SendAsync(new NotificationContext { Title = "Strike received", Description = "d" });

        payload.Subject.ShouldBe("Strike received");
    }

    [Fact]
    public async Task SendNotificationAsync_PassesTheConfigToTheProxy()
    {
        await SendAsync(new NotificationContext { Title = "t", Description = "d" });

        EmailConfig config = (EmailConfig)_proxy.ReceivedCalls().Single().GetArguments()[1]!;
        config.ShouldBeSameAs(_config);
    }

    [Fact]
    public async Task SendNotificationAsync_BuildsTextBodyWithTitleDescriptionAndData()
    {
        NotificationContext context = new()
        {
            Title = "Strike received",
            Description = "A torrent stalled",
            Data = new Dictionary<string, string>
            {
                ["Strike count"] = "3",
                ["Instance type"] = "Sonarr"
            }
        };

        EmailPayload payload = await SendAsync(context);

        payload.TextBody.ShouldBe(
            "Strike received\n\nA torrent stalled\n\nStrike count: 3\nInstance type: Sonarr".ReplaceLineEndings());
    }

    [Fact]
    public async Task SendNotificationAsync_BuildsHtmlBodyWithDataTable()
    {
        NotificationContext context = new()
        {
            Title = "Strike received",
            Description = "A torrent stalled",
            Data = new Dictionary<string, string> { ["Strike count"] = "3" }
        };

        EmailPayload payload = await SendAsync(context);

        payload.HtmlBody.ShouldContain("<h2>Strike received</h2>");
        payload.HtmlBody.ShouldContain("<p>A torrent stalled</p>");
        payload.HtmlBody.ShouldContain("<table>");
        payload.HtmlBody.ShouldContain("<td><strong>Strike count</strong></td><td>3</td>");
    }

    [Fact]
    public async Task SendNotificationAsync_WithoutData_OmitsTheTable()
    {
        EmailPayload payload = await SendAsync(new NotificationContext { Title = "t", Description = "d" });

        payload.HtmlBody.ShouldNotContain("<table>");
    }

    [Fact]
    public async Task SendNotificationAsync_HtmlEncodesTitleDescriptionAndData()
    {
        NotificationContext context = new()
        {
            Title = "<b>title</b>",
            Description = "<i>desc</i>",
            Data = new Dictionary<string, string> { ["<k>"] = "<script>alert(1)</script>" }
        };

        EmailPayload payload = await SendAsync(context);

        payload.HtmlBody.ShouldNotContain("<script>");
        payload.HtmlBody.ShouldNotContain("<b>title</b>");
        payload.HtmlBody.ShouldNotContain("<i>desc</i>");
        payload.HtmlBody.ShouldContain("&lt;script&gt;alert(1)&lt;/script&gt;");
        payload.TextBody.ShouldContain("<script>alert(1)</script>");
    }

    [Fact]
    public async Task SendNotificationAsync_WithoutImage_OmitsTheImageTag()
    {
        EmailPayload payload = await SendAsync(new NotificationContext { Title = "t", Description = "d" });

        payload.HtmlBody.ShouldNotContain("<img");
    }

    [Fact]
    public async Task SendNotificationAsync_WithImage_AddsTheImageTagToHtmlOnly()
    {
        NotificationContext context = new()
        {
            Title = "t",
            Description = "d",
            Image = new Uri("https://example.com/poster.jpg")
        };

        EmailPayload payload = await SendAsync(context);

        payload.HtmlBody.ShouldContain("<img src=\"https://example.com/poster.jpg\"");
        payload.TextBody.ShouldNotContain("poster.jpg");
    }
}
