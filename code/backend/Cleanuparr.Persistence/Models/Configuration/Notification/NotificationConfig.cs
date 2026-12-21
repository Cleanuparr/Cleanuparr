using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Persistence.Models.Configuration.Notification;

public sealed record NotificationConfig
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public Guid Id { get; init; } = Guid.NewGuid();
    
    [Required]
    [MaxLength(100)]
    public string Name { get; init; } = string.Empty;
    
    [Required]
    public NotificationProviderType Type { get; init; }
    
    public bool IsEnabled { get; init; } = true;

    public bool IncludeImages { get; init; } = true;
    
    public bool OnFailedImportStrike { get; init; }
    
    public bool OnStalledStrike { get; init; }
    
    public bool OnSlowStrike { get; init; }
    
    public bool OnQueueItemDeleted { get; init; }
    
    public bool OnDownloadCleaned { get; init; }
    
    public bool OnDownloadStopped { get; init; }
    
    public bool OnCategoryChanged { get; init; }

    public bool OnSearchTriggered { get; init; }

    public bool OnSearchItemGrabbed { get; init; }

    public bool OnForceImported { get; init; }

    public bool OnErroredStrike { get; init; }

    public bool OnSeekerCycleCompleted { get; init; }

    public bool OnOrphanedFileMoved { get; init; }

    public bool OnOrphanedFilePurged { get; init; }

    public bool OnArrUnreachable { get; init; }

    public bool OnDownloadClientUnreachable { get; init; }

    public bool OnUpdateAvailable { get; init; }

    public bool OnAppUpdated { get; init; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    
    public NotifiarrConfig? NotifiarrConfiguration { get; init; }
    
    public AppriseConfig? AppriseConfiguration { get; init; }
    
    public NtfyConfig? NtfyConfiguration { get; init; }

    public PushoverConfig? PushoverConfiguration { get; init; }

    public TelegramConfig? TelegramConfiguration { get; init; }

    public DiscordConfig? DiscordConfiguration { get; init; }

    public GotifyConfig? GotifyConfiguration { get; init; }

    public WebhookConfig? WebhookConfiguration { get; init; }

    public EmailConfig? EmailConfiguration { get; init; }

    [NotMapped]
    public bool IsConfigured => Type switch
    {
        NotificationProviderType.Notifiarr => NotifiarrConfiguration?.IsValid() == true,
        NotificationProviderType.Apprise => AppriseConfiguration?.IsValid() == true,
        NotificationProviderType.Ntfy => NtfyConfiguration?.IsValid() == true,
        NotificationProviderType.Pushover => PushoverConfiguration?.IsValid() == true,
        NotificationProviderType.Telegram => TelegramConfiguration?.IsValid() == true,
        NotificationProviderType.Discord => DiscordConfiguration?.IsValid() == true,
        NotificationProviderType.Gotify => GotifyConfiguration?.IsValid() == true,
        NotificationProviderType.Webhook => WebhookConfiguration?.IsValid() == true,
        NotificationProviderType.Email => EmailConfiguration?.IsValid() == true,
        _ => throw new ArgumentOutOfRangeException(nameof(Type), $"Invalid notification provider type {Type}")
    };
    
    [NotMapped]
    public bool HasAnyEventEnabled =>
        OnFailedImportStrike ||
        OnStalledStrike ||
        OnSlowStrike ||
        OnQueueItemDeleted ||
        OnDownloadCleaned ||
        OnDownloadStopped ||
        OnCategoryChanged ||
        OnSearchTriggered ||
        OnSearchItemGrabbed ||
        OnForceImported ||
        OnErroredStrike ||
        OnSeekerCycleCompleted ||
        OnOrphanedFileMoved ||
        OnOrphanedFilePurged ||
        OnArrUnreachable ||
        OnDownloadClientUnreachable ||
        OnUpdateAvailable ||
        OnAppUpdated;
}
