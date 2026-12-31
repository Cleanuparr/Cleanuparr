namespace Cleanuparr.Domain.Exceptions;

/// <summary>
/// Thrown when the download client no longer has the torrent a request targets.
/// </summary>
public class DownloadNotFoundException : Exception
{
    /// <summary>
    /// Creates an exception for a torrent the download client no longer has.
    /// </summary>
    /// <param name="message">The message describing the missing torrent.</param>
    public DownloadNotFoundException(string message) : base(message)
    {
    }
}
