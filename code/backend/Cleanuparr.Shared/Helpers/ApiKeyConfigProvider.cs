using System.Text.RegularExpressions;
using Cleanuparr.Shared.Configuration;
using Microsoft.Extensions.Configuration;

namespace Cleanuparr.Shared.Helpers;

/// <summary>
/// Resolves the API key set through <see cref="ConfigurationKeys.ApiKey"/>.
/// </summary>
public static partial class ApiKeyConfigProvider
{
    private static readonly string InvalidValueMessage =
        $"{ConfigurationKeys.ApiKey} must be a 64-character hex key or an absolute path to a file containing one.";

    /// <summary>
    /// The configured key in lowercase, or null when the setting is unset.
    /// </summary>
    public static string? ConfiguredKey { get; private set; }

    /// <summary>
    /// Resolves the key once and caches it in <see cref="ConfiguredKey"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The value is neither a valid key nor a path to one.</exception>
    public static void Initialize(IConfiguration configuration)
    {
        ConfiguredKey = Resolve(configuration[ConfigurationKeys.ApiKey]);
    }

    /// <summary>
    /// Turns a raw setting value into a lowercase key.
    /// </summary>
    /// <param name="raw">A 64-character hex key, or an absolute path to a file containing one.</param>
    /// <returns>The lowercase key, or null when <paramref name="raw"/> is null or blank.</returns>
    /// <exception cref="InvalidOperationException">The value is neither a valid key nor a path to one.</exception>
    public static string? Resolve(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string value = raw.Trim();

        if (KeyPattern().IsMatch(value))
        {
            return value.ToLowerInvariant();
        }

        if (!Path.IsPathFullyQualified(value))
        {
            throw new InvalidOperationException(InvalidValueMessage);
        }

        string contents;

        try
        {
            contents = File.ReadAllText(value).Trim();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{InvalidValueMessage} Could not read '{value}'.", exception);
        }

        if (!KeyPattern().IsMatch(contents))
        {
            throw new InvalidOperationException($"{InvalidValueMessage} The file '{value}' does not contain a valid key.");
        }

        return contents.ToLowerInvariant();
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex KeyPattern();
}
