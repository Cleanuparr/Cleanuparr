using System;
using System.Text.RegularExpressions;

namespace Cleanuparr.Shared.Helpers;

/// <summary>
/// Helpers for sensitive data masking in API responses and request handling.
/// </summary>
public static partial class SensitiveDataHelper
{
    /// <summary>
    /// The placeholder string used to mask sensitive data in API responses.
    /// When this value is detected in an update request, the existing DB value is preserved.
    /// </summary>
    public const string Placeholder = "••••••••";

    /// <summary>
    /// Returns true if the given value contains the sensitive data placeholder.
    /// Uses Contains (not Equals) to handle Apprise URLs like "discord://••••••••".
    /// </summary>
    public static bool IsPlaceholder(this string? value)
        => value is not null && value.Contains(Placeholder, StringComparison.Ordinal);

    /// <summary>
    /// Masks Apprise service URLs by preserving only the scheme.
    /// Input:  "discord://token slack://tokenA/tokenB"
    /// Output: "discord://•••••••• slack://••••••••"
    /// </summary>
    public static string? MaskAppriseUrls(string? serviceUrls)
    {
        if (string.IsNullOrWhiteSpace(serviceUrls))
        {
            return serviceUrls;
        }

        return AppriseUrlPattern().Replace(serviceUrls, match =>
        {
            var scheme = match.Groups[1].Value;
            return $"{scheme}://{Placeholder}";
        });
    }

    /// <summary>
    /// Masks configured Apprise service addresses and any other URL in CLI output, keeping only each scheme.
    /// </summary>
    public static string MaskAppriseServiceAddresses(string? output, IEnumerable<string>? serviceAddresses)
    {
        if (string.IsNullOrEmpty(output))
        {
            return string.Empty;
        }

        string masked = output;

        if (serviceAddresses is not null)
        {
            string[] addresses = serviceAddresses
                .Where(address => !string.IsNullOrWhiteSpace(address))
                .Select(address => address.Trim())
                .OrderByDescending(address => address.Length)
                .ToArray();

            foreach (string address in addresses)
            {
                masked = masked.Replace(address, MaskServiceAddress(address), StringComparison.OrdinalIgnoreCase);
            }
        }

        return AppriseServiceAddressPattern().Replace(masked, match => $"{match.Groups[1].Value}://***");
    }

    /// <summary>
    /// Masks the value of each "Name: Value" header and keeps the name.
    /// Input:  "X-Api-Key: secret"
    /// Output: "X-Api-Key: ••••••••"
    /// </summary>
    public static List<string> MaskHeaderValues(IEnumerable<string> headers)
    {
        return headers
            .Select(header =>
            {
                int separator = header.IndexOf(':');
                return separator < 0 ? Placeholder : $"{header[..separator].TrimEnd()}: {Placeholder}";
            })
            .ToList();
    }

    /// <summary>
    /// Returns true when two server addresses differ in scheme, host or port.
    /// Path, query and trailing slash do not count as a change.
    /// </summary>
    public static bool HasServerAddressChanged(string? savedAddress, string? requestedAddress)
    {
        Uri? savedUri = TryParseAbsolute(savedAddress);
        Uri? requestedUri = TryParseAbsolute(requestedAddress);

        if (savedUri is null || requestedUri is null)
        {
            return !string.Equals(
                savedAddress?.Trim().TrimEnd('/'),
                requestedAddress?.Trim().TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
        }

        return HasServerAddressChanged(savedUri, requestedUri);
    }

    /// <summary>
    /// Returns true when two server addresses differ in scheme, host or port.
    /// </summary>
    public static bool HasServerAddressChanged(Uri? savedAddress, Uri? requestedAddress)
    {
        if (savedAddress is null || requestedAddress is null)
        {
            return savedAddress != requestedAddress;
        }

        if (!savedAddress.IsAbsoluteUri || !requestedAddress.IsAbsoluteUri)
        {
            return !string.Equals(
                savedAddress.ToString().TrimEnd('/'),
                requestedAddress.ToString().TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);
        }

        return !string.Equals(savedAddress.Scheme, requestedAddress.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(savedAddress.Host, requestedAddress.Host, StringComparison.OrdinalIgnoreCase)
            || savedAddress.Port != requestedAddress.Port;
    }

    /// <summary>
    /// Returns true when two server hosts differ or their ports differ.
    /// </summary>
    public static bool HasServerAddressChanged(
        string? savedHost,
        int savedPort,
        string? requestedHost,
        int requestedPort)
        => !string.Equals(savedHost?.Trim(), requestedHost?.Trim(), StringComparison.OrdinalIgnoreCase)
           || savedPort != requestedPort;

    /// <summary>
    /// Returns true when a request keeps a stored secret with a placeholder after the server address changed.
    /// </summary>
    public static bool IsSecretRetainedForAnotherServer(
        string? requestedSecret,
        string? savedSecret,
        string? savedAddress,
        string? requestedAddress)
        => !string.IsNullOrWhiteSpace(savedSecret)
           && requestedSecret.IsPlaceholder()
           && HasServerAddressChanged(savedAddress, requestedAddress);

    /// <summary>
    /// Returns true when a request keeps a stored secret with a placeholder after the server host or port changed.
    /// </summary>
    public static bool IsSecretRetainedForAnotherServer(
        string? requestedSecret,
        string? savedSecret,
        string? savedHost,
        int savedPort,
        string? requestedHost,
        int requestedPort)
        => !string.IsNullOrWhiteSpace(savedSecret)
           && requestedSecret.IsPlaceholder()
           && HasServerAddressChanged(savedHost, savedPort, requestedHost, requestedPort);

    /// <summary>
    /// Builds the error text used when a secret must be entered again after the server address changed.
    /// </summary>
    public static string ServerAddressChangedMessage(string fieldName)
        => $"Enter the {fieldName} again, because the server address changed";

    private static Uri? TryParseAbsolute(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri) ? uri : null;
    }

    private static string MaskServiceAddress(string address)
    {
        Match schemeMatch = AppriseSchemePattern().Match(address);
        return schemeMatch.Success ? $"{schemeMatch.Groups[1].Value}://***" : "***";
    }

    [GeneratedRegex(@"([a-zA-Z][a-zA-Z0-9+.\-]*)://\S+")]
    private static partial Regex AppriseUrlPattern();

    [GeneratedRegex(@"(?i)([a-z][a-z0-9+.\-]*)(?::\/\/|%3a%2f%2f)[^\s""'<>]+")]
    private static partial Regex AppriseServiceAddressPattern();

    [GeneratedRegex(@"(?i)^([a-z][a-z0-9+.\-]*)(?::\/\/|%3a%2f%2f)")]
    private static partial Regex AppriseSchemePattern();
}
