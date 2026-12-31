using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Infrastructure.Features.DownloadClient;

public sealed record DownloadCheckResult
{
    /// <summary>
    /// True if the download should be removed; otherwise false.
    /// </summary>
    public bool ShouldRemove { get; set; }

    public DeleteReason DeleteReason { get; set; }

    /// <summary>
    /// True if the download is private; otherwise false.
    /// </summary>
    public bool IsPrivate { get; set; }

    public bool Found { get; set; }

    /// <summary>
    /// True if the download matches an ignored pattern; otherwise false.
    /// </summary>
    public bool IsIgnored { get; set; }

    /// <summary>
    /// True if the download should be deleted from the client; otherwise false.
    /// </summary>
    public bool DeleteFromClient { get; set; }

    /// <summary>
    /// True if the matching queue rule asked to change the category in the *arr instead of deleting; otherwise false.
    /// </summary>
    public bool ChangeCategory { get; set; }

    /// <summary>
    /// The matched download item, set when <see cref="Found"/> is true.
    /// </summary>
    public IDownloadItem? Item { get; set; }
}