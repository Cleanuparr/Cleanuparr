using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.RegularExpressions;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Shared.Attributes;

namespace Cleanuparr.Persistence.Models.Configuration.Notification;

public sealed record DiscordConfig : IConfig
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; init; } = Guid.NewGuid();

    [Required]
    public Guid NotificationConfigId { get; init; }

    [ForeignKey(nameof(NotificationConfigId))]
    public NotificationConfig NotificationConfig { get; init; } = null!;

    [Required]
    [MaxLength(500)]
    [SensitiveData]
    public string WebhookUrl { get; init; } = string.Empty;

    [MaxLength(80)]
    public string Username { get; init; } = string.Empty;

    [MaxLength(500)]
    public string AvatarUrl { get; init; } = string.Empty;

    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(WebhookUrl);
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(WebhookUrl))
        {
            throw new CustomValidationException("Discord webhook URL is required");
        }

        if (!IsValidWebhookUrl())
        {
            throw new CustomValidationException("Webhook URL must be a valid Discord or Fluxer webhook URL");
        }

        if (!string.IsNullOrWhiteSpace(AvatarUrl) &&
            !Uri.TryCreate(AvatarUrl, UriKind.Absolute, out Uri? _))
        {
            throw new CustomValidationException("Avatar URL must be a valid URL");
        }
    }

    private bool IsValidWebhookUrl()
    {
        if (!Uri.TryCreate(WebhookUrl, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (uri.Host is "discord.com" or "discordapp.com")
        {
            return WebhookUrl.StartsWith($"https://{uri.Host}/api/webhooks/", StringComparison.OrdinalIgnoreCase);
        }

        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
               Regex.IsMatch(uri.AbsolutePath, "/webhooks/[^/]+/[^/]+/?$", RegexOptions.IgnoreCase);
    }
}
