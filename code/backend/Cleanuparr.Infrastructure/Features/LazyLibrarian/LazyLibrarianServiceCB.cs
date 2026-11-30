using Cleanuparr.Domain.Entities;
using Cleanuparr.Infrastructure.Features.Context;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Infrastructure.Features.MalwareBlocker;
using Cleanuparr.Persistence.Models.Configuration.MalwareBlocker;
using Microsoft.Extensions.Logging;

namespace Cleanuparr.Infrastructure.Features.LazyLibrarian;

public sealed class LazyLibrarianServiceCB : LazyLibrarianJobEvaluator
{
    private readonly IFileBlockingService _fileBlockingService;

    public LazyLibrarianServiceCB(
        ILogger<LazyLibrarianServiceCB> logger,
        ILazyLibrarianService lazyLibrarianService,
        IFileBlockingService fileBlockingService
    ) : base(logger, lazyLibrarianService)
    {
        _fileBlockingService = fileBlockingService;
    }

    protected override async Task<ClientVerdict> CheckAsync(
        IDownloadService downloadService,
        string downloadId,
        IReadOnlyList<string> ignoredDownloads
    )
    {
        if (downloadService is not IFileBlockingCapable capable)
        {
            return default;
        }

        BlockFilesResult result = await _fileBlockingService.BlockUnwantedFilesAsync(capable, downloadId, ignoredDownloads);
        ContentBlockerConfig config = ContextProvider.Get<ContentBlockerConfig>();

        return new ClientVerdict(
            result.Found,
            result.ShouldRemove,
            !result.IsPrivate || config.DeletePrivate,
            result.DeleteReason,
            result.Item
        );
    }
}
