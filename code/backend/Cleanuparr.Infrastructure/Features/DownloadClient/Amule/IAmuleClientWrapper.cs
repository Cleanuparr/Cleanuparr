using Cleanuparr.Domain.Entities.Amule.Request;
using Cleanuparr.Domain.Entities.Amule.Response;

namespace Cleanuparr.Infrastructure.Features.DownloadClient.Amule;

public interface IAmuleClientWrapper
{
    Task<AmuleHealthResponse?> GetHealthAsync();
    Task<AmuleVersionResponse?> GetVersionAsync();
    Task LoginAsync();
    Task<List<AmuleDownload>?> GetDownloadsAsync();
    Task<List<AmuleSharedFile>?> GetSharedAsync();
    Task<AmuleSharedFileDetail?> GetSharedFileAsync(string hash);
    Task<AmulePreferencesResponse?> GetPreferencesAsync();
    Task<List<AmuleCategory>?> GetCategoriesAsync();
    Task SetActionAsync(string hash, string action);
    Task DeleteDownloadAsync(string hash);
    Task DeleteSharedFileAsync(string hash, AmuleSharedConfirmedTarget target);
}
