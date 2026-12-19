using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Notifications.Models;
using Cleanuparr.Shared.Helpers;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.Notifications;

public sealed class NotificationService
{
    private readonly ILogger<NotificationService> _logger;
    private readonly INotificationConfigurationService _configurationService;
    private readonly INotificationProviderFactory _providerFactory;
    private readonly TimeProvider _timeProvider;

    public NotificationService(
        ILogger<NotificationService> logger,
        INotificationConfigurationService configurationService,
        INotificationProviderFactory providerFactory,
        TimeProvider timeProvider)
    {
        _logger = logger;
        _configurationService = configurationService;
        _providerFactory = providerFactory;
        _timeProvider = timeProvider;
    }

    public async Task SendNotificationAsync(NotificationEventType eventType, NotificationContext context)
    {
        try
        {
            var providers = await _configurationService.GetProvidersForEventAsync(eventType);

            if (!providers.Any())
            {
                _logger.LogDebug("No providers configured for event type {EventType}", eventType);
                return;
            }

            var tasks = providers.Select(async providerConfig =>
            {
                try
                {
                    var provider = _providerFactory.CreateProvider(providerConfig);
                    await provider.SendNotificationAsync(ForProvider(context, providerConfig));
                    _logger.LogDebug("Notification sent successfully via {ProviderName}", provider.Name);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to send notification via provider {ProviderName}", providerConfig.Name);
                }
            });

            await Task.WhenAll(tasks);
            _logger.LogTrace("Notification sent to {Count} providers for event {EventType}", providers.Count, eventType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send notifications for event type {EventType}", eventType);
        }
    }

    public async Task SendTestNotificationAsync(NotificationProviderDto providerConfig)
    {
        NotificationContext testContext = new()
        {
            EventType = NotificationEventType.Test,
            Title = "Test Notification from Cleanuparr",
            Description = "This is a test notification to verify your configuration is working correctly.",
            Severity = EventSeverity.Information,
            Data = new Dictionary<string, string>
            {
                ["Test time"] = _timeProvider.GetUtcNow().ToString("o"),
                ["Provider type"] = providerConfig.Type.ToString(),
            },
            Image = new Uri(providerConfig.Type is NotificationProviderType.Apprise
                ? Constants.AppriseTestImageUrl
                : Constants.TestImageUrl)
        };

        try
        {
            var provider = _providerFactory.CreateProvider(providerConfig);
            await provider.SendNotificationAsync(ForProvider(testContext, providerConfig));
            _logger.LogInformation("Test notification sent successfully via {ProviderName}", providerConfig.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send test notification via {ProviderName}", providerConfig.Name);
            throw;
        }
    }

    private static NotificationContext ForProvider(NotificationContext context, NotificationProviderDto providerConfig)
    {
        return providerConfig.IncludeImages ? context : context with { Image = null };
    }
}
