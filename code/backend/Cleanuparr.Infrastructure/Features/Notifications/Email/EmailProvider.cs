using System.Net;
using System.Text;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Persistence.Models.Configuration.Notification;

namespace Cleanuparr.Infrastructure.Features.Notifications.Email;

public sealed class EmailProvider : NotificationProviderBase<EmailConfig>
{
    private readonly IEmailProxy _proxy;

    public EmailProvider(
        string name,
        NotificationProviderType type,
        EmailConfig config,
        IEmailProxy proxy)
        : base(name, type, config)
    {
        _proxy = proxy;
    }

    public override async Task SendNotificationAsync(NotificationContext context)
    {
        EmailPayload payload = BuildPayload(context);
        await _proxy.SendNotification(payload, Config);
    }

    private static EmailPayload BuildPayload(NotificationContext context)
    {
        return new EmailPayload
        {
            Subject = context.Title,
            TextBody = BuildText(context),
            HtmlBody = BuildHtml(context)
        };
    }

    private static string BuildText(NotificationContext context)
    {
        StringBuilder builder = new();

        if (!string.IsNullOrWhiteSpace(context.Title))
        {
            builder.AppendLine(context.Title.Trim());
            builder.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(context.Description))
        {
            builder.AppendLine(context.Description.Trim());
        }

        if (context.Data.Any())
        {
            builder.AppendLine();
            foreach ((string key, string value) in context.Data)
            {
                builder.AppendLine($"{key}: {value}");
            }
        }

        return builder.ToString().Trim();
    }

    private static string BuildHtml(NotificationContext context)
    {
        StringBuilder builder = new();

        if (!string.IsNullOrWhiteSpace(context.Title))
        {
            builder.AppendLine($"<h2>{HtmlEncode(context.Title.Trim())}</h2>");
        }

        if (!string.IsNullOrWhiteSpace(context.Description))
        {
            builder.AppendLine($"<p>{HtmlEncode(context.Description.Trim())}</p>");
        }

        if (context.Data.Any())
        {
            builder.AppendLine("<table>");
            foreach ((string key, string value) in context.Data)
            {
                builder.AppendLine($"<tr><td><strong>{HtmlEncode(key)}</strong></td><td>{HtmlEncode(value)}</td></tr>");
            }
            builder.AppendLine("</table>");
        }

        if (context.Image is not null)
        {
            builder.AppendLine($"<p><img src=\"{HtmlEncode(context.Image.ToString())}\" alt=\"\"></p>");
        }

        return builder.ToString().Trim();
    }

    private static string HtmlEncode(string value) => WebUtility.HtmlEncode(value);
}
