using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.Files;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;

/// <inheritdoc cref="IHardLinkScanner" />
public sealed class HardLinkScanner : IHardLinkScanner
{
    private readonly ILogger<HardLinkScanner> _logger;
    private readonly IHardLinkFileService _hardLinkFileService;

    public HardLinkScanner(ILogger<HardLinkScanner> logger, IHardLinkFileService hardLinkFileService)
    {
        _logger = logger;
        _hardLinkFileService = hardLinkFileService;
    }

    /// <inheritdoc cref="IHardLinkScanner.ScanForHardLinksAsync" />
    public async Task<(bool HasHardlinks, bool HasErrors)> ScanForHardLinksAsync(
        IUnlinkedCapable downloadService,
        ITorrentItemWrapper torrent,
        bool ignoreRootDirs,
        CancellationToken cancellationToken = default)
    {
        IEnumerable<(string FilePath, HardLinkScanAction Action)>? files;

        try
        {
            files = await downloadService.GetHardLinkScanItemsAsync(torrent).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "failed to find torrent files for {Name}", torrent.Name);
            return (false, true);
        }

        if (files is null)
        {
            return (false, true);
        }

        foreach ((string filePath, HardLinkScanAction action) in files)
        {
            if (action is HardLinkScanAction.TreatAsLinked)
            {
                return (true, false);
            }

            if (action is HardLinkScanAction.SkipUnwanted)
            {
                _logger.LogDebug("skip | file is not downloaded | {File}", filePath);
                continue;
            }

            long hardlinkCount = _hardLinkFileService.GetHardLinkCount(filePath, ignoreRootDirs);

            if (hardlinkCount < 0)
            {
                _logger.LogError("skip | file does not exist or insufficient permissions | {File}", filePath);
                return (false, true);
            }

            if (hardlinkCount > 0)
            {
                return (true, false);
            }
        }

        return (false, false);
    }
}
