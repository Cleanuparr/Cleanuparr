namespace Cleanuparr.Shared.Attributes;

/// <summary>
/// Defines how sensitive data should be masked in API responses.
/// </summary>
public enum SensitiveDataType
{
    /// <summary>
    /// Full mask: replaces the entire value with bullets (••••••••).
    /// Use for passwords, API keys, tokens, webhook URLs.
    /// </summary>
    Full,

    /// <summary>
    /// Apprise URL mask: shows the scheme and a fingerprint of each service URL (discord://••••••••#3f9a01c7).
    /// Use for Apprise service URL strings that contain multiple notification service URLs.
    /// </summary>
    AppriseUrl,

    /// <summary>
    /// Header value mask: keeps each header name and hides its value ("X-Api-Key: ••••••••").
    /// Use for a list of "Name: Value" header strings.
    /// </summary>
    HeaderValues,

    /// <summary>
    /// URL password mask: keeps user, scheme, host, port, path and query and hides only the password
    /// in the URL userinfo ("http://user:••••••••@host").
    /// </summary>
    UrlPassword,
}
