namespace Cleanuparr.Infrastructure.Features.Notifications.Email;

public sealed class EmailPayload
{
    public required string Subject { get; init; }

    public required string TextBody { get; init; }

    public required string HtmlBody { get; init; }
}
