using Cleanuparr.Infrastructure.Features.DownloadCleaner.Services;
using Cleanuparr.Infrastructure.Features.DownloadClient;
using Cleanuparr.Persistence;

namespace Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;

public static class DownloadCleanerClientSettingsTestHelper
{
    public static Task<DownloadCleanerClientSettingsSnapshot> LoadSettingsAsync(
        this DataContext dataContext,
        ISeedingCleanupCapable downloadService,
        CancellationToken cancellationToken = default)
    {
        return DownloadCleanerClientSettings.LoadAsync(dataContext, downloadService, cancellationToken);
    }
}
