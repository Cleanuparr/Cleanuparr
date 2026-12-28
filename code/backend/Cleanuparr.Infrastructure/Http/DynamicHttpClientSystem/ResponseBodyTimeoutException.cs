using System.Globalization;

namespace Cleanuparr.Infrastructure.Http.DynamicHttpClientSystem;

/// <summary>
/// Thrown when a response body stops sending data for longer than the configured HTTP timeout.
/// </summary>
public sealed class ResponseBodyTimeoutException : HttpRequestException
{
    /// <summary>
    /// Creates the exception for the timeout that elapsed.
    /// </summary>
    /// <param name="timeout">The silence window that passed before the read failed.</param>
    public ResponseBodyTimeoutException(TimeSpan timeout)
        : base($"no data received for {FormatSeconds(timeout)} seconds", null, null)
    {
        Timeout = timeout;
    }

    /// <summary>
    /// How long the response body sent nothing before the read failed.
    /// </summary>
    public TimeSpan Timeout { get; }

    private static string FormatSeconds(TimeSpan timeout) =>
        timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
