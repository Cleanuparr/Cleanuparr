namespace Cleanuparr.Domain.Helpers;

/// <summary>
/// Converts Unix timestamps that clients send.
/// </summary>
public static class UnixTime
{
    private const long MaxUnixSeconds = 253402300799;

    /// <summary>
    /// Returns the instant for a positive Unix time in seconds, or <see langword="null"/> when the value cannot be a date.
    /// Millisecond timestamps and values outside the representable range are unknown.
    /// </summary>
    /// <param name="unixSeconds">Unix timestamp in seconds from the client.</param>
    /// <returns>The UTC instant, or <see langword="null"/> when the value is unknown.</returns>
    public static DateTimeOffset? FromUnixTimeSecondsOrNull(long? unixSeconds)
    {
        if (unixSeconds is not > 0 || unixSeconds > MaxUnixSeconds)
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value);
    }
}
