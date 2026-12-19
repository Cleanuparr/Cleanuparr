using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Api.Features.Notifications.Contracts.Requests;

public record UpdateEmailProviderRequest : UpdateNotificationProviderRequestBase
{
    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 587;

    public EmailEncryption Encryption { get; init; } = EmailEncryption.Preferred;

    public string? Username { get; init; }

    public string? Password { get; init; }

    public string From { get; init; } = string.Empty;

    public List<string> To { get; init; } = [];
}
