using Cleanuparr.Domain.Entities;
using Cleanuparr.Domain.Entities.Amule.Response;
using Cleanuparr.Domain.Helpers;
using Cleanuparr.Domain.Enums;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

/// <summary>
/// Wrapper for an aMule file that implements the ITorrentItemWrapper interface.
/// It holds either an active download or a finished shared file.
/// </summary>
public sealed class AmuleItemWrapper : ITorrentItemWrapper
{
    private readonly AmuleDownloadStatus _status;
    private readonly string? _statusText;
    private readonly int _availableSources;
    private readonly string[] _candidateIds;

    /// <summary>
    /// Wraps an active download.
    /// </summary>
    /// <param name="download">The download from the queue.</param>
    /// <param name="category">The name of the category the download belongs to.</param>
    /// <param name="savePath">The directory of that category.</param>
    /// <param name="requestedId">The id the *arr uses for the download, so strikes and events use it. Defaults to the hash.</param>
    public AmuleItemWrapper(AmuleDownload download, string category, string savePath, string? requestedId = null)
    {
        Download = download ?? throw new ArgumentNullException(nameof(download));
        Hash = (download.Hash ?? string.Empty).ToLowerInvariant();
        DownloadId = requestedId ?? Hash;
        _candidateIds = AmuleDownloadIdMatcher.GetCandidateIds(Hash);
        Name = download.Name ?? string.Empty;
        SavePath = savePath;
        Category = category;
        Size = download.SizeBytes;
        DownloadedBytes = download.CompletedBytes;
        CompletionPercentage = download.Progress?.Percent ?? 0.0;
        DownloadSpeed = download.SpeedBytesPerSecond;
        _status = AmuleDownloadStatusExtensions.Parse(download.Status);
        _statusText = download.Status;
        _availableSources = (download.Sources?.Total ?? 0) - (download.Sources?.Unavailable ?? 0);
    }

    /// <summary>
    /// Wraps a finished file that aMule keeps sharing.
    /// </summary>
    /// <param name="sharedFile">The shared file with its detail.</param>
    /// <param name="category">The name of the category whose directory holds the file, empty when none does.</param>
    /// <param name="now">The current time, for the seeding time.</param>
    /// <param name="requestedId">The id the *arr uses for the download, so strikes and events use it. Defaults to the hash.</param>
    public AmuleItemWrapper(AmuleSharedFileDetail sharedFile, string category, DateTimeOffset now, string? requestedId = null)
    {
        SharedFile = sharedFile ?? throw new ArgumentNullException(nameof(sharedFile));
        Hash = (sharedFile.Hash ?? string.Empty).ToLowerInvariant();
        DownloadId = requestedId ?? Hash;
        _candidateIds = AmuleDownloadIdMatcher.GetCandidateIds(Hash);
        Name = sharedFile.Name ?? string.Empty;
        SavePath = sharedFile.Directory ?? string.Empty;
        Category = category;
        Size = sharedFile.SizeBytes;
        DownloadedBytes = sharedFile.SizeBytes;
        CompletionPercentage = 100.0;
        Ratio = sharedFile.SizeBytes > 0
            ? FiniteNumber.OrZero(sharedFile.UploadedBytesTotal / (double)sharedFile.SizeBytes)
            : 0.0;
        DateTimeOffset? sharedSince = UnixTime.FromUnixTimeSecondsOrNull(sharedFile.SharedSinceAt);
        SeedingTimeSeconds = sharedSince is { } since
            ? Math.Max(0, (long)(now - since).TotalSeconds)
            : 0;
        LastActivityTime = UnixTime.FromUnixTimeSecondsOrNull(sharedFile.LastUploadAt)?.UtcDateTime;
        _status = AmuleDownloadStatus.Completed;
        _statusText = "completed";
    }

    /// <summary>
    /// The active download, null for a finished file.
    /// </summary>
    public AmuleDownload? Download { get; }

    /// <summary>
    /// The finished file, null for an active download.
    /// </summary>
    public AmuleSharedFileDetail? SharedFile { get; }

    /// <summary>
    /// The lowercase ed2k hash. aMule calls use it, whatever <see cref="DownloadId"/> says.
    /// </summary>
    public string Hash { get; }

    public string DownloadId { get; }

    public string Name { get; }

    public long Size { get; }

    public double CompletionPercentage { get; }

    public long DownloadedBytes { get; }

    public string? Category { get; set; }

    public string SavePath { get; }

    /// <summary>
    /// aMule has no private files.
    /// </summary>
    public bool IsPrivate => false;

    public long DownloadSpeed { get; }

    public bool IsStopped => _status is AmuleDownloadStatus.Paused or AmuleDownloadStatus.Stopped;

    public bool IsDownloading() => _status is AmuleDownloadStatus.Downloading;

    /// <summary>
    /// Uploaded bytes over size. An active download has none.
    /// </summary>
    public double Ratio { get; }

    /// <inheritdoc/>
    /// <remarks>ed2k has no seeder count; always returns <see langword="null"/>.</remarks>
    public int? SeederCount => null;

    /// <inheritdoc/>
    /// <remarks>ed2k has no trackers; always returns <see cref="TrackerHealth.Unsupported"/>.</remarks>
    public TrackerHealth TrackerHealth => TrackerHealth.Unsupported;

    /// <inheritdoc/>
    /// <remarks>amuleapi reports no added time; always returns <see langword="null"/>.</remarks>
    public DateTimeOffset? AddedOn => null;

    public long Eta => DownloadSpeed > 0 && Size > DownloadedBytes
        ? (Size - DownloadedBytes) / DownloadSpeed
        : 0;

    public long SeedingTimeSeconds { get; }

    public DateTime? LastActivityTime { get; }

    public IReadOnlyList<string> TrackerDomains => Array.Empty<string>();

    public IReadOnlyList<string> Tags => Array.Empty<string>();

    /// <summary>
    /// True when the file is active and moves no data while no known source can serve it.
    /// A file waiting in a remote queue with a live source is not stalled.
    /// </summary>
    public bool IsStalled() =>
        _status is AmuleDownloadStatus.Downloading
        && DownloadSpeed == 0
        && _availableSources <= 0;

    /// <inheritdoc/>
    /// <remarks>The *arr bridges report the hash in several forms, so an exact match on the id is not enough.</remarks>
    public bool IsHeldBy(IReadOnlySet<string> downloadIds) =>
        _candidateIds.Any(downloadIds.Contains);

    public bool IsErrored() => _status is AmuleDownloadStatus.Erroneous or AmuleDownloadStatus.InsufficientDisk;

    public string? ErrorMessage => IsErrored() ? _statusText : null;

    public bool IsIgnored(IReadOnlyList<string> ignoredDownloads)
    {
        if (ignoredDownloads.Count == 0)
        {
            return false;
        }

        foreach (string pattern in ignoredDownloads)
        {
            if (_candidateIds.Any(id => id.Equals(pattern, StringComparison.OrdinalIgnoreCase)) || DownloadId.Equals(pattern, StringComparison.InvariantCultureIgnoreCase))
            {
                return true;
            }

            if (Category?.Equals(pattern, StringComparison.InvariantCultureIgnoreCase) is true)
            {
                return true;
            }
        }

        return false;
    }
}
