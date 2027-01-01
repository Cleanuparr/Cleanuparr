using Cleanuparr.Api.Common;
using Cleanuparr.Api.Features.Notifications.Contracts.Requests;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Cleanuparr.Shared.Helpers;

namespace Cleanuparr.Api.Features.Notifications.Descriptors;

/// <summary>
/// One <see cref="NotificationProviderDescriptor"/> per <see cref="NotificationProviderType"/>.
/// </summary>
public sealed class NotificationProviderDescriptorRegistry : INotificationProviderDescriptorRegistry
{
    /// <inheritdoc/>
    public NotificationProviderDescriptor GetDescriptor(NotificationProviderType type) =>
        type switch
        {
            NotificationProviderType.Notifiarr => NotifiarrDescriptor,
            NotificationProviderType.Apprise => AppriseDescriptor,
            NotificationProviderType.Ntfy => NtfyDescriptor,
            NotificationProviderType.Pushover => PushoverDescriptor,
            NotificationProviderType.Telegram => TelegramDescriptor,
            NotificationProviderType.Discord => DiscordDescriptor,
            NotificationProviderType.Gotify => GotifyDescriptor,
            NotificationProviderType.Webhook => WebhookDescriptor,
            NotificationProviderType.Email => EmailDescriptor,
            _ => throw new NotSupportedException($"Provider type {type} is not supported")
        };

