using Cleanuparr.Domain.Exceptions;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using Cleanuparr.Shared.Helpers;

namespace Cleanuparr.Api.Common;

/// <summary>
/// Rejects a request that keeps a stored secret for a server address it was not entered for.
/// </summary>
public static class ServerSecretGuard
{
    /// <summary>
    /// Throws when the request sends a placeholder for a stored secret and the server address changed.
    /// </summary>
    public static void EnsureSecretEntered(
        string? requestedSecret,
        string? savedSecret,
        string? savedAddress,
        string? requestedAddress,
        string fieldName)
    {
        if (SensitiveDataHelper.IsSecretRetainedForAnotherServer(
                requestedSecret, savedSecret, savedAddress, requestedAddress))
        {
            throw new CustomValidationException(SensitiveDataHelper.ServerAddressChangedMessage(fieldName));
        }
    }

    /// <summary>
    /// Throws when the request sends a placeholder for a stored secret and the server host or port changed.
    /// </summary>
    public static void EnsureSecretEntered(
        string? requestedSecret,
        string? savedSecret,
        string? savedHost,
        int savedPort,
        string? requestedHost,
        int requestedPort,
        string fieldName)
    {
        if (SensitiveDataHelper.IsSecretRetainedForAnotherServer(
                requestedSecret, savedSecret, savedHost, savedPort, requestedHost, requestedPort))
        {
            throw new CustomValidationException(SensitiveDataHelper.ServerAddressChangedMessage(fieldName));
        }
    }

    /// <summary>
    /// Throws when the request keeps a stored URL password behind the placeholder for a changed address or user.
    /// </summary>
    public static void EnsureUrlPasswordEntered(
        string? requestedUrl,
        string? savedUrl,
        string fieldName)
    {
        if (!SensitiveDataHelper.HasUrlPasswordPlaceholder(requestedUrl))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(savedUrl) || !SensitiveDataHelper.HasUrlPassword(savedUrl))
        {
            throw new CustomValidationException("URL password cannot be a placeholder value");
        }

        if (SensitiveDataHelper.IsUrlPasswordRetainedForAnotherServer(requestedUrl, savedUrl))
        {
            throw new CustomValidationException(SensitiveDataHelper.ServerAddressChangedMessage(fieldName));
        }
    }

    /// <summary>
    /// Throws when masked webhook header values are kept for a changed webhook URL.
    /// A masked URL keeps the stored one, so it counts as unchanged.
    /// </summary>
    public static void EnsureWebhookHeaderValuesEntered(
        IEnumerable<string>? requestedHeaders,
        IEnumerable<string>? savedHeaders,
        string? savedAddress,
        string? requestedAddress,
        string fieldName)
    {
        if (requestedHeaders is null || savedHeaders is null ||
            requestedAddress.IsPlaceholder() ||
            !SensitiveDataHelper.HasServerAddressChanged(savedAddress, requestedAddress))
        {
            return;
        }

        foreach (string requestedHeader in requestedHeaders)
        {
            if (!requestedHeader.IsPlaceholder() ||
                !WebhookConfig.TrySplitHeader(requestedHeader, out string name, out _))
            {
                continue;
            }

            bool hasStoredValue = savedHeaders.Any(savedHeader =>
                WebhookConfig.TrySplitHeader(savedHeader, out string savedName, out string savedValue) &&
                string.Equals(savedName, name, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(savedValue));

            if (hasStoredValue)
            {
                throw new CustomValidationException(SensitiveDataHelper.ServerAddressChangedMessage(fieldName));
            }
        }
    }
}
