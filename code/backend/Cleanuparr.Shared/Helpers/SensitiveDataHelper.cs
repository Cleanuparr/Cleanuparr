using System;
using System.Globalization;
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
    /// Uses Contains (not Equals) to handle Apprise URLs like "discord://••••••••#1".
    /// </summary>
    public static bool IsPlaceholder(this string? value)
        => value is not null && value.Contains(Placeholder, StringComparison.Ordinal);

    /// <summary>
    /// Masks Apprise service URLs, keeping the scheme and adding each URL's position in the list.
    /// Input:  "discord://token slack://tokenA/tokenB"
    /// Output: "discord://••••••••#1 slack://••••••••#2"
    /// </summary>
    public static string? MaskAppriseUrls(string? serviceUrls)
    {
        if (string.IsNullOrWhiteSpace(serviceUrls))
        {
            return serviceUrls;
        }

        int position = 0;

        return AppriseUrlPattern().Replace(serviceUrls, match =>
        {
            position++;
            return $"{match.Groups[1].Value}://{Placeholder}#{position}";
        });
    }

    /// <summary>
    /// Replaces each URL masked by <see cref="MaskAppriseUrls"/> with the saved URL at its position.
    /// Returns false when a masked URL has no saved URL with the same scheme.
    /// </summary>
    public static bool TryRestoreAppriseUrls(string requestedUrls, string? savedUrls, out string? restoredUrls)
    {
        if (requestedUrls == Placeholder)
        {
            restoredUrls = savedUrls;
            return true;
        }

        MatchCollection saved = AppriseUrlPattern().Matches(savedUrls ?? string.Empty);

        restoredUrls = AppriseUrlPattern().Replace(requestedUrls, match =>
        {
            string maskPrefix = $"{match.Groups[1].Value}://{Placeholder}#";

            if (!match.Value.StartsWith(maskPrefix, StringComparison.Ordinal)
                || !int.TryParse(match.Value.AsSpan(maskPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int position)
                || position < 1
                || position > saved.Count
                || saved[position - 1].Groups[1].Value != match.Groups[1].Value)
            {
                return match.Value;
            }

            return saved[position - 1].Value;
        });

        return !restoredUrls.IsPlaceholder();
    }

    /// <summary>
    /// Replaces a secret and its URL-encoded form with a fixed mask.
    /// </summary>
    public static string MaskSecret(string text, string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return text;
        }

        string encoded = Uri.EscapeDataString(secret);
        string masked = text;
        if (!string.Equals(encoded, secret, StringComparison.Ordinal))
        {
            masked = masked.Replace(encoded, "***", StringComparison.OrdinalIgnoreCase);
        }

        return masked.Replace(secret, "***", StringComparison.OrdinalIgnoreCase);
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
    /// Masks only the password in a URL's userinfo, leaving the rest of the address unchanged.
    /// </summary>
    public static string? MaskUrlPassword(string? url)
    {
        if (string.IsNullOrEmpty(url) || !TryGetUrlPassword(url, out _, out int passwordStart, out int passwordEnd))
        {
            return url;
        }

        return string.Concat(url.AsSpan(0, passwordStart), Placeholder, url.AsSpan(passwordEnd));
    }

    /// <summary>
    /// Returns true when the URL carries a non-empty password in its userinfo.
    /// </summary>
    public static bool HasUrlPassword(string? url)
        => !string.IsNullOrEmpty(url) && TryGetUrlPassword(url, out _, out _, out _);

    /// <summary>
    /// Returns true when the URL carries the password placeholder in its userinfo.
    /// </summary>
    public static bool HasUrlPasswordPlaceholder(string? url)
        => !string.IsNullOrEmpty(url)
           && TryGetUrlPassword(url, out _, out int passwordStart, out int passwordEnd)
           && string.Equals(url[passwordStart..passwordEnd], Placeholder, StringComparison.Ordinal);

    /// <summary>
    /// Returns true when a placeholder password cannot be kept because the scheme, host, port or user changed.
    /// </summary>
    public static bool IsUrlPasswordRetainedForAnotherServer(string? requestedUrl, string? savedUrl)
    {
        if (string.IsNullOrEmpty(requestedUrl) || string.IsNullOrEmpty(savedUrl)
            || !HasUrlPassword(savedUrl)
            || !HasUrlPasswordPlaceholder(requestedUrl))
        {
            return false;
        }

        return !HasSameUrlAddressAndUser(savedUrl, requestedUrl);
    }

    /// <summary>
    /// Replaces a placeholder URL password with the stored raw password.
    /// </summary>
    public static string RestoreUrlPassword(string requestedUrl, string savedUrl)
    {
        if (!HasUrlPasswordPlaceholder(requestedUrl)
            || !TryGetUrlPassword(requestedUrl, out _, out int requestedStart, out int requestedEnd)
            || !TryGetUrlPassword(savedUrl, out _, out int savedStart, out int savedEnd))
        {
            return requestedUrl;
        }

        return string.Concat(
            requestedUrl.AsSpan(0, requestedStart),
            savedUrl.AsSpan(savedStart, savedEnd - savedStart),
            requestedUrl.AsSpan(requestedEnd));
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

    private static bool HasSameUrlAddressAndUser(string savedUrl, string requestedUrl)
    {
        if (!TryGetUrlPassword(savedUrl, out string savedUser, out _, out _)
            || !TryGetUrlPassword(requestedUrl, out string requestedUser, out _, out _))
        {
            return false;
        }

        if (!string.Equals(savedUser, requestedUser, StringComparison.Ordinal))
        {
            return false;
        }

        if (!Uri.TryCreate(savedUrl, UriKind.Absolute, out Uri? savedUri)
            || !Uri.TryCreate(requestedUrl, UriKind.Absolute, out Uri? requestedUri))
        {
            return false;
        }

        return string.Equals(savedUri.Scheme, requestedUri.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(savedUri.Host, requestedUri.Host, StringComparison.OrdinalIgnoreCase)
            && savedUri.Port == requestedUri.Port;
    }

    private static bool TryGetUrlPassword(string url, out string user, out int passwordStart, out int passwordEnd)
    {
        user = string.Empty;
        passwordStart = 0;
        passwordEnd = 0;

        int schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return false;
        }

        int authorityStart = schemeEnd + 3;
        int authorityEnd = url.IndexOfAny(['/', '?', '#'], authorityStart);
        if (authorityEnd < 0)
        {
            authorityEnd = url.Length;
        }

        int at = url.LastIndexOf('@', authorityEnd - 1);
        if (at < authorityStart)
        {
            return false;
        }

        int colon = url.IndexOf(':', authorityStart, at - authorityStart);
        user = colon < 0 ? url[authorityStart..at] : url[authorityStart..colon];
        if (colon < 0 || at <= colon + 1)
        {
            return false;
        }

        passwordStart = colon + 1;
        passwordEnd = at;
        return true;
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