    private static readonly NotificationProviderDescriptor NotifiarrDescriptor = new()
    {
        Type = NotificationProviderType.Notifiarr,
        ConfigType = typeof(NotifiarrConfig),
        CreateRequestType = typeof(CreateNotifiarrProviderRequest),
        UpdateRequestType = typeof(UpdateNotifiarrProviderRequest),
        TestRequestType = typeof(TestNotifiarrProviderRequest),
        BuildConfig = request =>
        {
            CreateNotifiarrProviderRequest typedRequest = (CreateNotifiarrProviderRequest)request;
            return new NotifiarrConfig
            {
                ApiKey = typedRequest.ApiKey,
                ChannelId = typedRequest.ChannelId
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateNotifiarrProviderRequest typedRequest = (UpdateNotifiarrProviderRequest)request;
            NotifiarrConfig? existingConfig = (NotifiarrConfig?)existing;
            NotifiarrConfig config = new()
            {
                ApiKey = typedRequest.ApiKey.IsPlaceholder() ? existingConfig!.ApiKey : typedRequest.ApiKey,
                ChannelId = typedRequest.ChannelId
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestNotifiarrProviderRequest typedRequest = (TestNotifiarrProviderRequest)request;
            NotifiarrConfig? existingConfig = (NotifiarrConfig?)existing;
            return new NotifiarrConfig
            {
                ApiKey = typedRequest.ApiKey.IsPlaceholder() ? existingConfig!.ApiKey : typedRequest.ApiKey,
                ChannelId = typedRequest.ChannelId
            };
        },
        GetConfig = provider => provider.NotifiarrConfiguration,
        WithConfig = (provider, config) => provider with { NotifiarrConfiguration = (NotifiarrConfig)config },
        ValidateServerChange = (_, _) => { },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(NotifiarrConfig.ApiKey),
                PlaceholderErrorMessage = "API key cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor AppriseDescriptor = new()
    {
        Type = NotificationProviderType.Apprise,
        ConfigType = typeof(AppriseConfig),
        CreateRequestType = typeof(CreateAppriseProviderRequest),
        UpdateRequestType = typeof(UpdateAppriseProviderRequest),
        TestRequestType = typeof(TestAppriseProviderRequest),
        BuildConfig = request =>
        {
            CreateAppriseProviderRequest typedRequest = (CreateAppriseProviderRequest)request;
            return new AppriseConfig
            {
                Mode = typedRequest.Mode,
                Url = typedRequest.Url,
                Key = typedRequest.Key,
                Tags = typedRequest.Tags,
                ServiceUrls = typedRequest.ServiceUrls
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateAppriseProviderRequest typedRequest = (UpdateAppriseProviderRequest)request;
            AppriseConfig? existingConfig = (AppriseConfig?)existing;
            AppriseConfig config = new()
            {
                Mode = typedRequest.Mode,
                Url = ResolveAppriseUrl(typedRequest.Url, existingConfig),
                Key = typedRequest.Key.IsPlaceholder() ? existingConfig!.Key : typedRequest.Key,
                Tags = typedRequest.Tags,
                ServiceUrls = ResolveAppriseServiceUrls(typedRequest.ServiceUrls, existingConfig)
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestAppriseProviderRequest typedRequest = (TestAppriseProviderRequest)request;
            AppriseConfig? existingConfig = (AppriseConfig?)existing;
            return new AppriseConfig
            {
                Mode = typedRequest.Mode,
                Url = ResolveAppriseUrl(typedRequest.Url, existingConfig),
                Key = typedRequest.Key.IsPlaceholder() ? existingConfig!.Key : typedRequest.Key,
                Tags = typedRequest.Tags,
                ServiceUrls = ResolveAppriseServiceUrls(typedRequest.ServiceUrls, existingConfig)
            };
        },
        GetConfig = provider => provider.AppriseConfiguration,
        WithConfig = (provider, config) => provider with { AppriseConfiguration = (AppriseConfig)config },
        ValidateServerChange = (request, existing) =>
        {
            AppriseConfig? existingConfig = (AppriseConfig?)existing;
            switch (request)
            {
                case UpdateAppriseProviderRequest update:
                    ValidateAppriseServerChange(existingConfig, update.Url, update.Key);
                    break;
                case TestAppriseProviderRequest test:
                    ValidateAppriseServerChange(existingConfig, test.Url, test.Key);
                    break;
            }
        },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(AppriseConfig.Key),
                PlaceholderErrorMessage = "Key cannot be a placeholder value"
            },
            new NotificationProviderSensitiveField
            {
                Name = nameof(AppriseConfig.ServiceUrls),
                PlaceholderErrorMessage = "Service URLs cannot be a placeholder value"
            },
            new NotificationProviderSensitiveField
            {
                Name = nameof(AppriseConfig.Url),
                PlaceholderErrorMessage = "URL cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor NtfyDescriptor = new()
    {
        Type = NotificationProviderType.Ntfy,
        ConfigType = typeof(NtfyConfig),
        CreateRequestType = typeof(CreateNtfyProviderRequest),
        UpdateRequestType = typeof(UpdateNtfyProviderRequest),
        TestRequestType = typeof(TestNtfyProviderRequest),
        BuildConfig = request =>
        {
            CreateNtfyProviderRequest typedRequest = (CreateNtfyProviderRequest)request;
            return new NtfyConfig
            {
                ServerUrl = typedRequest.ServerUrl,
                Topics = typedRequest.Topics,
                AuthenticationType = typedRequest.AuthenticationType,
                Username = typedRequest.Username,
                Password = typedRequest.Password,
                AccessToken = typedRequest.AccessToken,
                Priority = typedRequest.Priority,
                Tags = typedRequest.Tags
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateNtfyProviderRequest typedRequest = (UpdateNtfyProviderRequest)request;
            NtfyConfig? existingConfig = (NtfyConfig?)existing;
            NtfyConfig config = new()
            {
                ServerUrl = typedRequest.ServerUrl,
                Topics = typedRequest.Topics,
                AuthenticationType = typedRequest.AuthenticationType,
                Username = typedRequest.Username,
                Password = typedRequest.Password.IsPlaceholder() ? existingConfig!.Password : typedRequest.Password,
                AccessToken = typedRequest.AccessToken.IsPlaceholder() ? existingConfig!.AccessToken : typedRequest.AccessToken,
                Priority = typedRequest.Priority,
                Tags = typedRequest.Tags
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestNtfyProviderRequest typedRequest = (TestNtfyProviderRequest)request;
            NtfyConfig? existingConfig = (NtfyConfig?)existing;
            return new NtfyConfig
            {
                ServerUrl = typedRequest.ServerUrl,
                Topics = typedRequest.Topics,
                AuthenticationType = typedRequest.AuthenticationType,
                Username = typedRequest.Username,
                Password = typedRequest.Password.IsPlaceholder() ? existingConfig!.Password : typedRequest.Password,
                AccessToken = typedRequest.AccessToken.IsPlaceholder() ? existingConfig!.AccessToken : typedRequest.AccessToken,
                Priority = typedRequest.Priority,
                Tags = typedRequest.Tags
            };
        },
        GetConfig = provider => provider.NtfyConfiguration,
        WithConfig = (provider, config) => provider with { NtfyConfiguration = (NtfyConfig)config },
        ValidateServerChange = (request, existing) =>
        {
            NtfyConfig? existingConfig = (NtfyConfig?)existing;
            switch (request)
            {
                case UpdateNtfyProviderRequest update:
                    ValidateNtfyServerChange(existingConfig, update.ServerUrl, update.Password, update.AccessToken);
                    break;
                case TestNtfyProviderRequest test:
                    ValidateNtfyServerChange(existingConfig, test.ServerUrl, test.Password, test.AccessToken);
                    break;
            }
        },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(NtfyConfig.Password),
                PlaceholderErrorMessage = "Password cannot be a placeholder value"
            },
            new NotificationProviderSensitiveField
            {
                Name = nameof(NtfyConfig.AccessToken),
                PlaceholderErrorMessage = "Access token cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor PushoverDescriptor = new()
    {
        Type = NotificationProviderType.Pushover,
        ConfigType = typeof(PushoverConfig),
        CreateRequestType = typeof(CreatePushoverProviderRequest),
        UpdateRequestType = typeof(UpdatePushoverProviderRequest),
        TestRequestType = typeof(TestPushoverProviderRequest),
        BuildConfig = request =>
        {
            CreatePushoverProviderRequest typedRequest = (CreatePushoverProviderRequest)request;
            return new PushoverConfig
            {
                ApiToken = typedRequest.ApiToken,
                UserKey = typedRequest.UserKey,
                Devices = typedRequest.Devices,
                Priority = typedRequest.Priority,
                Sound = typedRequest.Sound,
                Retry = typedRequest.Retry,
                Expire = typedRequest.Expire,
                Tags = typedRequest.Tags
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdatePushoverProviderRequest typedRequest = (UpdatePushoverProviderRequest)request;
            PushoverConfig? existingConfig = (PushoverConfig?)existing;
            PushoverConfig config = new()
            {
                ApiToken = typedRequest.ApiToken.IsPlaceholder() ? existingConfig!.ApiToken : typedRequest.ApiToken,
                UserKey = typedRequest.UserKey.IsPlaceholder() ? existingConfig!.UserKey : typedRequest.UserKey,
                Devices = typedRequest.Devices,
                Priority = typedRequest.Priority,
                Sound = typedRequest.Sound,
                Retry = typedRequest.Retry,
                Expire = typedRequest.Expire,
                Tags = typedRequest.Tags
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestPushoverProviderRequest typedRequest = (TestPushoverProviderRequest)request;
            PushoverConfig? existingConfig = (PushoverConfig?)existing;
            return new PushoverConfig
            {
                ApiToken = typedRequest.ApiToken.IsPlaceholder() ? existingConfig!.ApiToken : typedRequest.ApiToken,
                UserKey = typedRequest.UserKey.IsPlaceholder() ? existingConfig!.UserKey : typedRequest.UserKey,
                Devices = typedRequest.Devices,
                Priority = typedRequest.Priority,
                Sound = typedRequest.Sound,
                Retry = typedRequest.Retry,
                Expire = typedRequest.Expire,
                Tags = typedRequest.Tags
            };
        },
        GetConfig = provider => provider.PushoverConfiguration,
        WithConfig = (provider, config) => provider with { PushoverConfiguration = (PushoverConfig)config },
        ValidateServerChange = (_, _) => { },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(PushoverConfig.ApiToken),
                PlaceholderErrorMessage = "API token cannot be a placeholder value"
            },
            new NotificationProviderSensitiveField
            {
                Name = nameof(PushoverConfig.UserKey),
                PlaceholderErrorMessage = "User key cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor TelegramDescriptor = new()
    {
        Type = NotificationProviderType.Telegram,
        ConfigType = typeof(TelegramConfig),
        CreateRequestType = typeof(CreateTelegramProviderRequest),
        UpdateRequestType = typeof(UpdateTelegramProviderRequest),
        TestRequestType = typeof(TestTelegramProviderRequest),
        BuildConfig = request =>
        {
            CreateTelegramProviderRequest typedRequest = (CreateTelegramProviderRequest)request;
            return new TelegramConfig
            {
                BotToken = typedRequest.BotToken,
                ChatId = typedRequest.ChatId,
                TopicId = typedRequest.TopicId,
                SendSilently = typedRequest.SendSilently
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateTelegramProviderRequest typedRequest = (UpdateTelegramProviderRequest)request;
            TelegramConfig? existingConfig = (TelegramConfig?)existing;
            TelegramConfig config = new()
            {
                BotToken = typedRequest.BotToken.IsPlaceholder() ? existingConfig!.BotToken : typedRequest.BotToken,
                ChatId = typedRequest.ChatId,
                TopicId = typedRequest.TopicId,
                SendSilently = typedRequest.SendSilently
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestTelegramProviderRequest typedRequest = (TestTelegramProviderRequest)request;
            TelegramConfig? existingConfig = (TelegramConfig?)existing;
            return new TelegramConfig
            {
                BotToken = typedRequest.BotToken.IsPlaceholder() ? existingConfig!.BotToken : typedRequest.BotToken,
                ChatId = typedRequest.ChatId,
                TopicId = typedRequest.TopicId,
                SendSilently = typedRequest.SendSilently
            };
        },
        GetConfig = provider => provider.TelegramConfiguration,
        WithConfig = (provider, config) => provider with { TelegramConfiguration = (TelegramConfig)config },
        ValidateServerChange = (_, _) => { },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(TelegramConfig.BotToken),
                PlaceholderErrorMessage = "Bot token cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor DiscordDescriptor = new()
    {
        Type = NotificationProviderType.Discord,
        ConfigType = typeof(DiscordConfig),
        CreateRequestType = typeof(CreateDiscordProviderRequest),
        UpdateRequestType = typeof(UpdateDiscordProviderRequest),
        TestRequestType = typeof(TestDiscordProviderRequest),
        BuildConfig = request =>
        {
            CreateDiscordProviderRequest typedRequest = (CreateDiscordProviderRequest)request;
            return new DiscordConfig
            {
                WebhookUrl = typedRequest.WebhookUrl,
                Username = typedRequest.Username,
                AvatarUrl = typedRequest.AvatarUrl
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateDiscordProviderRequest typedRequest = (UpdateDiscordProviderRequest)request;
            DiscordConfig? existingConfig = (DiscordConfig?)existing;
            DiscordConfig config = new()
            {
                WebhookUrl = typedRequest.WebhookUrl.IsPlaceholder() ? existingConfig!.WebhookUrl : typedRequest.WebhookUrl,
                Username = typedRequest.Username,
                AvatarUrl = typedRequest.AvatarUrl
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestDiscordProviderRequest typedRequest = (TestDiscordProviderRequest)request;
            DiscordConfig? existingConfig = (DiscordConfig?)existing;
            return new DiscordConfig
            {
                WebhookUrl = typedRequest.WebhookUrl.IsPlaceholder() ? existingConfig!.WebhookUrl : typedRequest.WebhookUrl,
                Username = typedRequest.Username,
                AvatarUrl = typedRequest.AvatarUrl
            };
        },
        GetConfig = provider => provider.DiscordConfiguration,
        WithConfig = (provider, config) => provider with { DiscordConfiguration = (DiscordConfig)config },
        ValidateServerChange = (_, _) => { },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(DiscordConfig.WebhookUrl),
                PlaceholderErrorMessage = "Webhook URL cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor GotifyDescriptor = new()
    {
        Type = NotificationProviderType.Gotify,
        ConfigType = typeof(GotifyConfig),
        CreateRequestType = typeof(CreateGotifyProviderRequest),
        UpdateRequestType = typeof(UpdateGotifyProviderRequest),
        TestRequestType = typeof(TestGotifyProviderRequest),
        BuildConfig = request =>
        {
            CreateGotifyProviderRequest typedRequest = (CreateGotifyProviderRequest)request;
            return new GotifyConfig
            {
                ServerUrl = typedRequest.ServerUrl,
                ApplicationToken = typedRequest.ApplicationToken,
                Priority = typedRequest.Priority
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateGotifyProviderRequest typedRequest = (UpdateGotifyProviderRequest)request;
            GotifyConfig? existingConfig = (GotifyConfig?)existing;
            GotifyConfig config = new()
            {
                ServerUrl = typedRequest.ServerUrl,
                ApplicationToken = typedRequest.ApplicationToken.IsPlaceholder() ? existingConfig!.ApplicationToken : typedRequest.ApplicationToken,
                Priority = typedRequest.Priority
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestGotifyProviderRequest typedRequest = (TestGotifyProviderRequest)request;
            GotifyConfig? existingConfig = (GotifyConfig?)existing;
            return new GotifyConfig
            {
                ServerUrl = typedRequest.ServerUrl,
                ApplicationToken = typedRequest.ApplicationToken.IsPlaceholder() ? existingConfig!.ApplicationToken : typedRequest.ApplicationToken,
                Priority = typedRequest.Priority
            };
        },
        GetConfig = provider => provider.GotifyConfiguration,
        WithConfig = (provider, config) => provider with { GotifyConfiguration = (GotifyConfig)config },
        ValidateServerChange = (request, existing) =>
        {
            GotifyConfig? existingConfig = (GotifyConfig?)existing;
            switch (request)
            {
                case UpdateGotifyProviderRequest update:
                    ValidateGotifyServerChange(existingConfig, update.ServerUrl, update.ApplicationToken);
                    break;
                case TestGotifyProviderRequest test:
                    ValidateGotifyServerChange(existingConfig, test.ServerUrl, test.ApplicationToken);
                    break;
            }
        },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(GotifyConfig.ApplicationToken),
                PlaceholderErrorMessage = "Application token cannot be a placeholder value"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor WebhookDescriptor = new()
    {
        Type = NotificationProviderType.Webhook,
        ConfigType = typeof(WebhookConfig),
        CreateRequestType = typeof(CreateWebhookProviderRequest),
        UpdateRequestType = typeof(UpdateWebhookProviderRequest),
        TestRequestType = typeof(TestWebhookProviderRequest),
        BuildConfig = request =>
        {
            CreateWebhookProviderRequest typedRequest = (CreateWebhookProviderRequest)request;
            return new WebhookConfig
            {
                Url = typedRequest.Url,
                Method = typedRequest.Method,
                Headers = typedRequest.Headers
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateWebhookProviderRequest typedRequest = (UpdateWebhookProviderRequest)request;
            WebhookConfig? existingConfig = (WebhookConfig?)existing;
            WebhookConfig config = new()
            {
                Url = typedRequest.Url.IsPlaceholder() ? existingConfig!.Url : typedRequest.Url,
                Method = typedRequest.Method,
                Headers = MergeMaskedHeaders(typedRequest.Headers, existingConfig)
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestWebhookProviderRequest typedRequest = (TestWebhookProviderRequest)request;
            WebhookConfig? existingConfig = (WebhookConfig?)existing;
            return new WebhookConfig
            {
                Url = typedRequest.Url.IsPlaceholder() ? existingConfig!.Url : typedRequest.Url,
                Method = typedRequest.Method,
                Headers = MergeMaskedHeaders(typedRequest.Headers, existingConfig)
            };
        },
        GetConfig = provider => provider.WebhookConfiguration,
        WithConfig = (provider, config) => provider with { WebhookConfiguration = (WebhookConfig)config },
        ValidateServerChange = (request, existing) =>
        {
            WebhookConfig? existingConfig = (WebhookConfig?)existing;
            switch (request)
            {
                case UpdateWebhookProviderRequest update:
                    ValidateWebhookServerChange(existingConfig, update.Url, update.Headers);
                    break;
                case TestWebhookProviderRequest test:
                    ValidateWebhookServerChange(existingConfig, test.Url, test.Headers);
                    break;
            }
        },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(WebhookConfig.Url),
                PlaceholderErrorMessage = "Webhook URL cannot be a placeholder value"
            },
            new NotificationProviderSensitiveField
            {
                Name = nameof(WebhookConfig.Headers),
                PlaceholderErrorMessage = "Webhook header values cannot be placeholder values"
            }
        ]
    };

    private static readonly NotificationProviderDescriptor EmailDescriptor = new()
    {
        Type = NotificationProviderType.Email,
        ConfigType = typeof(EmailConfig),
        CreateRequestType = typeof(CreateEmailProviderRequest),
        UpdateRequestType = typeof(UpdateEmailProviderRequest),
        TestRequestType = typeof(TestEmailProviderRequest),
        BuildConfig = request =>
        {
            CreateEmailProviderRequest typedRequest = (CreateEmailProviderRequest)request;
            return new EmailConfig
            {
                Host = typedRequest.Host,
                Port = typedRequest.Port,
                Encryption = typedRequest.Encryption,
                Username = typedRequest.Username,
                Password = typedRequest.Password,
                From = typedRequest.From,
                To = typedRequest.To
            };
        },
        BuildUpdateConfig = (request, existing) =>
        {
            UpdateEmailProviderRequest typedRequest = (UpdateEmailProviderRequest)request;
            EmailConfig? existingConfig = (EmailConfig?)existing;
            EmailConfig config = new()
            {
                Host = typedRequest.Host,
                Port = typedRequest.Port,
                Encryption = typedRequest.Encryption,
                Username = typedRequest.Username,
                Password = typedRequest.Password.IsPlaceholder() ? existingConfig!.Password : typedRequest.Password,
                From = typedRequest.From,
                To = typedRequest.To
            };
            if (existingConfig != null)
            {
                config = config with { Id = existingConfig.Id };
            }
            return config;
        },
        BuildTestConfig = (request, existing) =>
        {
            TestEmailProviderRequest typedRequest = (TestEmailProviderRequest)request;
            EmailConfig? existingConfig = (EmailConfig?)existing;
            return new EmailConfig
            {
                Host = typedRequest.Host,
                Port = typedRequest.Port,
                Encryption = typedRequest.Encryption,
                Username = typedRequest.Username,
                Password = typedRequest.Password.IsPlaceholder() ? existingConfig!.Password : typedRequest.Password,
                From = typedRequest.From,
                To = typedRequest.To
            };
        },
        GetConfig = provider => provider.EmailConfiguration,
        WithConfig = (provider, config) => provider with { EmailConfiguration = (EmailConfig)config },
        ValidateServerChange = (request, existing) =>
        {
            EmailConfig? existingConfig = (EmailConfig?)existing;
            switch (request)
            {
                case UpdateEmailProviderRequest update:
                    ValidateEmailServerChange(existingConfig, update.Host, update.Port, update.Password);
                    break;
                case TestEmailProviderRequest test:
                    ValidateEmailServerChange(existingConfig, test.Host, test.Port, test.Password);
                    break;
            }
        },
        SensitiveFields =
        [
            new NotificationProviderSensitiveField
            {
                Name = nameof(EmailConfig.Password),
                PlaceholderErrorMessage = "Email password cannot be a placeholder value"
            }
        ]
    };

    private static void ValidateAppriseServerChange(
        AppriseConfig? existing,
        string url,
        string key)
    {
        ServerSecretGuard.EnsureUrlPasswordEntered(url, existing?.Url, "password");
        ServerSecretGuard.EnsureSecretEntered(key, existing?.Key, existing?.Url, url, "key");
    }

    private static string ResolveAppriseUrl(string requestedUrl, AppriseConfig? existing)
        => existing is null ? requestedUrl : SensitiveDataHelper.RestoreUrlPassword(requestedUrl, existing.Url);

    private static string? ResolveAppriseServiceUrls(string? requestedUrls, AppriseConfig? existing)
    {
        if (!requestedUrls.IsPlaceholder())
        {
            return requestedUrls;
        }

        if (!SensitiveDataHelper.TryRestoreAppriseUrls(requestedUrls!, existing?.ServiceUrls, out string? restoredUrls))
        {
            throw new CustomValidationException("A hidden service URL does not match the saved list. Reload the page and try again.");
        }

        return restoredUrls;
    }

    private static void ValidateNtfyServerChange(
        NtfyConfig? existing,
        string serverUrl,
        string password,
        string accessToken)
    {
        ServerSecretGuard.EnsureSecretEntered(
            password, existing?.Password, existing?.ServerUrl, serverUrl, "password");
        ServerSecretGuard.EnsureSecretEntered(
            accessToken, existing?.AccessToken, existing?.ServerUrl, serverUrl, "access token");
    }

    private static void ValidateGotifyServerChange(
        GotifyConfig? existing,
        string serverUrl,
        string applicationToken)
    {
        ServerSecretGuard.EnsureSecretEntered(
            applicationToken, existing?.ApplicationToken, existing?.ServerUrl, serverUrl, "application token");
    }

    private static void ValidateWebhookServerChange(
        WebhookConfig? existing,
        string url,
        List<string> headers)
    {
        ServerSecretGuard.EnsureWebhookHeaderValuesEntered(
            headers, existing?.Headers, existing?.Url, url, "webhook header values");
    }

    private static void ValidateEmailServerChange(
        EmailConfig? existing,
        string host,
        int port,
        string? password)
    {
        ServerSecretGuard.EnsureSecretEntered(
            password, existing?.Password, existing?.Host, existing?.Port ?? 0, host, port, "email password");
    }

    /// <summary>
    /// Replaces each masked header with the stored header of the same name.
    /// </summary>
    private static List<string> MergeMaskedHeaders(List<string> incoming, WebhookConfig? existing)
    {
        return incoming.Select(header =>
        {
            if (!header.IsPlaceholder() || !WebhookConfig.TrySplitHeader(header, out string name, out _))
            {
                return header;
            }

            string? stored = existing?.Headers.FirstOrDefault(candidate =>
                WebhookConfig.TrySplitHeader(candidate, out string storedName, out _) &&
                string.Equals(storedName, name, StringComparison.OrdinalIgnoreCase));

            return stored ?? throw new CustomValidationException($"Webhook header '{name}' has no stored value to keep");
        }).ToList();
    }
}
